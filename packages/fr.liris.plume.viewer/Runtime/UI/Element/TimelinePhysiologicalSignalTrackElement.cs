using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// Track of the timeline showing a channel of a physiological signal: a header naming it, and its curve over the
    /// time range the timeline shows. The curve is drawn from at most a few points per pixel (see
    /// <see cref="SignalSeries.Decimate"/>), and only again when the range or the size changes.
    /// </summary>
    public class TimelinePhysiologicalSignalTrackElement : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<TimelinePhysiologicalSignalTrackElement, UxmlTraits>
        {
        }

        private static readonly ProfilerMarker DrawMarker = new("PLUME.Timeline.DrawSignal");

        private const float LineWidth = 1.5f;
        private const int PointsPerStroke = 500;

        // More samples per pixel column than this draw the curve as a band, cheaper than a line through them all.
        private const int DenseSamplesPerColumn = 2;

        // Width of the columns of the band: wider is cheaper, the band joining them smoothly.
        private const int EnvelopePixelsPerColumn = 2;

        // The band's vertices per column: its fading top edge, top, bottom and fading bottom edge.
        private const int VerticesPerColumn = 4;

        // Width over which the band's edges fade, in pixels.
        private const float Feather = 1f;

        // Buffers to draw without allocating, shared by the tracks, drawn one at a time.
        private static float[] Mins = new float[0];
        private static Vertex[] BandVertices = new Vertex[0];
        private static ushort[] BandIndices = new ushort[0];
        private static float[] Maxs = new float[0];

        // Points of the curve last drawn, kept to draw without allocating.
        private static readonly List<Vector2> Points = new();

        private readonly VisualElement _curve;
        private readonly VisualElement _colorPane;

        private readonly Label _nameLabel;
        private readonly Label _frequencyLabel;
        private readonly Label _channelLabel;

        private readonly Label _minValueLabel;
        private readonly Label _maxValueLabel;
        private readonly Label _currentValueLabel;

        private Color _channelColor = Color.red;
        private SignalSeries _series;
        private int _currentIndex = int.MinValue;

        // Time range shown, in nanoseconds.
        private double _start;
        private double _end;

        public TimelinePhysiologicalSignalTrackElement()
        {
            var uxml = Resources.Load<VisualTreeAsset>("UI/Uxml/timeline_physio_track");
            var track = uxml.Instantiate().Q("track");
            hierarchy.Add(track);

            _colorPane = track.Q("color");
            _curve = track.Q("track-content");
            _curve.generateVisualContent += DrawCurve;

            _nameLabel = track.Q("track-header").Q<Label>("name");
            _frequencyLabel = track.Q("track-header").Q<Label>("frequency");
            _channelLabel = track.Q("track-header").Q<Label>("channel");

            _minValueLabel = track.Q("track-header").Q<Label>("min-value");
            _maxValueLabel = track.Q("track-header").Q<Label>("max-value");
            _currentValueLabel = track.Q("track-header").Q<Label>("current-value");
        }

        /// <param name="times">Times of the samples, sorted, in nanoseconds.</param>
        public void SetSamples(double[] times, float[] values)
        {
            _series = new SignalSeries(times, values);
            _currentIndex = int.MinValue;
            _minValueLabel.text = $"Min: {_series.Min:0.000}";
            _maxValueLabel.text = $"Max: {_series.Max:0.000}";
            _curve.MarkDirtyRepaint();
        }

        /// <summary>Shows the curve between <paramref name="start"/> and <paramref name="end"/>, in nanoseconds.
        /// </summary>
        public void SetVisibleRange(double start, double end)
        {
            if (start == _start && end == _end)
                return;

            _start = start;
            _end = end;
            _curve.MarkDirtyRepaint();
        }

        public void SetCurrentTime(ulong time)
        {
            var index = _series?.IndexAtOrBefore(time) ?? -1;

            // Labels are only rebuilt when their text changes.
            if (index == _currentIndex)
                return;

            _currentIndex = index;
            _currentValueLabel.text = index < 0 ? "Nearest: N/A" : $"Nearest: {_series.ValueAt(index):0.000}";
        }

        public void SetStreamColor(Color color)
        {
            _colorPane.style.backgroundColor = color;
        }

        public void SetChannelColor(Color color)
        {
            _channelColor = color;
            _curve.MarkDirtyRepaint();
        }

        public void SetName(string name)
        {
            _nameLabel.text = name;
        }

        public void SetFrequency(float frequency)
        {
            _frequencyLabel.text = $"Frequency: {frequency:0.00}Hz";
        }

        public void SetChannel(int channel)
        {
            _channelLabel.text = $"(Channel {channel})";
        }

        // A band through the lowest and highest values of the columns, joined from column to column, with edges fading
        // out over a pixel for them to look smooth (antialiased) like the line of a sparse curve.
        private void DrawEnvelope(MeshGenerationContext mgc, int columns, float offset, float scale)
        {
            // Vertex indices are 16 bits.
            columns = Mathf.Min(columns, ushort.MaxValue / VerticesPerColumn);

            if (Mins.Length < columns)
            {
                Mins = new float[columns];
                Maxs = new float[columns];
            }

            _series.Envelope(_start, _end, columns, Mins, Maxs);

            if (BandVertices.Length != columns * VerticesPerColumn)
            {
                BandVertices = new Vertex[columns * VerticesPerColumn];
                BandIndices = new ushort[(columns - 1) * 18];
            }

            var opaque = (Color32)_channelColor;
            var transparent = opaque;
            transparent.a = 0;
            var indexCount = 0;

            for (var column = 0; column < columns; column++)
            {
                var drawn = !float.IsNaN(Mins[column]);
                var top = drawn ? offset - (Maxs[column] - _series.Min) * scale : 0;
                var bottom = drawn ? offset - (Mins[column] - _series.Min) * scale : 0;

                // At least as thick as the line, for flat parts to show.
                var center = (top + bottom) / 2;
                top = Mathf.Min(top, center - LineWidth / 2);
                bottom = Mathf.Max(bottom, center + LineWidth / 2);

                var x = (column + 0.5f) * EnvelopePixelsPerColumn;
                var first = column * VerticesPerColumn;
                BandVertices[first] = new Vertex { position = new Vector3(x, top - Feather, Vertex.nearZ), tint = transparent };
                BandVertices[first + 1] = new Vertex { position = new Vector3(x, top, Vertex.nearZ), tint = opaque };
                BandVertices[first + 2] = new Vertex { position = new Vector3(x, bottom, Vertex.nearZ), tint = opaque };
                BandVertices[first + 3] = new Vertex { position = new Vector3(x, bottom + Feather, Vertex.nearZ), tint = transparent };

                if (column == 0 || !drawn || float.IsNaN(Mins[column - 1]))
                    continue;

                // The fading top edge, the band, the fading bottom edge.
                var previous = first - VerticesPerColumn;

                for (var row = 0; row < VerticesPerColumn - 1; row++)
                {
                    BandIndices[indexCount++] = (ushort)(previous + row);
                    BandIndices[indexCount++] = (ushort)(first + row);
                    BandIndices[indexCount++] = (ushort)(first + row + 1);
                    BandIndices[indexCount++] = (ushort)(previous + row);
                    BandIndices[indexCount++] = (ushort)(first + row + 1);
                    BandIndices[indexCount++] = (ushort)(previous + row + 1);
                }
            }

            if (indexCount == 0)
                return;

            var mesh = mgc.Allocate(BandVertices.Length, indexCount);
            mesh.SetAllVertices(BandVertices);

            for (var i = 0; i < indexCount; i++)
                mesh.SetNextIndex(BandIndices[i]);
        }

        private Vector2 ToCanvas(Vector2 point, float offset, float scale)
        {
            return new Vector2(point.x, offset - (point.y - _series.Min) * scale);
        }

        private void DrawCurve(MeshGenerationContext mgc)
        {
            var rect = _curve.contentRect;

            if (_series == null || _series.Count < 2 || rect.width <= 0 || rect.height <= 0)
                return;

            using (DrawMarker.Auto())
            {
                // A constant signal is drawn in the middle.
                var range = _series.Max - _series.Min;
                var scale = range > 0 ? (rect.height - LineWidth) / range : 0;
                var offset = range > 0 ? rect.height - LineWidth / 2 : rect.height / 2;

                var columns = Mathf.CeilToInt(rect.width);

                // Dense: a bar per pixel column from its lowest to its highest value, as a plain mesh; otherwise an
                // anti-aliased line through the samples.
                if (_series.LowerBound(_end) - _series.LowerBound(_start) > DenseSamplesPerColumn * columns)
                {
                    DrawEnvelope(mgc, Mathf.CeilToInt(rect.width / EnvelopePixelsPerColumn), offset, scale);
                    return;
                }

                _series.Decimate(_start, _end, columns, Points);

                if (Points.Count < 2)
                    return;

                var painter = mgc.painter2D;
                painter.lineWidth = LineWidth;
                painter.strokeColor = _channelColor;
                // Few points in this mode, so round joins (smoother) are affordable.
                painter.lineJoin = LineJoin.Round;
                painter.lineCap = LineCap.Round;

                // In paths of a limited length: a stroke is one mesh, whose 16-bit indices a long path overflows.
                for (var start = 0; start < Points.Count - 1; start += PointsPerStroke)
                {
                    var end = Mathf.Min(Points.Count - 1, start + PointsPerStroke);
                    painter.BeginPath();
                    painter.MoveTo(ToCanvas(Points[start], offset, scale));

                    for (var i = start + 1; i <= end; i++)
                        painter.LineTo(ToCanvas(Points[i], offset, scale));

                    painter.Stroke();
                }
            }
        }
    }
}
#pragma warning restore CS0618
