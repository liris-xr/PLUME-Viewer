using System;
using System.Collections.Generic;
using System.IO;
using Google.Protobuf.Reflection;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Sample.LSL;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Sample.Unity.XR;
using PLUME.Sample.Unity.XRITK;

namespace PLUME
{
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

        /// Duration in nanoseconds
        public ulong Duration { get; private set; }

        public readonly IReadOnlySamplesSortedList<FrameSample> Frames;
        public readonly IReadOnlySamplesSortedList<FrameSample> Keyframes;
        public readonly IReadOnlySamplesSortedList<RawSample<Marker>> Markers;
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
            Markers = _markers.AsReadOnly();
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
        public bool AreFramesDecoded(ulong startTime, ulong endTime)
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
        public IReadOnlyList<(ulong Start, ulong End)> DecodedRanges() => _decoder.DecodedRanges();

        /// <summary>Changes when <see cref="DecodedRanges"/> may have changed.</summary>
        public int DecodedChanges => _decoder.DecodedChanges;

        /// <summary>
        /// The time of the last keyframe at or before <paramref name="time"/>, which creates every object again: a
        /// replay of the time can start from it. 0 without such a keyframe.
        /// </summary>
        public ulong KeyframeTimeAtOrBefore(ulong time)
        {
            var index = Keyframes.FirstIndexBeforeTimestamp(time == ulong.MaxValue ? time : time + 1);
            return index < 0 ? 0 : Keyframes[index].Timestamp;
        }

        /// <summary>
        /// The frames to replay to get the state at <paramref name="time"/>: from the last keyframe at or before it.
        /// </summary>
        public IReadOnlySamplesSortedList<FrameSample> FramesToReplayUntil(ulong time) =>
            Frames.GetInTimeRange(KeyframeTimeAtOrBefore(time), time);

        /// <summary>
        /// The frames to replay to get the state just before <paramref name="time"/>: from the last keyframe at or
        /// before it.
        /// </summary>
        public IReadOnlySamplesSortedList<FrameSample> FramesToReplayBefore(ulong time)
        {
            var keyframeTime = KeyframeTimeAtOrBefore(time);
            return keyframeTime < time
                ? Frames.GetInTimeRange(keyframeTime, time - 1)
                : new SamplesSortedListSlice<FrameSample>(_frames, 0, 0);
        }

        public void Dispose()
        {
            _decoder.Dispose();
        }

        public string ToSafeString()
        {
            var recordName = metadata.Name;
            var recordStartTime = metadata.StartTime.ToDateTime();
            var formattedStartTime = recordStartTime.ToString("yyyy-MM-dd_HH-mm-ss");
            var recordSafeName = string.Join("_", recordName.Split(Path.GetInvalidFileNameChars())) + "_" + formattedStartTime;
            return recordSafeName;
        }
    }
}