using System;
using System.Collections.Generic;
using System.Linq;
using Google.Protobuf.Reflection;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.LSL;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Viewer
{
    /// <summary>A marker of a <see cref="Record"/>, e.g. the start of a task.</summary>
    public readonly struct MarkerSample
    {
        public MarkerSample(double time, string label)
        {
            Time = time;
            Label = label;
        }

        /// <summary>When it was recorded, in seconds from the record's start.</summary>
        public double Time { get; }

        public string Label { get; }
    }

    /// <summary>
    /// A record: its frames are listed, their data decoded on demand from the record file by keyframe segment, see
    /// <see cref="FrameSample.Data"/>. Disposing it stops their decoding.
    /// </summary>
    public class Record : IDisposable
    {
        public RecordMetadata metadata { get; internal set; }
        public GraphicsSettings graphicsSettings { get; internal set; }

        /// The objects the samples refer to by id.
        public RecordIds Ids { get; } = new();

        // Its duration in nanoseconds, the record format's time: addons see FullRange, in seconds.
        internal ulong Duration { get; private set; }

        /// <summary>From its start to its end, in seconds, bounded by itself.</summary>
        public TimeRange FullRange
        {
            get
            {
                var full = TimeRange.FromNanoseconds(0, Duration);
                return full.ClampedTo(full);
            }
        }

        // What replays it while an analysis generates, set by the viewer around the generation; null otherwise.
        internal RecordQueries Generation;

        /// <summary>
        /// Replays <paramref name="range"/> frame by frame, as recorded: one <see cref="Frame"/> per
        /// recorded frame, in order, the last frame before its start (what is shown at the start) then every frame in
        /// it. Intervals are irregular, the recorded app's frame rate: sum time with
        /// <see cref="Frame.Duration"/>, never by counting frames. Progress and Cancel are automatic;
        /// <c>break</c> stops early, another loop is another pass. Only inside a running analysis.
        /// </summary>
        /// <exception cref="InvalidOperationException">Outside a running analysis.</exception>
        public IAsyncEnumerable<Frame> ReplayFramesAsync(TimeRange range) =>
            (Generation ?? throw new InvalidOperationException(
                "Replay records inside an analysis: ReplayFramesAsync is only available while one generates."))
            .ReplayFrames(range);

        /// <summary>The interactions of XR interactors with interactables in <paramref name="range"/>, in time order.
        /// </summary>
        public IReadOnlyList<InteractionEvent> Interactions(TimeRange range)
        {
            var interactions = new List<InteractionEvent>();
            foreach (var sample in ObjectSamples.GetInTimeRange(range.StartNanoseconds, range.EndNanoseconds))
            {
                if (sample.Payload is XRITKInteraction interaction)
                    interactions.Add(new InteractionEvent(sample.Timestamp, interaction.Type,
                        new RecordedObject<UnityEngine.GameObject>(
                            Ids.GetGuid(Ids.GetGameObject(interaction.Interactor))),
                        new RecordedObject<UnityEngine.GameObject>(
                            Ids.GetGuid(Ids.GetGameObject(interaction.Interactable)))));
            }

            return interactions;
        }

        /// <summary>The objects of this record with a <typeparamref name="T"/> that <paramref name="set"/> holds, read
        /// from the record without replaying it; those it lists only, as they are.</summary>
        public IReadOnlyList<RecordedObject<T>> Resolve<T>(RecordedObjectSet<T> set)
            where T : UnityEngine.Object
        {
            // shortcut: objects listed are not checked against the record, those absent receiving nothing; check them
            // once an analysis needs only those present.
            if (set.Scope == RecordedObjectScope.Only)
                return set.Objects;

            // shortcut: the objects of the whole record, not only of a range; pass a range once an analysis needs it.
            var catalog = Pickers.RecordObjectCatalog.For(this);
            if (!catalog.IsBuilt)
                throw new InvalidOperationException("The record's objects are still being listed.");

            var componentTypes = typeof(T) == typeof(UnityEngine.GameObject)
                ? null
                : AnalysisParameter.RecordedTypeNames(typeof(T));
            return catalog.Objects
                .Where(info => componentTypes == null || componentTypes.Any(info.HasComponent))
                .Select(info => new RecordedObject<T>(info.Guid))
                .Where(set.Contains).ToList();
        }

        public readonly IReadOnlySamplesSortedList<FrameSample> Frames;
        public readonly IReadOnlySamplesSortedList<FrameSample> Keyframes;
        internal readonly IReadOnlySamplesSortedList<RawSample<Marker>> MarkerSamples;

        /// <summary>Its markers, in time order.</summary>
        public IEnumerable<MarkerSample> Markers => MarkerSamples.Select(sample =>
            new MarkerSample(TimeRange.ToSeconds(sample.Timestamp), sample.Payload.Label));
        public readonly IReadOnlySamplesSortedList<RawSample<InputAction>> InputActions;
        public readonly IReadOnlySamplesSortedList<RawSample<StreamSample>> LslStreamSamples;
        public readonly IReadOnlySamplesSortedList<RawSample<StreamOpen>> LslStreamOpenSamples;
        public readonly IReadOnlySamplesSortedList<RawSample<StreamClose>> LslStreamCloseSamples;
        public readonly IReadOnlySamplesSortedList<RawSample> OtherSamples;

        /// <summary>
        /// The frame samples that readers of the whole record need, see <see cref="IsObjectSample"/>: kept apart so
        /// that they do not read every frame.
        /// </summary>
        public readonly IReadOnlySamplesSortedList<RawSample> ObjectSamples;

        private readonly SamplesSortedList<FrameSample> _frames;
        private readonly SamplesSortedList<FrameSample> _keyframes;
        private readonly SamplesSortedList<RawSample<Marker>> _markers;
        private readonly SamplesSortedList<RawSample<InputAction>> _inputActions;

        // LSL samples
        private readonly SamplesSortedList<RawSample<StreamSample>> _lslStreamSamples;
        private readonly SamplesSortedList<RawSample<StreamOpen>> _lslStreamOpenSamples;
        private readonly SamplesSortedList<RawSample<StreamClose>> _lslStreamCloseSamples;

        private readonly SamplesSortedList<RawSample> _otherSamples;
        private readonly SamplesSortedList<RawSample> _objectSamples;

        private readonly FrameDecoder _decoder;

        internal Record(FrameDecoder decoder)
        {
            _decoder = decoder;

            _frames = new SamplesSortedList<FrameSample>();
            _keyframes = new SamplesSortedList<FrameSample>();
            _markers = new SamplesSortedList<RawSample<Marker>>();
            _inputActions = new SamplesSortedList<RawSample<InputAction>>();
            _lslStreamSamples = new SamplesSortedList<RawSample<StreamSample>>();
            _lslStreamOpenSamples = new SamplesSortedList<RawSample<StreamOpen>>();
            _lslStreamCloseSamples = new SamplesSortedList<RawSample<StreamClose>>();
            _otherSamples = new SamplesSortedList<RawSample>();
            _objectSamples = new SamplesSortedList<RawSample>();

            Frames = _frames.AsReadOnly();
            Keyframes = _keyframes.AsReadOnly();
            MarkerSamples = _markers.AsReadOnly();
            InputActions = _inputActions.AsReadOnly();
            LslStreamSamples = _lslStreamSamples.AsReadOnly();
            LslStreamOpenSamples = _lslStreamOpenSamples.AsReadOnly();
            LslStreamCloseSamples = _lslStreamCloseSamples.AsReadOnly();
            OtherSamples = _otherSamples.AsReadOnly();
            ObjectSamples = _objectSamples.AsReadOnly();
        }

        internal void AddFrame(FrameSample frame)
        {
            _frames.Add(frame);
            if (frame.IsKeyframe)
                _keyframes.Add(frame);
            Duration = Math.Max(Duration, frame.Timestamp);
        }

        internal void AddObjectSamples(IEnumerable<RawSample> samples)
        {
            foreach (var sample in samples)
                _objectSamples.Add(sample);
        }

        internal void AddMarkerSample(RawSample<Marker> marker)
        {
            _markers.Add(marker);
            Duration = Math.Max(Duration, marker.Timestamp);
        }

        internal void AddInputActionSample(RawSample<InputAction> inputAction)
        {
            _inputActions.Add(inputAction);
            Duration = Math.Max(Duration, inputAction.Timestamp);
        }

        internal void AddStreamSample(RawSample<StreamSample> streamRawSample)
        {
            _lslStreamSamples.Add(streamRawSample);
            Duration = Math.Max(Duration, streamRawSample.Timestamp);
        }

        internal void AddStreamOpenSample(RawSample<StreamOpen> streamOpen)
        {
            _lslStreamOpenSamples.Add(streamOpen);
            Duration = Math.Max(Duration, streamOpen.Timestamp);
        }

        internal void AddStreamCloseSample(RawSample<StreamClose> streamClose)
        {
            _lslStreamCloseSamples.Add(streamClose);
            Duration = Math.Max(Duration, streamClose.Timestamp);
        }

        internal void AddOtherSample(RawSample sample)
        {
            _otherSamples.Add(sample);
            Duration = Math.Max(Duration, sample.Timestamp);
        }
        
        /// <summary>
        /// Whether the sample creates, destroys, updates or reparents an object, creates a component (every component
        /// type has a "&lt;Type&gt;Create" sample), is an interaction, or describes the XR rig (to tell where the eye
        /// gaze comes from).
        /// </summary>
        internal static bool IsObjectSample(MessageDescriptor type, ReadOnlySpan<byte> payload) =>
            type == GameObjectUpdate.Descriptor || type == GameObjectDestroy.Descriptor ||
            type == XRITKInteraction.Descriptor || type.Name.EndsWith("Create", StringComparison.Ordinal) ||
            type == TransformUpdate.Descriptor &&
            SampleReader.HasField(payload, TransformUpdate.ParentTransformFieldNumber) ||
            type == TrackedPoseDriverUpdate.Descriptor || type == TrackedPoseDriverDestroy.Descriptor ||
            type == LegacyTrackedPoseDriverUpdate.Descriptor || type == LegacyTrackedPoseDriverDestroy.Descriptor ||
            type == XROriginUpdate.Descriptor || type == XROriginDestroy.Descriptor;

        /// <summary>
        /// Whether the frames from <paramref name="startTime"/> to <paramref name="endTime"/> are decoded, requesting
        /// their decoding if not.
        /// </summary>
        internal bool AreFramesDecoded(ulong startTime, ulong endTime)
        {
            var frames = Frames.GetInTimeRange(startTime, endTime);
            return frames.Count == 0 || _decoder.AreDecoded(frames[0], frames[frames.Count - 1]);
        }

        /// <summary>The data of the frame at exactly the time, read on its own if not decoded: none without one.</summary>
        internal IReadOnlyList<RawSample> FrameDataAt(ulong time)
        {
            var frames = Frames.GetInTimeRange(time, time);
            return frames.Count == 0 ? Array.Empty<RawSample>() : _decoder.ReadData(frames[0]);
        }

        /// <summary>The time ranges whose frames are decoded.</summary>
        public IReadOnlyList<TimeRange> DecodedRanges() =>
            _decoder.DecodedRanges().Select(range => TimeRange.FromNanoseconds(range.Start, range.End)).ToList();

        /// <summary>Changes when <see cref="DecodedRanges"/> may have changed.</summary>
        public int DecodedChanges => _decoder.DecodedChanges;

        /// <summary>
        /// The time of the last keyframe at or before <paramref name="time"/>, which creates every object again: a
        /// replay of the time can start from it. 0 without such a keyframe.
        /// </summary>
        internal ulong KeyframeTimeAtOrBefore(ulong time)
        {
            var index = Keyframes.FirstIndexBeforeTimestamp(time == ulong.MaxValue ? time : time + 1);
            return index < 0 ? 0 : Keyframes[index].Timestamp;
        }

        /// <summary>
        /// The frames to replay to get the state at <paramref name="time"/>: from the last keyframe at or before it.
        /// </summary>
        internal IReadOnlySamplesSortedList<FrameSample> FramesToReplayUntil(ulong time) =>
            Frames.GetInTimeRange(KeyframeTimeAtOrBefore(time), time);

        public void Dispose()
        {
            _decoder.Dispose();
        }
    }
}