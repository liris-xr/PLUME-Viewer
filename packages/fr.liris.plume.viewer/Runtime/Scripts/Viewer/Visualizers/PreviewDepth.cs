using System;
using UnityEngine;
using UnityEngine.Rendering;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
#if URP_ENABLED
using UnityEngine.Rendering.Universal;
#if UNITY_6000_0_OR_NEWER
using UnityEngine.Rendering.RenderGraphModule;
#endif
#endif

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The linear eye depth a preview camera renders, in <see cref="Texture"/>: read from the depth texture its render
    /// pipeline makes, with no redraw, through the hook each pipeline documents (a camera command buffer for the
    /// built-in one, a render pass for URP, a custom pass for HDRP). Written while the camera renders, so read once it
    /// rendered.
    /// </summary>
    public sealed class PreviewDepth : IDisposable
    {
        private static readonly int DepthParams = Shader.PropertyToID("_PlumeDepthParams");

        /// <summary>Linear eye depth, in world units, the size of the camera's target; null while none is tracked.
        /// </summary>
        public RenderTexture Texture { get; private set; }

        /// <summary>Why the active render pipeline lets no depth be read, null when it does.</summary>
        public static string Unavailability
        {
            get
            {
#if HDRP_ENABLED
                // A pipeline setting, not overridable per camera as the frame settings are.
                if (GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset hdrp &&
                    !hdrp.currentPlatformRenderPipelineSettings.supportCustomPass)
                    return "Custom passes are disabled in this record's HDRP asset; depth can't be shown.";
#endif
                return null;
            }
        }

        private readonly Material _material = new(Resources.Load<Shader>("Shaders/PreviewDepth"));

        private Camera _camera;
        private RenderPipelineAsset _pipeline;
        private Action _detach;

        /// <summary>
        /// Copies the depth of <paramref name="camera"/> from now on, before it renders; null to stop copying it.
        /// Called every frame: follows the camera's size, clip planes and the active render pipeline.
        /// </summary>
        public void Track(Camera camera)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;

            if (camera != _camera || pipeline != _pipeline || camera != null &&
                (Texture.width != camera.pixelWidth || Texture.height != camera.pixelHeight))
            {
                Detach();
                if (camera != null)
                    Attach(camera, pipeline);
            }

            if (camera == null)
                return;

            _material.SetVector(DepthParams, new Vector4(camera.nearClipPlane, camera.farClipPlane,
                camera.orthographic ? 1 : 0, SystemInfo.usesReversedZBuffer ? 1 : 0));
#if HDRP_ENABLED
            if (pipeline is HDRenderPipelineAsset)
                EnableCustomPasses(camera);
#endif
        }

        public void Dispose()
        {
            Detach();
            CoreUtils.Destroy(_material);
        }

        private void Attach(Camera camera, RenderPipelineAsset pipeline)
        {
            _camera = camera;
            _pipeline = pipeline;
            Texture = new RenderTexture(camera.pixelWidth, camera.pixelHeight, 0, RenderTextureFormat.RFloat)
                { name = "PLUME preview depth", filterMode = FilterMode.Point };
            Texture.Create();

            _detach = pipeline switch
            {
                null => AttachBuiltIn(camera),
#if URP_ENABLED
                UniversalRenderPipelineAsset => AttachUniversal(camera),
#endif
#if HDRP_ENABLED
                HDRenderPipelineAsset => AttachHighDefinition(camera),
#endif
                _ => null
            };
        }

        private void Detach()
        {
            _detach?.Invoke();
            _detach = null;
            _camera = null;
            _pipeline = null;

            if (Texture == null)
                return;

            Texture.Release();
            CoreUtils.Destroy(Texture);
            Texture = null;
        }

        // Draws the linearized depth from the depth texture bound as _CameraDepthTexture.
        private void Draw(CommandBuffer cmd, int pass = 0)
        {
            cmd.SetRenderTarget(Texture);
            cmd.DrawProcedural(Matrix4x4.identity, _material, pass, MeshTopology.Triangles, 3);
        }

        private Action AttachBuiltIn(Camera camera)
        {
            var depthTextureMode = camera.depthTextureMode;
            camera.depthTextureMode |= DepthTextureMode.Depth;

            var cmd = new CommandBuffer { name = "PLUME preview depth" };
            Draw(cmd);
            cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, cmd);

            return () =>
            {
                if (camera != null)
                {
                    camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, cmd);
                    camera.depthTextureMode = depthTextureMode;
                }

                cmd.Release();
            };
        }

