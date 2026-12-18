using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PLUME.Sample.Common;
using PLUME.UI.Element;
using PLUME.UI.Element.Docking;
using UnityEngine;
using UnityEngine.UIElements;
using Color = UnityEngine.Color;
using Random = UnityEngine.Random;

namespace PLUME.Viewer
{
    [RequireComponent(typeof(UIDocument))]
    public class MainWindowUI : MonoBehaviour
    {
        public Player.Player player;

        public UIDocument document;

        public VisualElement LoadingPanel { get; private set; }

        public VisualElement ViewerPanel { get; private set; }

        public VisualElement ConversionDialog { get; private set; }

        public Label ConversionDialogText { get; private set; }

        public Button ConvertButton { get; private set; }

        public Button CancelConversionButton { get; private set; }

        public Button CloseButton { get; private set; }
        
        public TimelineElement Timeline { get; private set; }
        public TimeFieldElement TimeIndicator { get; private set; }
        public TimeScaleElement TimeScale { get; private set; }

        // Playback controls, in the timeline's header.
        public VisualElement PlaybackControls { get; private set; }
        public ToggleButton PlayPauseButton { get; private set; }
        public Button GoToStartButton { get; private set; }
        public Button PreviousMarkerButton { get; private set; }
        public Button NextMarkerButton { get; private set; }
        public Label DurationLabel { get; private set; }
        public Button SpeedButton { get; private set; }

        public VisualElement HierarchyContainer { get; private set; }
        public VisualElement VisualizersContainer { get; private set; }
        public VisualElement MarkersContainer { get; private set; }
        public VisualElement MarkersListView { get; private set; }
        public VisualElement TimelineContainer { get; private set; }

        /// <summary>Panels laid out like the editor windows of Unity, of which the user changes the layout.</summary>
        public DockArea Dock { get; private set; }

        /// <summary>Hidden parent of the contents of closed panels of a single instance, e.g. the hierarchy.</summary>
        public VisualElement PanelStore { get; private set; }

        // Record.DecodedChanges the timeline shows the decoded ranges of.
        private int _decodedChanges = -1;

        // Toggles of the marker labels listed, which the show all and hide all buttons set.
        private readonly List<Toggle> _markerToggles = new();

        // The markers of a label, and how the timeline shows them.
        private sealed class MarkerGroup
        {
            public Color Color;
            public readonly SamplesSortedList<RawSample<Marker>> Samples = new();
            public readonly List<TimelineMarkerElement> Elements = new();
        }

#if UNITY_EDITOR
        // The document's root, which the editor builds again from the UXML when a style sheet is edited in play mode,
        // without what was built at runtime, e.g. the dock and the menus.
        private VisualElement _root;

        // The elements built are moved into the new root, where the edited styles apply to them.
        private void Update()
        {
            var root = document.rootVisualElement;
            if (root == _root || root == null)
                return;

            var built = _root.Children().ToList();
            root.Clear();
            foreach (var element in built)
                root.Add(element);
            _root = root;
        }
#endif

