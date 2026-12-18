using System;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// What <see cref="ViewportRedraw"/> must do for a frame, from what it drew last: keep the image, execute the
    /// draws recorded again, or record them again.
    /// </summary>
    internal sealed class RedrawCache
    {
        internal enum Step
        {
            /// <summary>The target already shows the image.</summary>
            Keep,

            /// <summary>Only the image version changed: the draws recorded are executed again.</summary>
            Execute,

            /// <summary>The draws are recorded again, and executed.</summary>
            Record
        }

        /// <summary>What the recorded draws depend on: the target, by its instance and size, the camera, and the
        /// replay and view versions.</summary>
        internal readonly struct Key : IEquatable<Key>
        {
            // Fields rather than a tuple: one of more than 7 items nests the rest, which its equality boxes.
            private readonly int _target;
            private readonly int _width;
            private readonly int _height;
            private readonly Matrix4x4 _view;
            private readonly Matrix4x4 _projection;
            private readonly int _cullingMask;
            private readonly int _replayVersion;
            private readonly int _viewVersion;

            public Key(int target, int width, int height, Matrix4x4 view, Matrix4x4 projection, int cullingMask,
                int replayVersion, int viewVersion)
            {
                _target = target;
                _width = width;
                _height = height;
                _view = view;
                _projection = projection;
                _cullingMask = cullingMask;
                _replayVersion = replayVersion;
                _viewVersion = viewVersion;
            }

            public bool Equals(Key other) => _target == other._target && _width == other._width &&
                                             _height == other._height && _view.Equals(other._view) &&
                                             _projection.Equals(other._projection) &&
                                             _cullingMask == other._cullingMask &&
                                             _replayVersion == other._replayVersion &&
                                             _viewVersion == other._viewVersion;

            public override bool Equals(object obj) => obj is Key other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(_target, _width, _height, _view, _projection,
                _cullingMask, _replayVersion, _viewVersion);
        }

        private Key? _recordedFor;
        private int _imageVersion;

        /// <summary>The step for a frame, which is then taken as done.</summary>
        /// <param name="targetCreated">False once the target was lost, e.g. with the graphics device.</param>
        public Step Next(in Key key, int imageVersion, bool targetCreated)
        {
            var recorded = _recordedFor is { } last && last.Equals(key) && targetCreated;
            var step = !recorded ? Step.Record : imageVersion != _imageVersion ? Step.Execute : Step.Keep;
            _recordedFor = key;
            _imageVersion = imageVersion;
            return step;
        }

        /// <summary>Forgets the draws recorded, e.g. replaced by those of another target.</summary>
        public void Invalidate() => _recordedFor = null;
    }
}
