using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays the animators' lifecycle only: what they animate is recorded by the animated components.
    /// </summary>
    public class AnimatorPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case AnimatorCreate animatorCreate:
                    ctx.GetOrCreateComponentByIdentifier<Animator>(animatorCreate.Component);
                    break;
                case AnimatorDestroy animatorDestroy:
                    ctx.TryDestroyComponentByIdentifier(animatorDestroy.Component);
                    break;
            }
        }
    }
}