        private void Awake()
        {
            var root = document.rootVisualElement;
#if UNITY_EDITOR
            _root = root;
#endif

            LoadingPanel = root.Q("loading-panel");
            ViewerPanel = root.Q("viewer");

            ConversionDialog = LoadingPanel.Q("conversion-dialog");
            ConversionDialogText = ConversionDialog.Q<Label>("conversion-dialog-text");
            ConvertButton = ConversionDialog.Q<Button>("convert-btn");
            CancelConversionButton = ConversionDialog.Q<Button>("cancel-conversion-btn");

            CloseButton = ViewerPanel.Q<Button>("close-btn");

            Timeline = ViewerPanel.Q<TimelineElement>("timeline");
            TimeIndicator = Timeline.Q<TimeFieldElement>();
            TimeScale = Timeline.Q<TimeScaleElement>();
            TimelineContainer = ViewerPanel.Q("timeline-container");

            PlaybackControls = Timeline.Q("playback-controls");
            PlayPauseButton = Timeline.Q<ToggleButton>("play-pause-btn");
            GoToStartButton = Timeline.Q<Button>("go-to-start-btn");
            PreviousMarkerButton = Timeline.Q<Button>("previous-marker-btn");
            NextMarkerButton = Timeline.Q<Button>("next-marker-btn");
            DurationLabel = Timeline.Q<Label>("duration-label");
            SpeedButton = Timeline.Q<Button>("speed-btn");

            HierarchyContainer = ViewerPanel.Q("hierarchy");
            VisualizersContainer = ViewerPanel.Q("visualizers-container");
            MarkersContainer = ViewerPanel.Q("markers");
            MarkersListView = MarkersContainer.Q<ListView>("markers-list");
            MarkersContainer.Q<Button>("show-all").clicked += () => SetMarkersShown(true);
            MarkersContainer.Q<Button>("hide-all").clicked += () => SetMarkersShown(false);

            PanelStore = ViewerPanel.Q("panel-store");
            Dock = new DockArea();
            ViewerPanel.Q("dock-area-container").Add(Dock);
        }

        public bool IsTimeIndicatorFocused()
        {
            return TimeIndicator != null && TimeIndicator.IsFocused();
        }

        public void RefreshMarkers()
        {
            var markerEntryUxml = Resources.Load<VisualTreeAsset>("UI/Uxml/markers_list_entry");

            Timeline.ClearMarkers();
            MarkersListView.Clear();
            _markerToggles.Clear();

            var groups = new Dictionary<string, MarkerGroup>();

            void AddMarker(RawSample<Marker> s, ulong duration)
            {
                var label = s.Payload.Label;

                if (!groups.TryGetValue(label, out var group))
                {
                    Random.InitState(label.GetHashCode());
                    groups.Add(label, group = new MarkerGroup { Color = Random.ColorHSV(0f, 1f, 1f, 1f, 0.5f, 1f) });
                }

                var markerElement = new TimelineMarkerElement();
                // A span is translucent, the markers within it showing through.
                markerElement.SetColor(duration > 0 ? new Color(group.Color.r, group.Color.g, group.Color.b, 0.35f)
                    : group.Color);
                markerElement.SetTime(s.Timestamp);
                markerElement.SetDuration(duration);
                Timeline.AddMarker(markerElement);

                group.Samples.Add(s);
                group.Elements.Add(markerElement);
            }

            foreach (var s in player.Record.MarkerSamples)
                AddMarker(s, 0);

            // The session's context, listed and shown as markers: e.g. a span while the headset is off.
            foreach (var events in SessionContext.Of(player.Record.OtherSamples, player.Record.Duration))
            foreach (var (start, end) in events.Spans)
                AddMarker(new RawSample<Marker>(start, new Marker { Label = events.Label }), end - start);

            foreach (var (markerLabel, group) in groups.OrderBy(pair => pair.Key))
            {
                var entry = markerEntryUxml.Instantiate().Q("markers-list-entry");

                var prevBtn = entry.Q("marker-snap").Q<Button>("prev");
                var nextBtn = entry.Q("marker-snap").Q<Button>("next");
                var toggle = entry.Q<Toggle>("marker-toggle");

                entry.Q("marker-color").style.backgroundColor = group.Color;
                entry.Q<Label>("marker-label").text = markerLabel;

                toggle.value = true;
                toggle.RegisterValueChangedCallback(evt =>
                {
                    foreach (var timelineMarkerElement in group.Elements)
                    {
                        timelineMarkerElement.style.display = evt.newValue ? DisplayStyle.Flex : DisplayStyle.None;
                    }

                    prevBtn.SetEnabled(evt.newValue);
                    nextBtn.SetEnabled(evt.newValue);
                });
                _markerToggles.Add(toggle);

                prevBtn.clicked += () =>
                    JumpToMarker(group.Samples.TimeBefore(player.GetCurrentPlayTimeInNanoseconds()));
                nextBtn.clicked += () =>
                    JumpToMarker(group.Samples.TimeAfter(player.GetCurrentPlayTimeInNanoseconds()));
                MarkersListView.Q<ScrollView>().Add(entry);
            }
        }