#if URP_ENABLED
        private Action AttachUniversal(Camera camera)
        {
            var pass = new UniversalPass(this);

            void Enqueue(ScriptableRenderContext _, Camera rendered)
            {
                if (rendered == camera)
                    camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(pass);
            }

            RenderPipelineManager.beginCameraRendering += Enqueue;
            return () =>
            {
                RenderPipelineManager.beginCameraRendering -= Enqueue;
                pass.Dispose();
            };
        }

        private sealed class UniversalPass : ScriptableRenderPass, IDisposable
        {
            private readonly PreviewDepth _owner;

            public UniversalPass(PreviewDepth owner)
            {
                _owner = owner;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                // Has URP make _CameraDepthTexture, by a copy or a prepass, as for any pass reading it.
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

#if UNITY_6000_0_OR_NEWER
            private static readonly int CameraDepthTexture = Shader.PropertyToID("_CameraDepthTexture");
            private readonly MaterialPropertyBlock _properties = new();
            private RTHandle _target;

            private sealed class PassData
            {
                public TextureHandle Depth;
                public Material Material;
                public MaterialPropertyBlock Properties;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var depth = frameData.Get<UniversalResourceData>().cameraDepthTexture;
                if (!depth.IsValid())
                    return;

                if (_target == null || _target.rt != _owner.Texture)
                {
                    _target?.Release();
                    _target = RTHandles.Alloc(_owner.Texture);
                }

                using var builder = renderGraph.AddRasterRenderPass<PassData>("PLUME preview depth", out var data);
                data.Depth = depth;
                data.Material = _owner._material;
                data.Properties = _properties;
                builder.UseTexture(depth);
                builder.SetRenderAttachment(renderGraph.ImportTexture(_target), 0);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    d.Properties.SetTexture(CameraDepthTexture, d.Depth);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 0, MeshTopology.Triangles, 3, 1,
                        d.Properties);
                });
            }

            public void Dispose()
            {
                _target?.Release();
            }
#else
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                var cmd = CommandBufferPool.Get("PLUME preview depth");
                _owner.Draw(cmd);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }

            public void Dispose()
            {
            }
#endif
        }
#endif

#if HDRP_ENABLED
        private Action AttachHighDefinition(Camera camera)
        {
            // Under the camera, to be destroyed with it, e.g. when play mode stops.
            var go = new GameObject("Preview Depth Pass");
            go.transform.SetParent(camera.transform, false);
            var volume = go.AddComponent<CustomPassVolume>();
            volume.isGlobal = true;
            volume.targetCamera = camera;
            // Once the depth pyramid is built.
            volume.injectionPoint = CustomPassInjectionPoint.BeforePostProcess;
            ((HighDefinitionPass)volume.AddPassOfType(typeof(HighDefinitionPass))).Owner = this;
            return () => CoreUtils.Destroy(go);
        }

        // A preview camera takes the recorded camera's frame settings, which may disable custom passes.
        private static void EnableCustomPasses(Camera camera)
        {
            if (!camera.TryGetComponent<HDAdditionalCameraData>(out var data) ||
                HDCamera.GetOrCreate(camera).frameSettings.IsEnabled(FrameSettingsField.CustomPass))
                return;

            data.customRenderingSettings = true;
            data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)FrameSettingsField.CustomPass] = true;
            data.renderingPathCustomFrameSettings.SetEnabled(FrameSettingsField.CustomPass, true);
        }

        [Serializable]
        private sealed class HighDefinitionPass : CustomPass
        {
            [NonSerialized] public PreviewDepth Owner;

            protected override void Execute(CustomPassContext ctx)
            {
                // HDRP binds its depth pyramid as _CameraDepthTexture, a texture array when XR is supported.
                if (Owner?.Texture != null)
                    Owner.Draw(ctx.cmd, TextureXR.useTexArray ? 1 : 0);
            }
        }
#endif
    }
}
