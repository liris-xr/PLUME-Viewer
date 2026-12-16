using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// Time scale of the timeline, drawn like the Animation window's: ticks of several spacings (e.g. every second
    /// and every 100 ms), each fading in as it gets wider, and labels at the finest spacing they fit. Only the ticks and
    /// labels in view are drawn.
    /// </summary>
    public class TimeScaleElement : VisualElement
    {
        private const ulong DurationDefault = 1_000_000_000u;
        private const ulong TimeDivisionDurationDefault = 100_000_000u;
        private const float TimeDivisionWidthDefault = 100;

        private const int MinorTickWidthDefault = 1;
        private const int MinorTickHeightDefault = 10;
        private const int MajorTickWidthDefault = 1;
        private const int MajorTickHeightDefault = 20;
        private static readonly Color MajorTickColorDefault = new(0.6f, 0.6f, 0.6f, 1);
        private static readonly Color MinorTickColorDefault = new(0.4f, 0.4f, 0.4f, 1);

        private readonly VisualElement _timeScaleTicks;
        private readonly VisualElement _timeLabelsContainer;

        private Rect? _ticksClippingRect;

        public Action<ulong> clicked;
        public Action<ulong> dragged;

        [Preserve]
        public new class UxmlFactory : UxmlFactory<TimeScaleElement, UxmlTraits>
        {
        }

        [Preserve]
        public new class UxmlTraits : VisualElement.UxmlTraits
        {
            private readonly UxmlUnsignedLongAttributeDescription Duration = new()
                { name = "duration", defaultValue = DurationDefault };

            private readonly UxmlUnsignedLongAttributeDescription TimeDivisionDuration = new()
                { name = "time-division-duration", defaultValue = TimeDivisionDurationDefault };

            private readonly UxmlFloatAttributeDescription TimeDivisionWidth = new()
                { name = "time-division-width", defaultValue = TimeDivisionWidthDefault };

            private readonly UxmlIntAttributeDescription MinorTickWidth = new()
                { name = "minor-tick-width", defaultValue = MinorTickWidthDefault };

            private readonly UxmlIntAttributeDescription MinorTickHeight = new()
                { name = "minor-tick-height", defaultValue = MinorTickHeightDefault };

            private readonly UxmlIntAttributeDescription MajorTickWidth = new()
                { name = "major-tick-width", defaultValue = MajorTickWidthDefault };

            private readonly UxmlIntAttributeDescription MajorTickHeight = new()
                { name = "major-tick-height", defaultValue = MajorTickHeightDefault };

            private readonly UxmlColorAttributeDescription MinorTickColor = new()
                { name = "minor-tick-color", defaultValue = MinorTickColorDefault };

            private readonly UxmlColorAttributeDescription MajorTickColor = new()
                { name = "major-tick-color", defaultValue = MajorTickColorDefault };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                var ele = ve as TimeScaleElement;
                ele._duration = Duration.GetValueFromBag(bag, cc);
                ele._timeDivisionDuration = TimeDivisionDuration.GetValueFromBag(bag, cc);
                ele._timeDivisionWidth = TimeDivisionWidth.GetValueFromBag(bag, cc);

                ele._minorTickWidth = MinorTickWidth.GetValueFromBag(bag, cc);
                ele._minorTickHeight = MinorTickHeight.GetValueFromBag(bag, cc);
                ele._majorTickWidth = MajorTickWidth.GetValueFromBag(bag, cc);
                ele._majorTickHeight = MajorTickHeight.GetValueFromBag(bag, cc);
                ele._minorTickColor = MinorTickColor.GetValueFromBag(bag, cc);
                ele._majorTickColor = MajorTickColor.GetValueFromBag(bag, cc);
            }
        }

        private ulong _duration;
        private ulong _timeDivisionDuration;
        private float _timeDivisionWidth;

        private int _minorTickWidth;
        private int _minorTickHeight;
        private int _majorTickWidth;
        private int _majorTickHeight;
        private Color _minorTickColor;
        private Color _majorTickColor;

        public TimeScaleElement()
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/time_scale"));

            _timeLabelsContainer = new VisualElement();
            _timeScaleTicks = new VisualElement();
            _timeScaleTicks.generateVisualContent += GenerateTimescaleTicks;
            _decodedRanges = new VisualElement { pickingMode = PickingMode.Ignore };
            _decodedRanges.AddToClassList("time-scale__decoded-ranges");

            Add(_timeLabelsContainer);
            Add(_timeScaleTicks);
            Add(_decodedRanges);

            _timeLabelsContainer.AddToClassList("time-scale__labels");
            _timeScaleTicks.AddToClassList("time-scale__ticks");
            AddToClassList("time-scale");

            RegisterCallback<GeometryChangedEvent>(_ => Repaint());

            // Scrubs like the Animation window's ruler: seeks on press, then follows the pointer, captured, until
            // release, wherever it goes.
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != (int)MouseButton.LeftMouse)
                return;

            this.CapturePointer(evt.pointerId);
            clicked?.Invoke(TimeAt(evt.localPosition.x));
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (this.HasPointerCapture(evt.pointerId))
                dragged?.Invoke(TimeAt(evt.localPosition.x));
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.button == (int)MouseButton.LeftMouse && this.HasPointerCapture(evt.pointerId))
                this.ReleasePointer(evt.pointerId);
        }

        // Before the start, the start: the time is unsigned.
        private ulong TimeAt(float localX)
        {
            return (ulong)(Mathf.Max(0, localX - resolvedStyle.paddingLeft) *
                           (_timeDivisionDuration / _timeDivisionWidth));
        }

        public void RecalculateSize()
        {
            style.minWidth = _duration / (float)_timeDivisionDuration * _timeDivisionWidth;
            Repaint();
        }

        private static readonly ProfilerMarker DrawMarker = new("PLUME.Timeline.DrawTimeScale");

        // Spacings of the ticks, in nanoseconds, from the finest.
        private static readonly ulong[] TickSteps =
        {
            1_000_000, 2_000_000, 5_000_000, 10_000_000, 20_000_000, 50_000_000, 100_000_000, 200_000_000,
            500_000_000, 1_000_000_000, 2_000_000_000, 5_000_000_000, 10_000_000_000, 15_000_000_000,
            30_000_000_000, 60_000_000_000, 120_000_000_000, 300_000_000_000, 600_000_000_000, 900_000_000_000,
            1_800_000_000_000, 3_600_000_000_000, 7_200_000_000_000, 21_600_000_000_000, 43_200_000_000_000
        };

        // A spacing narrower than this many pixels has no ticks; ticks of a wider one than the maximum are drawn
        // whole.
        private const float MinTickSpacing = 5;
        private const float MaxTickSpacing = 60;

        // A spacing narrower than this many pixels has no labels.
        private const float MinLabelSpacing = 90;

        private static readonly List<Vertex> Vertices = new();
        private static readonly List<ushort> Indices = new();
        private readonly List<Label> _labels = new();
        private readonly VisualElement _decodedRanges;
        private IReadOnlyList<TimeRange> _decodedRangeTimes = Array.Empty<TimeRange>();
        private bool _repaintScheduled;

        public void Repaint()
        {
            // Once per frame, however many properties changed meanwhile.
            if (_repaintScheduled)
                return;

            _repaintScheduled = true;
            schedule.Execute(() =>
            {
                _repaintScheduled = false;
                GenerateTimescaleLabels();
                PlaceDecodedRanges();
                _timeScaleTicks.MarkDirtyRepaint();
            });
        }

        /// <summary>The time ranges whose frames are decoded, shown along the top of the scale.</summary>
        public void SetDecodedRanges(IReadOnlyList<TimeRange> ranges)
        {
            if (ranges.SequenceEqual(_decodedRangeTimes))
                return;

            _decodedRangeTimes = ranges;
            PlaceDecodedRanges();
        }

        private void PlaceDecodedRanges()
        {
            while (_decodedRanges.childCount < _decodedRangeTimes.Count)
            {
                var range = new VisualElement { pickingMode = PickingMode.Ignore };
                range.AddToClassList("time-scale__decoded-range");
                _decodedRanges.Add(range);
            }

            var pixelsPerNanosecond = PixelsPerNanosecond;
            for (var i = 0; i < _decodedRanges.childCount; i++)
            {
                var range = _decodedRanges[i];
                range.style.display = i < _decodedRangeTimes.Count ? DisplayStyle.Flex : DisplayStyle.None;
                if (i >= _decodedRangeTimes.Count)
                    continue;

                var decoded = _decodedRangeTimes[i];
                range.style.left = decoded.StartNanoseconds * pixelsPerNanosecond;
                range.style.width = (decoded.EndNanoseconds - decoded.StartNanoseconds) * pixelsPerNanosecond;
            }
        }

        private float PixelsPerNanosecond =>
            _timeDivisionDuration > 0 ? _timeDivisionWidth / _timeDivisionDuration : 0;

        // Range of times in view, in nanoseconds.
        private (double start, double end) VisibleTimes()
        {
            var pixelsPerNanosecond = PixelsPerNanosecond;
            var rect = _ticksClippingRect ?? _timeScaleTicks.contentRect;

            if (pixelsPerNanosecond <= 0)
                return (0, 0);

            return (Math.Max(0, rect.xMin / pixelsPerNanosecond),
                Math.Min(_duration, rect.xMax / pixelsPerNanosecond));
        }

        private void GenerateTimescaleLabels()
        {
            var pixelsPerNanosecond = PixelsPerNanosecond;
            var (start, end) = VisibleTimes();
            var used = 0;
            var step = Array.Find(TickSteps, s => s * pixelsPerNanosecond >= MinLabelSpacing);

            if (step > 0 && end > start)
            {
                var format = step < 1_000_000_000 ? @"hh\:mm\:ss\.fff" : @"hh\:mm\:ss";

                for (var time = (ulong)Math.Ceiling(start / step) * step; time <= end; time += step)
                {
                    if (used == _labels.Count)
                    {
                        var newLabel = new Label { pickingMode = PickingMode.Ignore };
                        newLabel.AddToClassList("time-label");
                        newLabel.style.position = Position.Absolute;
                        _labels.Add(newLabel);
                        _timeLabelsContainer.Add(newLabel);
                    }

                    var label = _labels[used++];
                    label.text = TimeSpan.FromMilliseconds(time / 1_000_000.0).ToString(format);
                    label.style.left = time * pixelsPerNanosecond;
                    label.style.display = DisplayStyle.Flex;
                }
            }

            for (var i = used; i < _labels.Count; i++)
                _labels[i].style.display = DisplayStyle.None;
        }

        private void GenerateTimescaleTicks(MeshGenerationContext ctx)
        {
            using var _ = DrawMarker.Auto();
            var pixelsPerNanosecond = PixelsPerNanosecond;
            var (start, end) = VisibleTimes();
            var height = _timeScaleTicks.contentRect.height;
            Vertices.Clear();
            Indices.Clear();

            if (end <= start)
                return;

            for (var level = 0; level < TickSteps.Length; level++)
            {
                var step = TickSteps[level];
                var strength = Mathf.InverseLerp(MinTickSpacing, MaxTickSpacing, step * pixelsPerNanosecond);

                if (strength <= 0)
                    continue;

                var tickHeight = Mathf.Lerp(_minorTickHeight, _majorTickHeight, strength);
                var tickWidth = strength >= 1 ? _majorTickWidth : _minorTickWidth;
                var color = Color.Lerp(_minorTickColor, _majorTickColor, strength);
                color.a *= Mathf.Lerp(0.25f, 1, strength);

                for (var time = (ulong)Math.Ceiling(start / step) * step; time <= end; time += step)
                {
                    // Drawn by the widest spacing it is a tick of.
                    if (IsDrawnByWiderSpacing(time, level, pixelsPerNanosecond))
                        continue;

                    var x = time * pixelsPerNanosecond - tickWidth / 2f;
                    AddQuad(new Rect(x, height - tickHeight, tickWidth, tickHeight), color);

                    // Indices are 16 bits.
                    if (Vertices.Count > ushort.MaxValue - 4)
                        break;
                }
            }

            if (Vertices.Count == 0)
                return;

            var mesh = ctx.Allocate(Vertices.Count, Indices.Count);
            mesh.SetAllVertices(Vertices.ToArray());
            mesh.SetAllIndices(Indices.ToArray());
        }

        private static bool IsDrawnByWiderSpacing(ulong time, int level, float pixelsPerNanosecond)
        {
            for (var wider = level + 1; wider < TickSteps.Length; wider++)
            {
                if (TickSteps[wider] * pixelsPerNanosecond > MinTickSpacing && time % TickSteps[wider] == 0)
                    return true;
            }

            return false;
        }

        private static void AddQuad(Rect rect, Color color)
        {
            var offset = (ushort)Vertices.Count;
            Vertices.Add(new Vertex { position = new Vector3(rect.xMin, rect.yMin, Vertex.nearZ), tint = color });
            Vertices.Add(new Vertex { position = new Vector3(rect.xMin, rect.yMax, Vertex.nearZ), tint = color });
            Vertices.Add(new Vertex { position = new Vector3(rect.xMax, rect.yMax, Vertex.nearZ), tint = color });
            Vertices.Add(new Vertex { position = new Vector3(rect.xMax, rect.yMin, Vertex.nearZ), tint = color });
            Indices.Add((ushort)(offset + 2));
            Indices.Add((ushort)(offset + 1));
            Indices.Add(offset);
            Indices.Add((ushort)(offset + 3));
            Indices.Add((ushort)(offset + 2));
            Indices.Add(offset);
        }

        public ulong Duration
        {
            get => _duration;
            set
            {
                _duration = value;
                RecalculateSize();
            }
        }

        public ulong TimeDivisionDuration
        {
            get => _timeDivisionDuration;
            set
            {
                _timeDivisionDuration = value;
                RecalculateSize();
            }
        }

        public float TimeDivisionWidth
        {
            get => _timeDivisionWidth;
            set
            {
                _timeDivisionWidth = value;
                RecalculateSize();
            }
        }

        public Rect? TicksClippingRect
        {
            get => _ticksClippingRect;
            set
            {
                _ticksClippingRect = value;
                Repaint();
            }
        }
    }
}