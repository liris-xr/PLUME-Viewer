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
            private readonly (int, int, int, Matrix4x4, Matrix4x4, int, int, int) _value;

            public Key(int target, int width, int height, Matrix4x4 view, Matrix4x4 projection, int cullingMask,
                int replayVersion, int viewVersion) =>
                _value = (target, width, height, view, projection, cullingMask, replayVersion, viewVersion);

            public bool Equals(Key other) => _value.Equals(other._value);
            public override bool Equals(object obj) => obj is Key other && Equals(other);
            public override int GetHashCode() => _value.GetHashCode();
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
