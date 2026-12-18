using System;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    // Steady motion fitted to a path over time, span by span: the mean speed of their least-squares lines, and its
    // standard error from the scatter around them or the noise of the gaze, whichever is larger.
    internal struct MotionFit
    {
        private readonly double _span;
        private readonly GazeNoise _noise;
        private double _originTime;
        private Vector2 _originPath;
        private Line _previous;
        private Line _current;
        private double _speeds;
        private double _errors;
        private int _samples;

        public MotionFit(double span, GazeNoise noise)
        {
            this = default;
            _span = span;
            _noise = noise;
        }

        public double Duration { get; private set; }

        public void Add(double time, Vector2 path)
        {
            if (_previous.Count + _current.Count == 0)
                (_originTime, _originPath) = (time, path);
            var t = time - _originTime;
            Duration = t;
            // The one before is kept open, for a short last one to join it.
            if (_current.Count > 0 && t - _current.First >= _span)
            {
                Commit(_previous);
                (_previous, _current) = (_current, default);
            }

            _current.Add(t, path - _originPath);
        }

        // In the path's units per second, weighed by their samples.
        public (double Speed, double Error) Result()
        {
            var fit = this;
            var current = _current;
            if (current.Count < 3 || current.Last - current.First < _span / 2)
            {
                fit._previous.Add(current);
                current = default;
            }

            fit.Commit(fit._previous);
            fit.Commit(current);
            return fit._samples == 0
                ? (0, double.PositiveInfinity)
                : (fit._speeds / fit._samples, Math.Sqrt(fit._errors / fit._samples));
        }

        private void Commit(Line line)
        {
            if (line.Fit(_noise) is not { } fitted)
                return;
            _speeds += fitted.Speed * line.Count;
            _errors += fitted.Error * fitted.Error * line.Count;
            _samples += line.Count;
        }
    }

    // Sums for the least-squares line through points over time.
    internal struct Line
    {
        public int Count;
        public double First;
        public double Last;
        private double _t, _tt, _x, _y, _tx, _ty, _xx, _yy;

        public void Add(double t, Vector2 p)
        {
            if (Count == 0)
                First = t;
            Last = t;
            Count++;
            _t += t;
            _tt += t * t;
            _x += p.x;
            _y += p.y;
            _tx += t * p.x;
            _ty += t * p.y;
            _xx += p.x * p.x;
            _yy += p.y * p.y;
        }

        public void Add(Line other)
        {
            if (other.Count == 0)
                return;
            if (Count == 0)
            {
                this = other;
                return;
            }

            Last = other.Last;
            Count += other.Count;
            _t += other._t;
            _tt += other._tt;
            _x += other._x;
            _y += other._y;
            _tx += other._tx;
            _ty += other._ty;
            _xx += other._xx;
            _yy += other._yy;
        }

        // Its velocity, in the points' units per second; none under 2 points.
        public Vector2 Slope()
        {
            var spread = _tt - _t * _t / Count;
            return spread > 0
                ? new Vector2((float)((_tx - _t * _x / Count) / spread), (float)((_ty - _t * _y / Count) / spread))
                : Vector2.zero;
        }

        // Its speed, less what the noise adds to it on average, and the standard error of each of its velocity's
        // components, from the scatter around it, or that of the noise's own slope over as many points as long, if
        // measured and larger: coloured noise scatters little around a line it tilts; null under 3 points.
        public (double Speed, double Error)? Fit(GazeNoise noise)
        {
            if (Count < 3)
                return null;
            var spread = _tt - _t * _t / Count;
            if (spread <= 0)
                return null;
            var vx = (_tx - _t * _x / Count) / spread;
            var vy = (_ty - _t * _y / Count) / spread;
            var scatter = _xx - _x * _x / Count + _yy - _y * _y / Count - (vx * vx + vy * vy) * spread;
            var variance = Math.Max(Math.Max(scatter, 0) / (2 * (Count - 2)) / spread,
                noise?.SlopeVariance(Count, Last - First) ?? 0);
            // Each noisy component adds its variance to the squared speed's expectation.
            return (Math.Sqrt(Math.Max(vx * vx + vy * vy - 2 * variance, 0)), Math.Sqrt(variance));
        }
    }
}