        private void SetMarkersShown(bool shown)
        {
            foreach (var toggle in _markerToggles)
                toggle.value = shown;
        }

        private void JumpToMarker(ulong? time)
        {
            if (time.HasValue)
                player.JumpToTime(time.Value);
        }

        public void RefreshPhysiologicalTracks()
        {
            Timeline.ClearTracks();

            // Replays nothing: the LSL channels are read from the record alone.
            using var queries = new RecordQueries(player.Record, player.RecordAssetBundle, player.playerModulesRoot,
                player.Record.FullRange);

            foreach (var channel in queries.LslChannels())
            {
                Random.InitState(channel.StreamName.GetHashCode());
                var streamColorHue = Random.value;
                var streamColor = Color.HSVToRGB(streamColorHue, 1f, 1f);
                var hueVariant = streamColorHue + channel.Index * 0.1f;

                if (hueVariant > 1)
                {
                    hueVariant -= (int) hueVariant;
                }

                var channelColor = Color.HSVToRGB(hueVariant, 1f, 1f);
                var track = new TimelinePhysiologicalSignalTrackElement();
                track.SetName(channel.StreamName);
                track.SetFrequency(channel.NominalSamplingRate);
                track.SetChannel(channel.Index);
                track.SetStreamColor(streamColor);
                track.SetChannelColor(channelColor);
                Timeline.AddTrack(track);

                // A stream without samples keeps its track's labels.
                if (channel.Times.Length > 0)
                    track.SetSamples(channel.Times, channel.Values);
            }
        }

        public void RefreshTimelineScale()
        {
            Timeline.Duration = player.Record.Duration;
            Timeline.TimeDivisionDuration = 100000000;
            Timeline.TimeDivisionWidth = 100;
        }

        public void RefreshDuration()
        {
            var duration = player.Record.Duration;
            TimeIndicator.Duration = duration;
            DurationLabel.text = "/ " + TimeFieldElement.Format(duration, duration >= 3_600_000_000_000);
        }

        public void RefreshTimelineTimeIndicator()
        {
            TimeIndicator.SetTimeWithoutNotify(player.GetCurrentPlayTimeInNanoseconds());
        }

        public void RefreshTimelineCursor()
        {
            Timeline.SetCurrentTime(player.GetCurrentPlayTimeInNanoseconds());

            if (player.IsPlaying())
            {
                Timeline.KeepTimeCursorInView();
            }
        }

        public void RefreshDecodedRanges()
        {
            // Listed again only once the decoding changed them.
            var changes = player.Record.DecodedChanges;

            if (changes == _decodedChanges)
                return;

            _decodedChanges = changes;
            Timeline.SetDecodedRanges(player.Record.DecodedRanges());
        }

        public void RefreshPlayPauseButton()
        {
            var playing = player.IsPlaying();
            var atEnd = !playing && player.GetCurrentPlayTimeInNanoseconds() >= player.Record.Duration;
            PlayPauseButton.SetStateWithoutNotify(playing);
            PlayPauseButton.EnableInClassList("playback-controls__btn--replay", atEnd);
            PlayPauseButton.tooltip = playing ? "Pause (Space)" : atEnd ? "Play from the start (Space)" : "Play (Space)";
        }

        public void RefreshSpeed()
        {
            var speed = player.GetPlaySpeed();
            SpeedButton.text = speed.ToString("0.##", CultureInfo.InvariantCulture) + "×";
            SpeedButton.EnableInClassList("playback-controls__speed--changed", !Mathf.Approximately(speed, 1));
        }
    }
}