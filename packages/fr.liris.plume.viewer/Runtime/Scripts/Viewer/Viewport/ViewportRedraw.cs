using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// Draws the replay a viewport's camera sees again, into a render texture of the viewport's own, with materials
    /// of the viewer: for views whose colors are data, never shading. Works with any render pipeline and changes
    /// nothing of the scene: the renderers are drawn by explicit matrices (see <see cref="ObjectIdRenderer.Record"/>)
    /// after culling them to the camera's frustum and the levels of detail it shows; terrains and world space UI
    /// graphics are drawn too. Drawn again only when what it shows may have changed: the target kept the last image.
    /// </summary>
    public sealed class ViewportRedraw : IDisposable
    {
        // Every draw asked, and those drawn: their counts give how often the last image was kept.
        private static readonly ProfilerMarker DrawMarker = new("PLUME.ViewportRedraw");
        private static readonly ProfilerMarker RecordMarker = new("PLUME.ViewportRedraw.Record");

        private readonly CommandBuffer _cmd = new() { name = "PLUME viewport redraw" };
        private readonly List<Renderer> _seen = new();
        private readonly List<Component> _drawn = new();

        private (RenderTexture Target, int Width, int Height, Matrix4x4 View, Matrix4x4 Projection, int CullingMask,
            int ReplayVersion, int ViewVersion)? _drawnFor;

        /// <summary>The renderers, terrains and graphics drawn last, in the order drawn.</summary>
        public IReadOnlyList<Component> Drawn => _drawn;

        /// <summary>
        /// Draws what <paramref name="camera"/> sees onto <paramref name="target"/>, unless the target already shows
        /// it: drawn for the same camera, replay and view version.
        /// </summary>
        /// <param name="replayVersion">Changes whenever the replay may have changed, see
        /// <see cref="ViewportFrame.ReplayVersion"/>.</param>
        /// <param name="viewVersion">Changes whenever what the view draws changed: its settings, or its data, e.g. a
        /// result filling as it is generated.</param>
        /// <param name="record">Records the draw of the components seen, see <see cref="ObjectIdRenderer.Record"/>.
        /// </param>
        public void Draw(RenderTexture target, Camera camera, int replayVersion, int viewVersion,
            Action<CommandBuffer, IReadOnlyList<Component>> record)
        {
            using var _ = DrawMarker.Auto();
            var key = (target, target.width, target.height, camera.worldToCameraMatrix, camera.projectionMatrix,
                camera.cullingMask, replayVersion, viewVersion);
            // A texture lost, e.g. with the graphics device, must be drawn again.
            if (_drawnFor.Equals(key) && target.IsCreated())
                return;

            DrawNow(camera, record);
            _drawnFor = key;
        }

        /// <summary>Draws what <paramref name="camera"/> sees at once, e.g. on a target of an export's own.</summary>
        public void DrawNow(Camera camera, Action<CommandBuffer, IReadOnlyList<Component>> record)
        {
            using var _ = RecordMarker.Auto();
            Collect(camera);
            _cmd.Clear();
            record(_cmd, _drawn);
            Graphics.ExecuteCommandBuffer(_cmd);
        }

        public void Dispose() => _cmd.Release();

        // The renderers, terrains and graphics the camera sees, in _drawn. The renderers as the main replay shows them,
        // also while a generation replays in its place: drawing a renderer needs it neither enabled nor active.
        // shortcut: while a generation replays, the deactivated terrains, graphics and LOD groups are left out or show
        // all of their levels; draw them by the main replay's state too if previews of a generation must show them.
        private void Collect(Camera camera)
        {
            ObjectIdRenderer.Cull(ReplayObjects.Renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => r != null && r.enabled && ReplayObjects.IsActiveInReplay(r.gameObject) &&
                                              (camera.cullingMask & (1 << r.gameObject.layer)) != 0, _seen);
            _drawn.Clear();
            _drawn.AddRange(_seen);
            foreach (var terrain in ReplayObjects.Terrains)
            {
                if (ObjectIdRenderer.IsDrawn(terrain, camera.cullingMask))
                    _drawn.Add(terrain);
            }

            foreach (var graphic in ReplayObjects.Graphics)
            {
                if (ObjectIdRenderer.IsDrawn(graphic, camera))
                    _drawn.Add(graphic);
            }
        }
    }
}
