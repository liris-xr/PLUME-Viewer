using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static PLUME.Viewer.Analyses.GazeFixations.GazeGeometry;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    // What a sample's gaze lands on: an object, unidentified geometry or the sky; for an object, with the unit it
    // counts as for the majority, which does not tell anchors apart.
    internal readonly struct Anchor : IEquatable<Anchor>
    {
        public Anchor(FixationTarget target, RecordedObject<GameObject> obj,
            RecordedObject<GameObject> unit = default)
        {
            Target = target;
            Object = obj;
            Unit = unit;
        }

        public FixationTarget Target { get; }
        public RecordedObject<GameObject> Object { get; }
        public RecordedObject<GameObject> Unit { get; }

        public bool IsOfUnit(Anchor other) => Target == other.Target && Unit == other.Unit;

        public bool Equals(Anchor other) => Target == other.Target && Object == other.Object;
        public override bool Equals(object obj) => obj is Anchor other && Equals(other);
        public override int GetHashCode() => (int)Target * 397 ^ Object.GetHashCode();
        public static bool operator ==(Anchor left, Anchor right) => left.Equals(right);
        public static bool operator !=(Anchor left, Anchor right) => !left.Equals(right);
    }

    // A sample, where its gaze lands in the frame of what it hits, the point of the surface hit, and the window's
    // anchor it was measured against, posed then: frames pass, so poses are kept.
    internal readonly struct Landing
    {
        public Landing(GazeSample sample, Anchor own, Vector3 local, Vector3 normal, Pose ownPose,
            SurfacePoint? surface = null, Anchor? measuredAgainst = null, Pose anchorPose = default)
        {
            Sample = sample;
            Own = own;
            Local = local;
            Normal = normal;
            OwnPose = ownPose;
            Surface = surface;
            MeasuredAgainst = measuredAgainst;
            AnchorPose = anchorPose;
        }

        public GazeSample Sample { get; }
        public Anchor Own { get; }
        public Vector3 Local { get; }
        public Vector3 Normal { get; }
        public Pose OwnPose { get; }
        public SurfacePoint? Surface { get; }
        public Anchor? MeasuredAgainst { get; }
        public Pose AnchorPose { get; }

        // Where it landed, on what it hit, as it hit it: before a window frames it.
        public AnchoredSpot Spot => new(Own.Target, Own.Object, Local, Normal, Surface);

        // Where it landed in the world: for the sky, its direction.
        public AnchoredSpot InWorld => Own.Target == FixationTarget.Sky
            ? new AnchoredSpot(FixationTarget.Sky, default, Sample.Pose.forward)
            : new AnchoredSpot(FixationTarget.World, default, Place(OwnPose, Local));

        public Landing Against(Anchor anchor, Pose pose) =>
            new(Sample, Own, Local, Normal, OwnPose, Surface, anchor, pose);

        // Where it lands in another frame of what it hits.
        public Landing Reframed(Pose pose) => new(Sample, Own,
            Quaternion.Inverse(pose.rotation) * (Place(OwnPose, Local) - pose.position), Normal, pose, Surface,
            MeasuredAgainst, AnchorPose);

        // In the frame of an anchor moved by -delta along its axes, which adds delta to where it lands.
        public Landing Shifted(Anchor anchor, Vector3 delta)
        {
            Pose Shift(Pose pose) => new(pose.position - pose.rotation * delta, pose.rotation);
            var anchorPose = MeasuredAgainst == anchor ? Shift(AnchorPose) : AnchorPose;
            return Own == anchor
                ? new Landing(Sample, Own, Local + delta, Normal, Shift(OwnPose), Surface, MeasuredAgainst,
                    anchorPose)
                : new Landing(Sample, Own, Local, Normal, OwnPose, Surface, MeasuredAgainst, anchorPose);
        }

        // The pose of an anchor at its time, if it was read.
        public Pose? PoseFor(Anchor anchor) =>
            Own == anchor ? OwnPose : MeasuredAgainst == anchor ? AnchorPose : null;
    }

    // Samples in a row, the sum of where they land on each anchor, in the order first hit, and where their gaze is
    // from the spot of each anchor they are posed on, and from a spot in the world. On an object, from the first
    // point of its surface hit, its reference, kept with where it was in the object then, or from the object's
    // origin when the first sample on it hits no surface; its spot is where the first sample on it landed.
    internal sealed class FixationWindow
    {
        private readonly List<Entry> _landings = new();
        // Where the first sample landed in the world, and the gaze from there.
        private readonly AnchoredSpot _worldSpot;
        private readonly GazeSpread _world = new();
        // Until when its last sample was held on (see GazeSample.HeldUntil).
        private double _heldUntil = double.NegativeInfinity;

        public FixationWindow(Landing first)
        {
            _worldSpot = first.InWorld;
            Add(first);
            Landed.Add(first);
        }

        public List<Landing> Samples { get; } = new();

        // Its samples as they landed, before the window framed them.
        public List<Landing> Landed { get; } = new();

        public double Start => Samples[0].Sample.Time;
        public double End => Math.Max(Samples[^1].Sample.Time, _heldUntil);
        public double Duration => End - Start;

        public Anchor Majority => MajorityWith(null);

        public void HoldUntil(double time) => _heldUntil = time;

        // The anchor most samples hit of the unit most samples hit, one more sample on an anchor unless null; the
        // first hit on a tie.
        public Anchor MajorityWith(Anchor? extra)
        {
            Entry best = null;
            int bestOfUnit = 0, bestCount = 0;
            foreach (var entry in _landings)
            {
                var ofUnit = extra is { } more && more.IsOfUnit(entry.Anchor) ? 1 : 0;
                foreach (var other in _landings)
                    if (other.Anchor.IsOfUnit(entry.Anchor))
                        ofUnit += other.Count;
                var count = entry.Count + (extra == entry.Anchor ? 1 : 0);
                if (best == null || ofUnit > bestOfUnit ||
                    ofUnit == bestOfUnit && entry.Anchor.IsOfUnit(best.Anchor) && count > bestCount)
                    (best, bestOfUnit, bestCount) = (entry, ofUnit, count);
            }

            return best.Anchor;
        }

        public Vector3 Centroid(Anchor anchor)
        {
            var landing = EntryOf(anchor);
            return landing.Sum / landing.Count;
        }

        // How much farther from its reference than from the earlier window's a point of the anchor lands; none
        // when the earlier did not land on it.
        public Vector3 Shift(FixationWindow earlier, Anchor anchor) => earlier.EntryOf(anchor) != null
            ? ReferenceLocal(anchor) - earlier.ReferenceLocal(anchor)
            : Vector3.zero;

        // The pose of an anchor's frame in the window at the sample's time, null while its object is gone.
        public Pose? PoseOf(Anchor anchor, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
        {
            if (anchor.Target != FixationTarget.Object)
                return Pose.identity;
            if (poseOf(anchor.Object) is not { } pose)
                return null;
            return ReferenceOf(anchor) is { } reference ? SurfacePose(reference, pose, locate) : pose;
        }

        // The landing in the window's frame of what it hits.
        public Landing InFrame(Landing landing, Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
            ReferenceOf(landing.Own) is { } reference
                ? landing.Reframed(SurfacePose(reference, landing.OwnPose, locate))
                : landing;

        // Whether the window, given a sample posed on the anchor it is on, stays within a dispersion on that anchor
        // or, for an object, in the world.
        public bool Holds(Landing landing, Anchor anchor, float dispersion)
        {
            var entry = EntryOf(anchor);
            if (entry.Spread.With(GazeFrom(entry, landing)) <= dispersion)
                return true;
            return anchor.Target == FixationTarget.Object &&
                   _world.With(Across(landing.Sample.Pose.forward, TowardsWorld(landing.Sample.Pose))) <=
                   dispersion;
        }

        public void Add(Landing landing)
        {
            if (EntryOf(landing.Own) is { } counted)
            {
                counted.Count++;
                counted.Sum += landing.Local;
                counted.Normals += landing.Normal;
            }
            else
            {
                // The first on an object's surface is its reference.
                (SurfacePoint, Vector3)? reference = null;
                if (landing.Surface is { } surface)
                {
                    reference = (surface, landing.Local);
                    landing = landing.Reframed(new Pose(Place(landing.OwnPose, landing.Local),
                        landing.OwnPose.rotation));
                }

                var entry = new Entry
                {
                    Anchor = landing.Own, Count = 1, Sum = landing.Local, Normals = landing.Normal,
                    Reference = reference, Spot = landing.Local
                };
                _landings.Add(entry);
                // shortcut: the samples before, for it to be on all of them should most samples come to hit it,
                // are taken from its spot where it is now, exact on static objects; poses are not kept per frame.
                foreach (var before in Samples)
                    entry.Spread.Add(Across(before.Sample.Pose.forward,
                        Towards(entry.Anchor, entry.Spot, before.Sample.Pose, landing.OwnPose)));
            }

            Samples.Add(landing);
            EntryOf(landing.Own).Spread.Add(GazeFrom(EntryOf(landing.Own), landing));
            if (landing.MeasuredAgainst is { } against && against != landing.Own)
                EntryOf(against).Spread.Add(GazeFrom(EntryOf(against), landing));
            _world.Add(Across(landing.Sample.Pose.forward, TowardsWorld(landing.Sample.Pose)));
        }

        // The distance between the mean gazes of it and a later window on an anchor, in degrees, and the
        // dispersion of both together: the later's gaze from its spot taken from the earlier's, as far from it as
        // its spot is seen from its first sample.
        public (float Distance, float Dispersion) MergedOn(FixationWindow later, Anchor anchor)
        {
            var theirs = later.EntryOf(anchor);
            return EntryOf(anchor).Spread.Merged(theirs.Spread, later.SpotShift(this, theirs));
        }

        public (float Distance, float Dispersion) MergedInWorld(FixationWindow later) =>
            _world.Merged(later._world, later.WorldShift(this));

        // shortcut: from one reference to the other by where they were in their object, exact on rigid objects;
        // the merge gap is too short for a surface to deform much.
        public void Merge(FixationWindow later)
        {
            var worldShift = later.WorldShift(this);
            foreach (var entry in later._landings)
            {
                // As MergedOn has it, before the samples move to this window's frame.
                var spotShift = later.SpotShift(this, entry);
                var shift = later.Shift(this, entry.Anchor);
                for (var i = 0; i < later.Samples.Count; i++)
                    later.Samples[i] = later.Samples[i].Shifted(entry.Anchor, shift);
                entry.Sum += entry.Count * shift;
                if (EntryOf(entry.Anchor) is not { } counted)
                {
                    // An anchor keeps the reference of the first entry counted on it.
                    _landings.Add(entry);
                    continue;
                }

                counted.Count += entry.Count;
                counted.Sum += entry.Sum;
                counted.Normals += entry.Normals;
                counted.Spread.Merge(entry.Spread, spotShift);
            }

            _world.Merge(later._world, worldShift);
            Samples.AddRange(later.Samples);
            _heldUntil = Math.Max(_heldUntil, later._heldUntil);
        }

        // On the spot of the majority anchor, re-placed at each sample its pose was read at, if its gaze held
        // within a dispersion there; else in the world.
        public GazeFixation ToFixation(float dispersion) => ToFixation(dispersion, Start, End);

        // Of its samples from one time to another, on the spot of the whole window, e.g. a still stretch between
        // smooth pursuits of the object (see Followed).
        public GazeFixation ToFixation(float dispersion, double from, double to)
        {
            var anchor = Majority;
            var entry = EntryOf(anchor);
            var whole = from <= Start && to >= End;
            var samples = whole
                ? Samples
                : Samples.Where(sample => sample.Sample.Time >= from && sample.Sample.Time <= to).ToList();
            var eye = samples.Aggregate(Vector3.zero, (sum, sample) => sum + sample.Sample.Pose.position) /
                      samples.Count;
            if (anchor.Target == FixationTarget.Object && entry.Spread.Dispersion > dispersion)
                return InWorld(eye);

            var centroid = Centroid(anchor);
            var posed = samples.Where(sample => sample.PoseFor(anchor) != null)
                .Select(sample => (Eye: sample.Sample.Pose, Pose: sample.PoseFor(anchor).Value)).ToList();
            var sky = anchor.Target == FixationTarget.Sky;
            Vector3? world = sky
                ? null
                : posed.Aggregate(Vector3.zero, (sum, sample) => sum + Place(sample.Pose, centroid)) / posed.Count;
            var distance = sky
                ? float.PositiveInfinity
                : posed.Average(sample => Vector3.Distance(sample.Eye.position, Place(sample.Pose, centroid)));
            var normal = entry.Normals.normalized;
            var reference = ReferenceOf(anchor);
            return new GazeFixation(Math.Max(from, Start), Math.Min(to, End),
                new AnchoredSpot(anchor.Target, anchor.Object,
                    sky ? centroid.normalized : centroid + ReferenceLocal(anchor), normal, reference?.Point,
                    reference != null ? centroid : Vector3.zero), world, eye, distance,
                whole ? entry.Spread.Dispersion : DispersionOf(samples, entry), samples.Count);
        }

        // The largest angle between the gaze of samples posed on an entry's anchor and their mean, in degrees.
        private static float DispersionOf(List<Landing> samples, Entry entry)
        {
            var gazes = samples.Where(sample => sample.PoseFor(entry.Anchor) != null)
                .Select(sample => GazeFrom(entry, sample)).ToList();
            var mean = gazes.Aggregate(Vector2.zero, (sum, gaze) => sum + gaze) / gazes.Count;
            return gazes.Max(gaze => (gaze - mean).magnitude);
        }

        // Where the spot of its majority anchor, an object's, was in the world at each sample posed on it: when,
        // from which eye.
        public List<(double Time, Pose Eye, Vector3 Spot)> SpotTrack()
        {
            var anchor = Majority;
            var centroid = Centroid(anchor);
            return Samples.Where(sample => sample.PoseFor(anchor) != null)
                .Select(sample => (sample.Sample.Time, sample.Sample.Pose,
                    Place(sample.PoseFor(anchor).Value, centroid))).ToList();
        }

        // Static in the world, at the mean of the points hit.
        private GazeFixation InWorld(Vector3 eye)
        {
            var hits = Samples.Where(sample => sample.Own.Target != FixationTarget.Sky).ToList();
            var spot = hits.Aggregate(Vector3.zero, (sum, hit) => sum + Place(hit.OwnPose, hit.Local)) / hits.Count;
            var normal = hits.Aggregate(Vector3.zero, (sum, hit) => sum + hit.OwnPose.rotation * hit.Normal)
                .normalized;
            var distance = Samples.Average(sample => Vector3.Distance(sample.Sample.Pose.position, spot));
            return new GazeFixation(Start, End, new AnchoredSpot(FixationTarget.World, default, spot, normal), spot,
                eye, distance, _world.Dispersion, Samples.Count);
        }

        // Where a sample's gaze is from the spot of an entry's anchor, posed as the sample has it.
        private static Vector2 GazeFrom(Entry entry, Landing landing)
        {
            var eye = landing.Sample.Pose;
            return Across(eye.forward, Towards(entry.Anchor, entry.Spot, eye, landing.PoseFor(entry.Anchor).Value));
        }

        private Vector3 TowardsWorld(Pose eye) => _worldSpot.From(eye.position);

        // How far the spot of one of its entries is from the earlier window's spot on the same anchor, across the
        // gaze, seen from its first sample posed on it: what a gaze is from its spot, plus that, is from the
        // earlier's. None when the earlier did not land on it.
        private Vector2 SpotShift(FixationWindow earlier, Entry entry)
        {
            if (earlier.EntryOf(entry.Anchor) is not { } theirs)
                return Vector2.zero;
            var anchor = entry.Anchor;
            var first = Samples.First(sample => sample.PoseFor(anchor) != null);
            var (eye, pose) = (first.Sample.Pose, first.PoseFor(anchor).Value);
            return Across(Towards(anchor, entry.Spot, eye, pose),
                Towards(anchor, theirs.Spot - Shift(earlier, anchor), eye, pose));
        }

        // As SpotShift, for the spots in the world.
        private Vector2 WorldShift(FixationWindow earlier)
        {
            var eye = Samples[0].Sample.Pose;
            return Across(TowardsWorld(eye), earlier.TowardsWorld(eye));
        }

        private Entry EntryOf(Anchor anchor)
        {
            foreach (var entry in _landings)
                if (entry.Anchor == anchor)
                    return entry;
            return null;
        }

        private (SurfacePoint Point, Vector3 Local)? ReferenceOf(Anchor anchor) => EntryOf(anchor)?.Reference;

        // Where the reference of an anchor was in its object; its origin without one.
        private Vector3 ReferenceLocal(Anchor anchor) => ReferenceOf(anchor)?.Local ?? Vector3.zero;

    // From an eye towards a point of an anchor's frame posed so; for the sky, the point is a direction.
    private static Vector3 Towards(Anchor anchor, Vector3 point, Pose eye, Pose pose) =>
        new AnchoredSpot(anchor.Target, anchor.Object, point).From(eye.position, pose);

    // The frame of a window's spot on an object posed so: at its surface point where it is located now, or where
    // the object places it when it is not, along the object's axes.
    private static Pose SurfacePose((SurfacePoint Point, Vector3 Local) reference, Pose objectPose,
        Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
        new(new AnchoredSpot(FixationTarget.Object, default, reference.Local, surface: reference.Point)
            .PlaceOn(objectPose, locate?.Invoke(reference.Point)).Position, objectPose.rotation);

        private sealed class Entry
        {
            public Anchor Anchor;
            public int Count;
            public Vector3 Sum;
            public Vector3 Normals;
            public (SurfacePoint Point, Vector3 Local)? Reference;
            // Where the first sample on it landed, in the window's frame of it.
            public Vector3 Spot;
            public readonly GazeSpread Spread = new();
        }
    }

    // Gazes, as angles from a spot across them (see Across): their mean, and the vertices of their convex hull, the
    // farthest of which from any point is as far as the farthest gaze. A gaze within the hull leaves it as is, so
    // the hull of the scatter around a fixation keeps a handful of vertices: a gaze is added and its dispersion
    // read in constant time, amortised.
    internal sealed class GazeSpread
    {
        private static readonly Comparison<Vector2> ByX = (a, b) =>
            a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y);

        private List<Vector2> _hull = new();
        private List<Vector2> _points = new();
        private Vector2 _sum;
        private int _count;

        // The largest angle between a gaze and their mean, in degrees.
        public float Dispersion => _count == 0 ? 0 : Mathf.Sqrt(Farthest(_sum / _count, Vector2.zero));

        // Its dispersion were a gaze added.
        public float With(Vector2 gaze)
        {
            var mean = (_sum + gaze) / (_count + 1);
            return Mathf.Sqrt(Mathf.Max(Farthest(mean, Vector2.zero), (gaze - mean).sqrMagnitude));
        }

        public void Add(Vector2 gaze)
        {
            _sum += gaze;
            _count++;
            if (Encloses(gaze))
                return;
            _points.Clear();
            _points.AddRange(_hull);
            _points.Add(gaze);
            Rebuild();
        }

        // The distance between its mean and a later one's, those of the later moved by a shift, and the
        // dispersion of both.
        public (float Distance, float Dispersion) Merged(GazeSpread later, Vector2 shift)
        {
            var mean = (_sum + later._sum + later._count * shift) / (_count + later._count);
            return ((_sum / _count - later._sum / later._count - shift).magnitude,
                Mathf.Sqrt(Mathf.Max(Farthest(mean, Vector2.zero), later.Farthest(mean, shift))));
        }

        public void Merge(GazeSpread later, Vector2 shift)
        {
            _sum += later._sum + later._count * shift;
            _count += later._count;
            _points.Clear();
            _points.AddRange(_hull);
            foreach (var vertex in later._hull)
                _points.Add(vertex + shift);
            Rebuild();
        }

        // The squared distance from a point to the farthest vertex, moved by a shift.
        private float Farthest(Vector2 point, Vector2 shift)
        {
            var farthest = 0f;
            foreach (var vertex in _hull)
                farthest = Mathf.Max(farthest, (vertex + shift - point).sqrMagnitude);
            return farthest;
        }

        // Whether a point is in the hull, its vertices counter-clockwise.
        private bool Encloses(Vector2 point)
        {
            if (_hull.Count < 3)
                return false;
            for (var i = 0; i < _hull.Count; i++)
                if (Turn(_hull[i], _hull[(i + 1) % _hull.Count], point) < 0)
                    return false;
            return true;
        }

        // The hull of the points, counter-clockwise (Andrew's monotone chain).
        private void Rebuild()
        {
            _points.Sort(ByX);
            _hull.Clear();
            if (_points.Count == 1)
            {
                _hull.Add(_points[0]);
                return;
            }

            for (var pass = 0; pass < 2; pass++)
            {
                var start = _hull.Count;
                for (var i = 0; i < _points.Count; i++)
                {
                    var point = _points[pass == 0 ? i : _points.Count - 1 - i];
                    while (_hull.Count >= start + 2 && Turn(_hull[^2], _hull[^1], point) <= 0)
                        _hull.RemoveAt(_hull.Count - 1);
                    _hull.Add(point);
                }

                // Its last point starts the other chain.
                _hull.RemoveAt(_hull.Count - 1);
            }
        }

        private static float Turn(Vector2 a, Vector2 b, Vector2 c) =>
            (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
    }

    // Angles between gazes and poses, in degrees and metres.
    internal static class GazeGeometry
    {
        // In degrees, exact for small angles, which Vector3.Angle's arc cosine rounds to hundredths of a degree.
        public static float Angle(Vector3 from, Vector3 to) =>
            Mathf.Atan2(Vector3.Cross(from, to).magnitude, Vector3.Dot(from, to)) * Mathf.Rad2Deg;

        // The direction of a gaze from a direction towards a spot, as angles across the latter, in degrees, along the
        // world's horizontal and up there: their length is the angle between them, exactly (an azimuthal equidistant
        // projection), and near the spot the distance between two is the angle between their gazes.
        public static Vector2 Across(Vector3 gaze, Vector3 toSpot)
        {
            var right = Vector3.Cross(Vector3.up, toSpot);
            // shortcut: a spot straight up or down has no horizontal, and within a degree or so of it the axes turn
            // with the spot; take the head's horizontal if gaze straight up or down matters.
            right = right.sqrMagnitude > 1e-8f ? right.normalized : Vector3.right;
            var up = Vector3.Cross(toSpot, right);
            var across = new Vector2(Vector3.Dot(gaze, right), Vector3.Dot(gaze, up));
            var sine = across.magnitude;
            return sine > 0 ? across * (Mathf.Atan2(sine, Vector3.Dot(gaze, toSpot)) * Mathf.Rad2Deg / sine) : default;
        }

        public static Vector3 Place(Pose pose, Vector3 local) => pose.position + pose.rotation * local;
    }
}
