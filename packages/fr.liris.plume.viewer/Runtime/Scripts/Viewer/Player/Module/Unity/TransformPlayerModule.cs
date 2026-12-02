using PLUME.Sample;
using PLUME.Sample.Unity;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class TransformPlayerModule : PlayerModule
    {
        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case TransformCreate transformCreate:
                {
                    ctx.GetOrCreateTransformByIdentifier(transformCreate.Component);
                    break;
                }
                case TransformDestroy transformDestroy:
                {
                    ctx.TryDestroyGameObjectByIdentifier(ctx.Ids.GetGameObject(transformDestroy.Component));
                    break;
                }
                case TransformUpdate transformUpdate:
                {
                    if (transformUpdate.ParentTransform != null)
                    {
                        ctx.SetParent(transformUpdate.Component, transformUpdate.ParentTransform);
                    }

                    if (transformUpdate.HasSiblingIdx)
                    {
                        ctx.SetSiblingIndex(transformUpdate.Component, transformUpdate.SiblingIdx);
                    }

                    var t = ctx.GetOrCreateTransformByIdentifier(transformUpdate.Component);

                    if (transformUpdate.LocalPosition != null)
                    {
                        var localPosition = transformUpdate.LocalPosition.ToEngineType();

                        // In a layout, the anchored position (RectTransform module) places the element: the local
                        // position depends on the parent's size, which differs in the preview. Only its depth is used.
                        if (t is UnityEngine.RectTransform rectTransform && t.parent is UnityEngine.RectTransform)
                        {
                            var anchoredPosition = rectTransform.anchoredPosition3D;
                            anchoredPosition.z = localPosition.z;
                            rectTransform.anchoredPosition3D = anchoredPosition;
                        }
                        else
                        {
                            t.localPosition = localPosition;
                        }
                    }

                    if (transformUpdate.LocalRotation != null)
                    {
                        t.localRotation = transformUpdate.LocalRotation.ToEngineType();
                    }

                    if (transformUpdate.LocalScale != null)
                    {
                        t.localScale = transformUpdate.LocalScale.ToEngineType();
                    }

                    break;
                }
            }
        }
    }
}