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
    /// <summary>A buffer of the camera <see cref="PreviewBuffer"/> copies.</summary>
    public enum PreviewBufferKind
    {
        /// <summary>Linear eye depth, in world units, in R.</summary>
        Depth,

        /// <summary>The world space shading normal in RGB, normal maps included, and 1 in A where there is a surface,
        /// 0 elsewhere.</summary>
        Normals
    }

    /// <summary>
    /// A buffer a preview camera renders, in <see cref="Texture"/>: read from the textures its render pipeline makes,
    /// with no redraw, through the hook each pipeline documents (a camera command buffer for the built-in one, a render
    /// pass for URP, a custom pass for HDRP). The pipeline makes the normals only while they are copied. Written while
    /// the camera renders, so read once it rendered.
    /// </summary>
    public sealed class PreviewBuffer : IDisposable
    {
        private static readonly int DepthParams = Shader.PropertyToID("_PlumeDepthParams");
        private static readonly int CameraToWorld = Shader.PropertyToID("_PlumeCameraToWorld");
        private static readonly int NormalBuffer = Shader.PropertyToID("_PlumeNormalBuffer");

        // Passes of PreviewNormals reading each pipeline's normals.
        private const int BuiltInNormalsPass = 0;
        private const int UniversalNormalsPass = 1;
        private const int HighDefinitionNormalsPass = 2;

        /// <summary>The buffer, the size of the camera's target; null while none is tracked.</summary>
        public RenderTexture Texture { get; private set; }

        /// <summary>Why the active render pipeline lets no buffer be read, null when it does.</summary>
        public static string Unavailability
        {
            get
            {
#if HDRP_ENABLED
                // A pipeline setting, not overridable per camera as the frame settings are.
                if (GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset hdrp &&
                    !hdrp.currentPlatformRenderPipelineSettings.supportCustomPass)
                    return "Custom passes are disabled in this record's HDRP asset; the camera's buffers can't be " +
                           "shown.";
#endif
                return null;
            }
        }

        private readonly Material _depthMaterial = new(Resources.Load<Shader>("Shaders/PreviewDepth"));
        private readonly Material _normalsMaterial = new(Resources.Load<Shader>("Shaders/PreviewNormals"));

        private Camera _camera;
        private PreviewBufferKind _kind;
        private RenderPipelineAsset _pipeline;
        private Action _detach;

        /// <summary>
        /// Copies the <paramref name="kind"/> buffer of <paramref name="camera"/> from now on, before it renders; null
        /// to stop copying. Called every frame: follows the camera's size, clip planes and the active render pipeline.
        /// </summary>
        public void Track(Camera camera, PreviewBufferKind kind = PreviewBufferKind.Depth)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;

            if (camera != _camera || kind != _kind || pipeline != _pipeline || camera != null &&
                (Texture.width != camera.pixelWidth || Texture.height != camera.pixelHeight))
            {
                Detach();
                if (camera != null)
                    Attach(camera, kind, pipeline);
            }

            if (camera == null)
                return;

            var depthParams = new Vector4(camera.nearClipPlane, camera.farClipPlane, camera.orthographic ? 1 : 0,
                SystemInfo.usesReversedZBuffer ? 1 : 0);
            _depthMaterial.SetVector(DepthParams, depthParams);
            _normalsMaterial.SetVector(DepthParams, depthParams);
            _normalsMaterial.SetMatrix(CameraToWorld, camera.cameraToWorldMatrix);
#if HDRP_ENABLED
            if (pipeline is HDRenderPipelineAsset)
                EnableCustomPasses(camera);
#endif
        }

        public void Dispose()
        {
            Detach();
            CoreUtils.Destroy(_depthMaterial);
            CoreUtils.Destroy(_normalsMaterial);
        }

        private void Attach(Camera camera, PreviewBufferKind kind, RenderPipelineAsset pipeline)
        {
            _camera = camera;
            _kind = kind;
            _pipeline = pipeline;
            Texture = new RenderTexture(camera.pixelWidth, camera.pixelHeight, 0,
                    kind == PreviewBufferKind.Depth ? RenderTextureFormat.RFloat : RenderTextureFormat.ARGBHalf)
                { name = $"PLUME preview {kind.ToString().ToLowerInvariant()}", filterMode = FilterMode.Point };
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

        // Draws the buffer from the pipeline's textures, bound as the pass reads them: the depth pass, or the normals'
        // pass after the depth's, offset by one when HDRP binds its buffers as texture arrays.
        private void Draw(CommandBuffer cmd, int depthPass = 0, int normalsPass = BuiltInNormalsPass,
            MaterialPropertyBlock properties = null)
        {
            var normals = _kind == PreviewBufferKind.Normals;
            cmd.SetRenderTarget(Texture);
            cmd.DrawProcedural(Matrix4x4.identity, normals ? _normalsMaterial : _depthMaterial,
                normals ? normalsPass : depthPass, MeshTopology.Triangles, 3, 1, properties);
        }

        private Action AttachBuiltIn(Camera camera)
        {
            var depthTextureMode = camera.depthTextureMode;
            camera.depthTextureMode |= _kind == PreviewBufferKind.Normals
                ? DepthTextureMode.DepthNormals
                : DepthTextureMode.Depth;

            var cmd = new CommandBuffer { name = "PLUME preview buffer" };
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
            private readonly PreviewBuffer _owner;

            public UniversalPass(PreviewBuffer owner)
            {
                _owner = owner;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                // Has URP make _CameraDepthTexture, and _CameraNormalsTexture for the normals, by a copy or a prepass,
                // as for any pass reading them.
                ConfigureInput(owner._kind == PreviewBufferKind.Normals
                    ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal
                    : ScriptableRenderPassInput.Depth);
            }

#if UNITY_6000_0_OR_NEWER
            private static readonly int CameraDepthTexture = Shader.PropertyToID("_CameraDepthTexture");
            private static readonly int CameraNormalsTexture = Shader.PropertyToID("_CameraNormalsTexture");
            private readonly MaterialPropertyBlock _properties = new();
            private RTHandle _target;

            private sealed class PassData
            {
                public TextureHandle Depth;
                public TextureHandle Normals;
                public PreviewBuffer Owner;
                public MaterialPropertyBlock Properties;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var depth = resources.cameraDepthTexture;
                var normals = resources.cameraNormalsTexture;
                var readsNormals = _owner._kind == PreviewBufferKind.Normals;
                if (!depth.IsValid() || readsNormals && !normals.IsValid())
                    return;

                if (_target == null || _target.rt != _owner.Texture)
                {
                    _target?.Release();
                    _target = RTHandles.Alloc(_owner.Texture);
                }

                using var builder = renderGraph.AddRasterRenderPass<PassData>("PLUME preview buffer", out var data);
                data.Depth = depth;
                data.Normals = readsNormals ? normals : TextureHandle.nullHandle;
                data.Owner = _owner;
                data.Properties = _properties;
                builder.UseTexture(depth);
                if (readsNormals)
                    builder.UseTexture(normals);
                builder.SetRenderAttachment(renderGraph.ImportTexture(_target), 0);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    d.Properties.SetTexture(CameraDepthTexture, d.Depth);
                    if (d.Normals.IsValid())
                        d.Properties.SetTexture(CameraNormalsTexture, d.Normals);
                    var normals = d.Owner._kind == PreviewBufferKind.Normals;
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, normals ? d.Owner._normalsMaterial
                        : d.Owner._depthMaterial, normals ? UniversalNormalsPass : 0, MeshTopology.Triangles, 3, 1,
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
                var cmd = CommandBufferPool.Get("PLUME preview buffer");
                _owner.Draw(cmd, normalsPass: UniversalNormalsPass);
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
            var go = new GameObject("Preview Buffer Pass");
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
            [NonSerialized] public PreviewBuffer Owner;

            protected override void Execute(CustomPassContext ctx)
            {
                if (Owner?.Texture == null)
                    return;

                // HDRP binds its depth pyramid as _CameraDepthTexture, a texture array when XR is supported, as its
                // normal buffer then is.
                var array = TextureXR.useTexArray ? 1 : 0;
                ctx.cmd.SetGlobalTexture(NormalBuffer, ctx.cameraNormalBuffer);
                Owner.Draw(ctx.cmd, array, HighDefinitionNormalsPass + array);
            }
        }
#endif
    }
}
