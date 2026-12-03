using PLUME.Sample;
using UnityEngine;

namespace PLUME.Viewer.Player
{
    public abstract class PlayerModule : MonoBehaviour
    {
        public abstract void PlaySample(PlayerContext ctx, RawSample rawSample);

        /// <summary>Called once every sample of a frame is played, e.g. to step simulations.</summary>
        public virtual void OnFramePlayed(PlayerContext ctx)
        {
        }

        /// <summary>Forgets what the module replayed, e.g. before replaying from a keyframe. Not named Reset: Unity
        /// calls a Reset method of a component when it is added in the editor.</summary>
        public virtual void ResetReplay()
        {
        }
    }
}