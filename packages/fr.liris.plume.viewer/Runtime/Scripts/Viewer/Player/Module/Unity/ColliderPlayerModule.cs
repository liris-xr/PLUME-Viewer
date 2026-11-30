#if PHYSICS_ENABLED
using PLUME.Sample.Unity;
using UnityEngine;
#if UNITY_6000_0_OR_NEWER
using PhysicsMaterial = UnityEngine.PhysicsMaterial;
#else
using PhysicsMaterial = UnityEngine.PhysicMaterial;
#endif

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays box, sphere, capsule and mesh colliders and character controllers, for analyses hitting the replayed
    /// geometry. Mesh colliders use their mesh asset.
    /// </summary>
    public class ColliderPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case BoxColliderCreate create:
                    ctx.GetOrCreateComponentByIdentifier<BoxCollider>(create.Component);
                    break;
                case SphereColliderCreate create:
                    ctx.GetOrCreateComponentByIdentifier<SphereCollider>(create.Component);
                    break;
                case CapsuleColliderCreate create:
                    ctx.GetOrCreateComponentByIdentifier<CapsuleCollider>(create.Component);
                    break;
                case MeshColliderCreate create:
                    ctx.GetOrCreateComponentByIdentifier<MeshCollider>(create.Component);
                    break;
                case CharacterControllerCreate create:
                    ctx.GetOrCreateComponentByIdentifier<CharacterController>(create.Component);
                    break;
                case ColliderDestroy destroy:
                    ctx.TryDestroyComponentByIdentifier(destroy.Component);
                    break;
                case BoxColliderUpdate update:
                {
                    var collider = ctx.GetOrCreateComponentByIdentifier<BoxCollider>(update.Component);
                    if (collider == null)
                        break;

                    ApplyProperties(ctx, collider, update.Collider);
                    if (update.Center != null)
                        collider.center = update.Center.ToEngineType();
                    if (update.Size != null)
                        collider.size = update.Size.ToEngineType();
                    break;
                }
                case SphereColliderUpdate update:
                {
                    var collider = ctx.GetOrCreateComponentByIdentifier<SphereCollider>(update.Component);
                    if (collider == null)
                        break;

                    ApplyProperties(ctx, collider, update.Collider);
                    if (update.Center != null)
                        collider.center = update.Center.ToEngineType();
                    if (update.HasRadius)
                        collider.radius = update.Radius;
                    break;
                }
                case CapsuleColliderUpdate update:
                {
                    var collider = ctx.GetOrCreateComponentByIdentifier<CapsuleCollider>(update.Component);
                    if (collider == null)
                        break;

                    ApplyProperties(ctx, collider, update.Collider);
                    if (update.Center != null)
                        collider.center = update.Center.ToEngineType();
                    if (update.HasRadius)
                        collider.radius = update.Radius;
                    if (update.HasHeight)
                        collider.height = update.Height;
                    if (update.HasDirection)
                        collider.direction = update.Direction;
                    break;
                }
                case MeshColliderUpdate update:
                {
                    var collider = ctx.GetOrCreateComponentByIdentifier<MeshCollider>(update.Component);
                    if (collider == null)
                        break;

                    ApplyProperties(ctx, collider, update.Collider);
                    if (update.HasConvex)
                        collider.convex = update.Convex;
                    if (update.SharedMesh != null)
                        collider.sharedMesh = ctx.GetOrDefaultAssetByIdentifier<Mesh>(update.SharedMesh);
                    break;
                }
                case CharacterControllerUpdate update:
                {
                    var controller = ctx.GetOrCreateComponentByIdentifier<CharacterController>(update.Component);
                    if (controller == null)
                        break;

                    ApplyProperties(ctx, controller, update.Collider);
                    if (update.Center != null)
                        controller.center = update.Center.ToEngineType();
                    if (update.HasRadius)
                        controller.radius = update.Radius;
                    if (update.HasHeight)
                        controller.height = update.Height;
                    if (update.HasSlopeLimit)
                        controller.slopeLimit = update.SlopeLimit;
                    if (update.HasStepOffset)
                        controller.stepOffset = update.StepOffset;
                    if (update.HasSkinWidth)
                        controller.skinWidth = update.SkinWidth;
                    if (update.HasMinMoveDistance)
                        controller.minMoveDistance = update.MinMoveDistance;
                    break;
                }
            }
        }

        private static void ApplyProperties(PlayerContext ctx, Collider collider, ColliderProperties properties)
        {
            if (properties == null)
                return;

            if (properties.HasEnabled)
                collider.enabled = properties.Enabled;
            if (properties.HasIsTrigger)
                collider.isTrigger = properties.IsTrigger;
            if (properties.Material != null)
                collider.sharedMaterial = ctx.GetOrDefaultAssetByIdentifier<PhysicsMaterial>(properties.Material);
            if (properties.HasContactOffset)
                collider.contactOffset = properties.ContactOffset;
        }
    }
}
#endif
