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

        public virtual void Reset()
        {
        }
    }
}