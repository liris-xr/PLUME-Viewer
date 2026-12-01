#if PHYSICS_ENABLED
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays rigidbody settings. The bodies stay kinematic and uninterpolated: their recorded transforms move them,
    /// which the physics simulation and interpolation would otherwise override.
    /// </summary>
    public class RigidbodyPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case RigidbodyCreate rigidbodyCreate:
                {
                    var rigidbody = ctx.GetOrCreateComponentByIdentifier<Rigidbody>(rigidbodyCreate.Component);
                    if (rigidbody == null)
                        break;

                    rigidbody.isKinematic = true;
                    rigidbody.interpolation = RigidbodyInterpolation.None;
                    break;
                }
                case RigidbodyDestroy rigidbodyDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(rigidbodyDestroy.Component);
                    break;
                }
                case RigidbodyUpdate update:
                {
                    var rigidbody = ctx.GetOrCreateComponentByIdentifier<Rigidbody>(update.Component);
                    if (rigidbody == null)
                        break;

                    if (update.HasMass)
                        rigidbody.mass = update.Mass;
#if UNITY_6000_0_OR_NEWER
                    if (update.HasDrag)
                        rigidbody.linearDamping = update.Drag;
                    if (update.HasAngularDrag)
                        rigidbody.angularDamping = update.AngularDrag;
#else
                    if (update.HasDrag)
                        rigidbody.drag = update.Drag;
                    if (update.HasAngularDrag)
                        rigidbody.angularDrag = update.AngularDrag;
#endif
                    if (update.HasUseGravity)
                        rigidbody.useGravity = update.UseGravity;
                    if (update.HasDetectCollisions)
                        rigidbody.detectCollisions = update.DetectCollisions;
                    if (update.HasConstraints)
                        rigidbody.constraints = (RigidbodyConstraints)update.Constraints;
                    if (update.HasCollisionDetectionMode)
                        rigidbody.collisionDetectionMode = (CollisionDetectionMode)update.CollisionDetectionMode;
                    break;
                }
            }
        }
    }
}
#endif
