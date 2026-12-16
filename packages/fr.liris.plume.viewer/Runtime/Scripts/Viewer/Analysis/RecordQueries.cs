using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using PLUME.Sample.LSL;
using PLUME.Sample.Unity.XRITK;
using PLUME.UI.Element;
using PLUME.Viewer.Player;
using UnityEngine;
using Marker = PLUME.Sample.Common.Marker;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// What the analyses ask of a record over a time range: the frames holding it, each with how long it is held and
    /// the objects replayed then, found by record identifier (see <see cref="HeldFrames"/>); which of the objects asked
    /// for were never there (see <see cref="Missing"/>); the interactions and the markers in it; the channels of the
    /// LSL streams. The replay, the waits for the frames to be decoded, the time slicing and the record's identifiers
    /// stay behind it. One time-range rule for every analysis: the range's start holds the state of the last frame
    /// before it. The viewer makes one per generation (see <see cref="AnalysisParameters.Queries"/>), which it goes on
    /// with at each frame and can cancel.
    /// </summary>
    public sealed class RecordQueries : IDisposable
    {
        private readonly RecordAssetBundle _assets;
        private readonly Transform _playerModulesRoot;
        private readonly Action<float> _progress;

        // The record identifiers found as objects in the frames held so far.
        private readonly HashSet<Guid> _found = new();

        // The GameObjects hidden in the frame held now, by instance id (see HeldFrame.Hide).
        private readonly HashSet<int> _hidden = new();

        private Replay _replay;

        // Made at the first ray a frame held casts (see Rays).
        private SceneHits _rays;

        // The generation waiting for the next frame, which Resume goes on with, and whether it was cancelled.
        private Action _waitingForFrame;
        private bool _cancelled;

        /// <param name="playerModulesRoot">The player modules, of which the replay of the frames held plays with
        /// copies (see <see cref="Replay"/>).</param>
        /// <param name="timeRange">The time range asked about.</param>
        /// <param name="progress">Told how much of the frames held is replayed, from 0 to 1.</param>
        internal RecordQueries(Record record, RecordAssetBundle assets, Transform playerModulesRoot,
            TimeRange timeRange, Action<float> progress = null)
        {
            Record = record;
            _assets = assets;
            _playerModulesRoot = playerModulesRoot;
            TimeRange = timeRange;
            _progress = progress;
        }

        /// <summary>The record asked about.</summary>
        public Record Record { get; }

        /// <summary>The time range asked about.</summary>
        public TimeRange TimeRange { get; }

        /// <summary>
        /// Replays the frames holding the time range, the last frame before its start then the frames in it (see
        /// <see cref="Analysis.HeldFrames"/>), and calls <paramref name="held"/> with each one held for some time in
        /// the range, once replayed: their times held sum to the range's length, unless it starts before the record's
        /// first frame. It waits for the frames to be decoded, and for the next frame every 33 ms not to freeze the
        /// viewer: cancelling the generation stops it there.
        /// </summary>
        public async Task HeldFrames(Action<HeldFrame> held)
        {
            // Opened once frames are asked for: the other queries replay nothing.
            _replay ??= new Replay(Record, _assets, _playerModulesRoot, false);

            var (start, end) = (TimeRange.StartNanoseconds, TimeRange.EndNanoseconds);
            var timestamps = Analysis.HeldFrames.Timestamps(Record, start, end);
            var weights = Analysis.HeldFrames.Weights(timestamps, start, end);

            var playing = _replay.PlayThrough(timestamps, i =>
            {
                if (weights[i] > 0)
                {
                    _hidden.Clear();
                    held(new HeldFrame(this, _replay.Context, _found, _hidden, timestamps[i], weights[i]));
                }
                _progress?.Invoke((float)i / timestamps.Count);
            });
            while (playing.MoveNext())
                await NextFrame();

            _progress?.Invoke(1);
        }

        /// <summary>Waits for the viewer's next frame, on its main thread (see <see cref="Resume"/>); throws an
        /// <see cref="OperationCanceledException"/> once the generation is cancelled (see <see cref="Cancel"/>).
        /// </summary>
        internal FrameAwaiter NextFrame() => new(this);

        /// <summary>Goes on with the generation waiting for the next frame, if any: the viewer calls it once per frame.
        /// </summary>
        internal void Resume()
        {
            var waiting = _waitingForFrame;
            _waitingForFrame = null;
            waiting?.Invoke();
        }

        /// <summary>Cancels the generation: it stops where it waits for the next frame, at once.</summary>
        internal void Cancel()
        {
            _cancelled = true;
            Resume();
        }

        /// <summary>
        /// What to tell the user of the <paramref name="objects"/> that no frame held so far had (see
        /// <see cref="HeldFrame.ObjectOf{T}"/>), logged with their identifiers, or null when every one was there: the
        /// analyses' one message for missing objects, e.g. "The caster isn't in the scene between 0:00:01.000 and
        /// 0:00:05.000. Choose another object or widen the time range." for one, "2 of 5 receivers aren't in the scene
        /// between 0:00:01.000 and 0:00:05.000." for several.
        /// </summary>
        /// <param name="what">What an object is to the analysis, e.g. "caster".</param>
        public string Missing<T>(string what, params RecordedObject<T>[] objects) where T : Object
        {
            var missing = objects.Select(recorded => recorded.Guid).Where(id => !_found.Contains(id)).ToList();
            if (missing.Count == 0)
                return null;

            var between = Between(TimeRange);
            var message = objects.Length == 1
                ? $"The {what} isn't in the scene {between}. Choose another object or widen the time range."
                : $"{missing.Count} of {objects.Length} {what}s aren't in the scene {between}.";
            Debug.LogWarning($"{message} Not found: {string.Join(", ", missing)}");
            return message;
        }

        /// <summary>The interactions of XR interactors with interactables in the time range, in time order.</summary>
        public List<InteractionEvent> Interactions()
        {
            var ids = Record.Ids;
            var interactions = new List<InteractionEvent>();

            var samples = Record.ObjectSamples.GetInTimeRange(TimeRange.StartNanoseconds, TimeRange.EndNanoseconds);
            foreach (var sample in samples)
            {
                if (sample.Payload is XRITKInteraction interaction)
                    interactions.Add(new InteractionEvent(sample.Timestamp, interaction.Type,
                        new RecordedObject<GameObject>(ids.GetGuid(ids.GetGameObject(interaction.Interactor))),
                        new RecordedObject<GameObject>(ids.GetGuid(ids.GetGameObject(interaction.Interactable)))));
            }

            return interactions;
        }

        /// <summary>The markers in the time range, in time order.</summary>
        public IReadOnlyList<RawSample<Marker>> Markers() =>
            Record.Markers.GetInTimeRange(TimeRange.StartNanoseconds, TimeRange.EndNanoseconds);

        /// <summary>
        /// The channels of the record's numeric LSL streams, whatever the time range, stream after stream in the order
        /// they opened, with their samples: a stream opened again (e.g. the recorder reconnected to it) keeps its
        /// channels, and the string streams are left out.
        /// </summary>
        public List<LslChannel> LslChannels()
        {
            var streams = new Dictionary<string, LslChannel[]>();
            var channels = new List<LslChannel>();

            foreach (var s in Record.LslStreamOpenSamples)
            {
                var streamOpen = s.Payload;
                var xmlInfo = XElement.Parse(streamOpen.XmlHeader);
                var streamName = xmlInfo.Element("name")!.Value;
                var channelFormat = xmlInfo.Element("channel_format")!.Value;
                var channelCount = int.Parse(xmlInfo.Element("channel_count")!.Value, CultureInfo.InvariantCulture);
                var nominalSamplingRate =
                    float.Parse(xmlInfo.Element("nominal_srate")!.Value, CultureInfo.InvariantCulture);

                if (channelFormat == "string" || streams.ContainsKey(streamOpen.StreamId))
                    continue;

                var streamChannels = new LslChannel[channelCount];
                for (var channelIdx = 0; channelIdx < channelCount; channelIdx++)
                    streamChannels[channelIdx] = new LslChannel(streamName, nominalSamplingRate, channelIdx);

                streams.Add(streamOpen.StreamId, streamChannels);
                channels.AddRange(streamChannels);
            }

            foreach (var streamSamples in Record.LslStreamSamples.GroupBy(s => s.Payload.StreamId))
            {
                if (!streams.TryGetValue(streamSamples.Key, out var streamChannels))
                    continue;

                // The samples of every channel in a single pass over those of the stream, sorted by time.
                var times = new List<double>[streamChannels.Length];
                var values = new List<float>[streamChannels.Length];

                for (var channelIdx = 0; channelIdx < streamChannels.Length; ++channelIdx)
                {
                    times[channelIdx] = new List<double>();
                    values[channelIdx] = new List<float>();
                }

                foreach (var sample in streamSamples)
                {
                    for (var channelIdx = 0; channelIdx < streamChannels.Length; ++channelIdx)
                    {
                        if (!TryGetChannelValue(sample.Payload, channelIdx, out var value))
                            continue;

                        times[channelIdx].Add(sample.Timestamp);
                        values[channelIdx].Add(value);
                    }
                }

                for (var channelIdx = 0; channelIdx < streamChannels.Length; ++channelIdx)
                {
                    streamChannels[channelIdx].Times = times[channelIdx].ToArray();
                    streamChannels[channelIdx].Values = values[channelIdx].ToArray();
                }
            }

            return channels;
        }

        // False for a channel the sample lacks, a NaN or a non-numeric sample.
        private static bool TryGetChannelValue(StreamSample sample, int channel, out float value)
        {
            value = sample.ValuesCase switch
            {
                StreamSample.ValuesOneofCase.FloatValues when channel < sample.FloatValues.Value.Count =>
                    sample.FloatValues.Value[channel],
                StreamSample.ValuesOneofCase.DoubleValues when channel < sample.DoubleValues.Value.Count =>
                    (float)sample.DoubleValues.Value[channel],
                StreamSample.ValuesOneofCase.Int8Values when channel < sample.Int8Values.Value.Count =>
                    sample.Int8Values.Value[channel],
                StreamSample.ValuesOneofCase.Int16Values when channel < sample.Int16Values.Value.Count =>
                    sample.Int16Values.Value[channel],
                StreamSample.ValuesOneofCase.Int32Values when channel < sample.Int32Values.Value.Count =>
                    sample.Int32Values.Value[channel],
                StreamSample.ValuesOneofCase.Int64Values when channel < sample.Int64Values.Value.Count =>
                    sample.Int64Values.Value[channel],
                _ => float.NaN
            };

            return !float.IsNaN(value);
        }

        /// <summary>A time range for the user, e.g. "between 0:00:01.000 and 0:00:05.000".</summary>
        public static string Between(TimeRange timeRange) =>
            $"between {TimeFieldElement.Format(timeRange.StartNanoseconds, true)} and " +
            $"{TimeFieldElement.Format(timeRange.EndNanoseconds, true)}";

        /// <summary>Casts the rays of the frames held (see <see cref="HeldFrame.Raycast"/>), each the single texel of
        /// its image.</summary>
        internal SceneHits Rays => _rays ??= new SceneHits(1);

        /// <summary>Disposes the replay of the frames held, if any, which hands the scene back to the main replay.
        /// </summary>
        public void Dispose()
        {
            _replay?.Dispose();
            _replay = null;
            _rays?.Dispose();
            _rays = null;
        }

        /// <summary>What awaits the next frame: see <see cref="NextFrame"/>.</summary>
        internal readonly struct FrameAwaiter : INotifyCompletion
        {
            private readonly RecordQueries _queries;

            public FrameAwaiter(RecordQueries queries) => _queries = queries;

            public FrameAwaiter GetAwaiter() => this;

            public bool IsCompleted => _queries._cancelled;

            public void OnCompleted(Action continuation) => _queries._waitingForFrame = continuation;

            public void GetResult()
            {
                if (_queries._cancelled)
                    throw new OperationCanceledException("The generation was cancelled.");
            }
        }
    }

    /// <summary>
    /// A frame holding part of a time range, replayed: valid while <see cref="RecordQueries.HeldFrames"/> calls back
    /// with it, the replay then playing on.
    /// </summary>
    public readonly struct HeldFrame
    {
        // What it is held for, which casts its rays.
        private readonly RecordQueries _queries;

        // The record identifiers found as objects so far, of which RecordQueries.Missing tells the others.
        private readonly HashSet<Guid> _found;

        // The GameObjects hidden in this frame so far, by instance id: emptied at every frame.
        private readonly HashSet<int> _hidden;

        internal HeldFrame(RecordQueries queries, PlayerContext context, HashSet<Guid> found, HashSet<int> hidden,
            ulong timestamp, ulong held)
        {
            _queries = queries;
            Context = context;
            _found = found;
            _hidden = hidden;
            Timestamp = timestamp;
            Time = TimeRange.ToSeconds(timestamp);
            Duration = TimeRange.ToSeconds(held);
        }

        /// <summary>The frame's time, in seconds of the record, before the range's start for the frame holding it.
        /// </summary>
        public double Time { get; }

        /// <summary>The seconds it is held in the range: from its time, or the range's start, to the next frame, or
        /// the range's end.</summary>
        public double Duration { get; }

        // Its time in the record format, e.g. for the gaze sampled then.
        internal ulong Timestamp { get; }

        /// <summary>The objects replayed, with their record identifiers, e.g. for a plot brick (see
        /// <see cref="SpatialValues.ValuesOf"/>).</summary>
        public PlayerContext Context { get; }

        /// <summary>The replayed GameObject of a recorded object, or null while the frame has none: one the record has
        /// not created yet or destroyed.</summary>
        public GameObject ObjectOf<T>(RecordedObject<T> recordedObject) where T : Object => ObjectOf(recordedObject.Guid);

        // The replayed GameObject of a record identifier, that of a GameObject or of its Transform, or null while the
        // frame has none, or for no object (e.g. another component or an asset).
        internal GameObject ObjectOf(Guid id)
        {
            var instanceId = Context.GetReplayInstanceId(id);
            // Identifiers of transforms, components and assets share the same map.
            var transform = instanceId.HasValue ? Context.FindTransformOf(instanceId.Value) : null;

            if (transform == null)
                return null;

            _found.Add(id);
            return transform.gameObject;
        }

        /// <summary>The pose of a recorded object (see <see cref="ObjectOf{T}"/>), or null while the frame has none.
        /// </summary>
        public ObjectPose? PoseOf<T>(RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject);
            if (go == null)
                return null;
            return new ObjectPose(go.transform);
        }

        /// <summary>
        /// The first surface a ray hits in this frame, or null for none within <see cref="SceneHits.MaxRayDistance"/>
        /// of its origin: the scene as Unity draws it, without colliders (see <see cref="SceneHits"/>), the renderers
        /// and the UI graphics of the canvases in the scene, world space ones or those of a camera where they were
        /// recorded, never overlay ones, on the layers of <paramref name="layerMask"/>, as <c>Physics.Raycast</c>
        /// takes it, each LOD group at its finest level, faces seen from the front only, through the objects hidden so
        /// far (see <see cref="Hide{T}(RecordedObject{T})"/>); not terrains. Exact: it draws the ray and waits for the
        /// GPU, one round trip per call: about 0.13 ms over a test scene of two renderers, plus about 0.4 µs per
        /// renderer of the replay, culled at each call.
        /// </summary>
        /// <param name="layerMask">The layers hit, e.g. a camera's culling mask; all by default.</param>
        public SceneHit? Raycast(Ray ray, int layerMask = ~0) =>
            _queries.Rays.Raycast(Context, ray, layerMask, IsHidden);

        /// <summary>
        /// Leaves a recorded object and its children out of this frame's geometry, for its analysis only: the
        /// <see cref="HeatmapProjection.Add"/>s after it neither draw it in front of their receivers nor give it
        /// values, and the rays cast (see <see cref="Raycast"/>) and gaze hits drawn after it see through it (see
        /// <see cref="PLUME.Viewer.Gaze.GazeOverTime.AddTimeToObjectHit"/>), e.g. for a position heatmap not to be
        /// shadowed by the body under its caster. <see cref="ObjectOf{T}"/> and <see cref="PoseOf{T}"/> still find
        /// it: no object is changed, and the next frame shows it again. Nothing while the frame has none. Not for
        /// visualizers yet, where it would hide the object in their viewport.
        /// </summary>
        public void Hide<T>(RecordedObject<T> recordedObject) where T : Object
        {
            var go = ObjectOf(recordedObject);
            if (go == null)
                return;

            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                _hidden.Add(t.gameObject.GetInstanceID());
        }

        /// <summary>Leaves each of the recorded objects and their children out of this frame's geometry: see
        /// <see cref="Hide{T}(RecordedObject{T})"/>.</summary>
        public void Hide<T>(IEnumerable<RecordedObject<T>> recordedObjects) where T : Object
        {
            foreach (var recordedObject in recordedObjects)
                Hide(recordedObject);
        }

        /// <summary>Whether the GameObject of a component is hidden in this frame so far (see
        /// <see cref="Hide{T}(RecordedObject{T})"/>).</summary>
        internal bool IsHidden(Component component) =>
            _hidden.Count > 0 && _hidden.Contains(component.gameObject.GetInstanceID());

        /// <summary>The GameObjects the frame has, active or not, with their record identifiers, e.g. to measure every
        /// object for a value per object (see <see cref="SpatialValues.Add"/>).</summary>
        public IEnumerable<(Guid Id, GameObject GameObject)> Objects
        {
            get
            {
                var context = Context;
                return context.GetAllGameObjects()
                    .Select(go => (Id: context.GetRecordIdentifier(go.GetInstanceID()), GameObject: go))
                    .Where(entry => entry.Id != Guid.Empty);
            }
        }
    }

    /// <summary>
    /// Where a replayed object is at a held frame: its world position and rotation, and its local to world matrix,
    /// its parents' scale included.
    /// </summary>
    public readonly struct ObjectPose
    {
        internal ObjectPose(Transform transform)
        {
            Position = transform.position;
            Rotation = transform.rotation;
            LocalToWorld = transform.localToWorldMatrix;
        }

        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public Matrix4x4 LocalToWorld { get; }
    }

    /// <summary>An interaction of an XR interactor with an interactable, by the record identifiers of their
    /// GameObjects.</summary>
    public readonly struct InteractionEvent
    {
        internal InteractionEvent(ulong time, XRITKInteractionType type, RecordedObject<GameObject> interactor,
            RecordedObject<GameObject> interactable)
        {
            Time = TimeRange.ToSeconds(time);
            Type = type;
            Interactor = interactor;
            Interactable = interactable;
        }

        /// <summary>In seconds of the record.</summary>
        public double Time { get; }

        public XRITKInteractionType Type { get; }
        public RecordedObject<GameObject> Interactor { get; }
        public RecordedObject<GameObject> Interactable { get; }
    }

    /// <summary>
    /// A channel of an LSL stream of the record, with its samples: their times, in nanoseconds (as doubles, as the
    /// timeline draws them), and their values.
    /// </summary>
    public sealed class LslChannel
    {
        internal LslChannel(string streamName, float nominalSamplingRate, int index)
        {
            StreamName = streamName;
            NominalSamplingRate = nominalSamplingRate;
            Index = index;
        }

        public string StreamName { get; }

        /// <summary>The stream's, in Hz.</summary>
        public float NominalSamplingRate { get; }

        /// <summary>The channel's index in its stream.</summary>
        public int Index { get; }

        public double[] Times { get; internal set; } = Array.Empty<double>();
        public float[] Values { get; internal set; } = Array.Empty<float>();
    }
}
