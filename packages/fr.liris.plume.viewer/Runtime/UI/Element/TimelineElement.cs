using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    public class TimelineElement : VisualElement
    {
        private const ulong DurationDefault = 1_000_000_000u;
        private const ulong TimeDivisionDurationDefault = 100_000_000u;
        private const float TimeDivisionWidthDefault = 100;

        [Preserve]
        public new class UxmlFactory : UxmlFactory<TimelineElement, UxmlTraits>
        {
        }

        [Preserve]
        public new class UxmlTraits : VisualElement.UxmlTraits
        {
            private readonly UxmlUnsignedLongAttributeDescription _duration = new()
                { name = "duration", defaultValue = DurationDefault };

            private readonly UxmlUnsignedLongAttributeDescription _timeDivisionDuration = new()
                { name = "time-division-duration", defaultValue = TimeDivisionDurationDefault };

            private readonly UxmlFloatAttributeDescription _timeDivisionWidth = new()
                { name = "time-division-width", defaultValue = TimeDivisionWidthDefault };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                var ele = ve as TimelineElement;
                ele.Duration = _duration.GetValueFromBag(bag, cc);
                ele.TimeDivisionDuration = _timeDivisionDuration.GetValueFromBag(bag, cc);
                ele.TimeDivisionWidth = _timeDivisionWidth.GetValueFromBag(bag, cc);
            }
        }

        private readonly TimeScaleElement _timeScale;

        private static readonly ProfilerMarker UpdateMarker = new("PLUME.Timeline.Update");

        private readonly VisualElement _timeCursor;
        private readonly VisualElement _timeCursorScrollOffset;
        private readonly VisualElement _timeCursorTimeOffset;

        private readonly VisualElement _markersContainer;
        private readonly List<TimelineMarkerElement> _markers = new();

        private readonly MinMaxSlider _timelineScroller;
        private readonly ScrollView _timeScaleScrollView;

        private readonly VisualElement _tracksPlaceholder;
        private readonly ListView _tracksContainer;
        private readonly List<TimelinePhysiologicalSignalTrackElement> _tracks = new();

        private ulong _time;

        private ulong _duration;
        private ulong _timeDivisionDuration;
        private float _timeDivisionWidth;

        private const ulong MinimumVisibleDuration = 1_000_000_000u; // in ns

        // Factor of the time range shown per wheel step.
        private const float ZoomPerWheelStep = 1.25f;

        // Time range shown, in nanoseconds.
        private double _visibleStart;
        private double _visibleEnd;

        public TimelineElement()
        {
            var timelineUxml = Resources.Load<VisualTreeAsset>("UI/Uxml/timeline");
            var timeline = timelineUxml.Instantiate().Q("timeline");
            hierarchy.Add(timeline);

            _timeScaleScrollView = timeline.Q<ScrollView>("time-scale-scroll-view");

            _tracksPlaceholder = timeline.Q("tracks-placeholder");
            _tracksContainer = timeline.Q<ListView>("tracks-container");
            _tracksContainer.itemsSource = _tracks;
            _tracksContainer.makeItem = () => new VisualElement();
            // A track is moved into the row showing it, and drawn only meanwhile.
            _tracksContainer.bindItem = (row, index) =>
            {
                row.Clear();
                row.Add(_tracks[index]);
            };
            _tracksContainer.unbindItem = (row, _) => row.Clear();

            _timeScale = timeline.Q<TimeScaleElement>("time-scale");

            _markersContainer = timeline.Q("markers-container");

            _timeCursor = timeline.Q("time-cursor");
            _timeCursorScrollOffset = _timeCursor.Q("scroll-offset");
            _timeCursorTimeOffset = _timeCursor.Q("time-offset");

            _timelineScroller = timeline.Q<MinMaxSlider>("timeline-scroller");
            _timelineScroller.lowLimit = 0;
            _timelineScroller.highLimit = 1;
            _timelineScroller.RegisterValueChangedCallback(evt =>
            {
                EnsureTimelineScrollerMinimumRange(evt);
                UpdateTimelineScroller();
            });

            UpdateTimelineScroller();
            RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            // Before the track list, which scrolls with the wheel otherwise.
            RegisterCallback<WheelEvent>(OnWheel, TrickleDown.TrickleDown);
        }

        // Ctrl+wheel zooms in or out around the time under the pointer.
        private void OnWheel(WheelEvent evt)
        {
            if (!evt.actionKey || _duration == 0)
                return;

            var viewport = _timeScaleScrollView.contentViewport.worldBound;
            var anchor = Mathf.Clamp01((evt.mousePosition.x - viewport.xMin) / viewport.width);
            var min = _timelineScroller.minValue;
            var max = _timelineScroller.maxValue;
            var pivot = min + anchor * (max - min);

            // Down is positive, zooming out.
            var range = Mathf.Clamp((max - min) * Mathf.Pow(ZoomPerWheelStep, Mathf.Sign(evt.delta.y)),
                MinimumVisibleDuration / (float)_duration, 1);
            var newMin = Mathf.Clamp(pivot - anchor * range, 0, 1 - range);
            _timelineScroller.value = new Vector2(newMin, newMin + range);
            evt.StopPropagation();
        }

        public void ShowTimePeriod(ulong from, ulong to)
        {
            if (to < from)
                throw new Exception($"{nameof(from)} can't be greater or equal to {nameof(to)}");
            _timelineScroller.minValue = from / (float)_duration;
            _timelineScroller.maxValue = to / (float)_duration;
        }

        public void AddMarker(TimelineMarkerElement markerElement)
        {
            markerElement.TimeDivisionWidth = TimeDivisionWidth;
            markerElement.TimeDivisionDuration = TimeDivisionDuration;

            _markers.Add(markerElement);
            _markersContainer.Add(markerElement);
        }

        public void ClearMarkers()
        {
            _markers.Clear();
            _markersContainer.Clear();
        }

        public void AddTrack(TimelinePhysiologicalSignalTrackElement physiologicalSignalTrack)
        {
            physiologicalSignalTrack.SetVisibleRange(_visibleStart, _visibleEnd);
            _tracks.Add(physiologicalSignalTrack);
            _tracksContainer.RefreshItems();
            _tracksPlaceholder.style.display = DisplayStyle.None;
            _tracksContainer.style.display = DisplayStyle.Flex;
        }

        public void ClearTracks()
        {
            _tracks.Clear();
            _tracksContainer.RefreshItems();
            _tracksPlaceholder.style.display = DisplayStyle.Flex;
            _tracksContainer.style.display = DisplayStyle.None;
        }

        public void KeepTimeCursorInView()
        {
            var relTime = _time / (float)_duration;

            var relTimeRange = _timelineScroller.maxValue - _timelineScroller.minValue;
            if (relTime < _timelineScroller.minValue)
            {
                _timelineScroller.minValue = relTime;
                _timelineScroller.maxValue = relTime + relTimeRange;
            }
            else if (relTime > _timelineScroller.maxValue)
            {
                _timelineScroller.maxValue = relTime + relTimeRange;
                _timelineScroller.minValue = relTime;
            }
        }

        private void EnsureTimelineScrollerMinimumRange(ChangeEvent<Vector2> evt)
        {
            var min = evt.newValue.x;
            var max = evt.newValue.y;
            var range = max - min;

            if (range * _duration > MinimumVisibleDuration) return;

            var minimumRange = (float)MinimumVisibleDuration / _duration;

            // Scaling min
            if (Math.Abs(evt.previousValue.x - evt.newValue.x) > float.Epsilon)
            {
                min = max - minimumRange;
                _timelineScroller.minValue = min;
            }
            // Scaling max
            else if (Math.Abs(evt.previousValue.y - evt.newValue.y) > float.Epsilon)
            {
                max = min + minimumRange;
                _timelineScroller.maxValue = max;
            }
        }

        private void UpdateTimelineScroller()
        {
            using var _ = UpdateMarker.Auto();
            var range = _timelineScroller.maxValue - _timelineScroller.minValue;
            var minTime = (ulong)(_timelineScroller.minValue * _duration);
            var timeRange = Math.Max(MinimumVisibleDuration, (ulong)(range * _duration));

            var timelineContentWidth = _timeScaleScrollView.contentViewport.contentRect.width;

            ulong roundingMagnitude;

            switch (timeRange)
            {
                // Round to 0.1ms when timeRange is in [0s, 10s[
                case < 10_000_000_000:
                    roundingMagnitude = 100_000_000;
                    break;
                // Round to 1s when timeRange is in [10s, 30min[
                case < 1_800_000_000_000:
                    roundingMagnitude = 1_000_000_000;
                    break;
                // Round to 10s when timeRange is in [30min, 1h[
                case < 3_600_000_000_000:
                    roundingMagnitude = 10_000_000_000;
                    break;
                // Round to 1min when timeRange is in [1h, 12h[
                case < 43_200_000_000_000:
                    roundingMagnitude = 60_000_000_000;
                    break;
                // Round to 10min when timeRange is in [12h, 1d[
                case < 86_400_000_000_000:
                    roundingMagnitude = 600_000_000_000;
                    break;
                default:
                    roundingMagnitude = 3_600_000_000_000;
                    break;
            }

            // Set only when changed: each change relayouts the time scale and the markers.
            var timeDivisionDuration = timeRange / 10 - timeRange / 10 % roundingMagnitude;
            var timeDivisionWidth = timelineContentWidth / timeRange * timeDivisionDuration;

            if (timeDivisionDuration != TimeDivisionDuration)
                TimeDivisionDuration = timeDivisionDuration;
            if (!Mathf.Approximately(timeDivisionWidth, TimeDivisionWidth))
                TimeDivisionWidth = timeDivisionWidth;

            var scrollOffset = minTime / (float)TimeDivisionDuration * TimeDivisionWidth;
            _timeScaleScrollView.horizontalScroller.value = scrollOffset;
            _timeCursorScrollOffset.style.left = -scrollOffset;

            foreach (var marker in _markers)
            {
                marker.SetScrollOffset(scrollOffset);
            }

            // The tracks draw the time range shown, between the edges of the time scale.
            _visibleStart = minTime;
            _visibleEnd = minTime + timelineContentWidth / TimeDivisionWidth * (double)TimeDivisionDuration;

            foreach (var track in _tracks)
            {
                track.SetVisibleRange(_visibleStart, _visibleEnd);
            }

            UpdateTimescaleTicksClippingRect();
        }

        /// <summary>The time ranges whose frames are decoded, shown along the time scale.</summary>
        public void SetDecodedRanges(IReadOnlyList<(ulong Start, ulong End)> ranges)
        {
            _timeScale.SetDecodedRanges(ranges);
        }

        public void SetCurrentTime(ulong time)
        {
            _time = time;
            _timeCursorTimeOffset.style.left = time / (float)TimeDivisionDuration * TimeDivisionWidth;

            foreach (var track in _tracks)
            {
                track.SetCurrentTime(time);
            }
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            UpdateTimescaleTicksClippingRect();
            UpdateTimelineScroller();
        }

        private void UpdateTimescaleScrollerLimits()
        {
            _timeScaleScrollView.horizontalScroller.lowValue = 0;
            _timeScaleScrollView.horizontalScroller.highValue =
                Duration / (float)TimeDivisionDuration * TimeDivisionWidth;
        }

        private void UpdateTimescaleTicksClippingRect()
        {
            var clippingRect = _timeScaleScrollView.contentViewport.contentRect;
            clippingRect.x += _timeScaleScrollView.scrollOffset.x;
            _timeScale.TicksClippingRect = clippingRect;
        }

        public ulong Duration
        {
            get => _duration;
            set
            {
                _duration = value;
                _timeScale.Duration = value;

                UpdateTimescaleScrollerLimits();
            }
        }

        public ulong TimeDivisionDuration
        {
            get => _timeDivisionDuration;
            set
            {
                _timeDivisionDuration = value;
                _timeScale.TimeDivisionDuration = value;

                foreach (var marker in _markers)
                {
                    marker.TimeDivisionDuration = value;
                }

                UpdateTimescaleScrollerLimits();
            }
        }

        public float TimeDivisionWidth
        {
            get => _timeDivisionWidth;
            set
            {
                _timeDivisionWidth = value;
                _timeScale.TimeDivisionWidth = value;

                foreach (var marker in _markers)
                {
                    marker.TimeDivisionWidth = value;
                }

                UpdateTimescaleScrollerLimits();
            }
        }
    }
}