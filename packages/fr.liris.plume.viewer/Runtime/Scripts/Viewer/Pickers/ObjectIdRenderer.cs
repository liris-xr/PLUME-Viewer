using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Draws renderers seen by a camera in flat colors: to find the renderer under a pixel, each in a color identifying
    /// it, or to draw the silhouette of some of them. Works with any render pipeline and without colliders or
    /// readable meshes. Also draws terrains and the quads of UI graphics, which are not renderers.
    /// </summary>
    public static class ObjectIdRenderer
    {
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");
        private static readonly int ViewProjectionProperty = Shader.PropertyToID("_PlumeViewProjection");
        private static readonly int FirstTriangleProperty = Shader.PropertyToID("_PlumeFirstTriangle");
        private static readonly int CullProperty = Shader.PropertyToID("_PlumeCull");

        private static Material _material;
        private static Texture2D _readback;
        private static Texture2D _pixelReadback;
        private static readonly Renderer[] Single = new Renderer[1];

        // Reused by every draw, on the main thread.
        private static readonly CommandBuffer CommandBuffer = new() { name = "PLUME object ids" };
        private static readonly List<Renderer> Drawn = new();
        private static readonly List<Material> Materials = new();
        private static readonly List<Material> DrawnMaterials = new();
        private static readonly HashSet<Renderer> LodHidden = new();
        private static readonly Plane[] Frustum = new Plane[6];

        // GetLODs copies them: read again only when the replay changes them.
        private static readonly Dictionary<LODGroup, LOD[]> Lods = new();
        private static int _lodsChanges = -1;

        // shortcut: occluders only need the terrain's shape, a few cm of error; raise it if thin occluders leak.
        private const int TerrainMeshResolution = 129;
        private static readonly Dictionary<TerrainData, (Mesh Mesh, Vector3 Size)> TerrainMeshes = new();

        // Between the quads of a canvas's successive graphics, in metres: well above the depth buffer's precision.
        private const float GraphicSpacing = 5e-4f;

        // The quads of the graphics of a draw, by their order in it.
        private static readonly List<Mesh> Quads = new();
        private static readonly Vector3[] QuadCorners = new Vector3[4];
        private static readonly int[] QuadTriangles = { 0, 1, 2, 0, 2, 3 };
        private static readonly List<RectMask2D> RectMasks = new();
        private static readonly List<Mask> Masks = new();
        private static readonly List<Canvas> Canvases = new();

        // The graphics of each canvas in hierarchy order, for the graphics without a depth: read again once per draw
        // into the same list, kept from draw to draw.
        private static readonly Dictionary<Canvas, List<Graphic>> CanvasGraphics = new();
        private static readonly HashSet<Canvas> CanvasesRead = new();

        static ObjectIdRenderer()
        {
            TerrainCallbacks.heightmapChanged += (terrain, _, _) =>
            {
                if (terrain.terrainData != null && TerrainMeshes.Remove(terrain.terrainData, out var cached))
                    Object.Destroy(cached.Mesh);
            };
        }

        /// <param name="viewportPoint">Point in the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left.</param>
        /// <param name="drawn">What the camera draws, e.g. of a replay (see
        /// <see cref="VisibilityBuffer.Collect"/>).</param>
        /// <returns>The frontmost component at that point, or null.</returns>
        public static Component Pick(Camera camera, Vector2 viewportPoint, IEnumerable<Component> drawn)
        {
            return PickAll(camera, viewportPoint, drawn, 1).FirstOrDefault();
        }

        /// <returns>The components at that point, front to back, at most <paramref name="max"/>: each is found by
        /// drawing those not found yet.</returns>
        public static List<Component> PickAll(Camera camera, Vector2 viewportPoint, IEnumerable<Component> drawn,
            int max)
        {
            var ray = camera.ViewportPointToRay(viewportPoint);
            var candidates = drawn.Where(c => c is not Renderer r || r.bounds.IntersectRay(ray)).ToList();
            var hits = new List<Component>();
            var matrix = ViewportRectMatrix(new Rect(viewportPoint, Vector2.zero), camera.pixelWidth,
                camera.pixelHeight);

            while (hits.Count < max && candidates.Count > 0)
            {
                var ids = ReadIds(camera, matrix, candidates, 1, 1);

                if (ids.Count == 0)
                    break;

                var hit = candidates[ids.First()];
                hits.Add(hit);
                candidates.Remove(hit);
            }

            return hits;
        }

        /// <param name="viewportRect">Rectangle of the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left.</param>
        /// <returns>The components seen in the rectangle, in no particular order.</returns>
        public static List<Component> PickRect(Camera camera, Rect viewportRect, IEnumerable<Component> drawn)
        {
            var candidates = drawn.ToList();
            var width = Mathf.Max(1, Mathf.RoundToInt(viewportRect.width * camera.pixelWidth));
            var height = Mathf.Max(1, Mathf.RoundToInt(viewportRect.height * camera.pixelHeight));
            var ids = ReadIds(camera, ViewportRectMatrix(viewportRect, camera.pixelWidth, camera.pixelHeight),
                candidates, width, height);
            return ids.Select(index => candidates[index]).ToList();
        }

        // Draws each candidate in a color identifying it, then reads back the indices of those drawn.
        private static HashSet<int> ReadIds(Camera camera, Matrix4x4 projectionOffset, List<Component> candidates,
            int width, int height)
        {
            var ids = new HashSet<int>();

            if (candidates.Count == 0)
                return ids;

            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            Draw(target, camera, projectionOffset, candidates, index => EncodeId(index + 1));

            if (_readback == null || _readback.width != width || _readback.height != height)
            {
                if (_readback != null)
                    Object.Destroy(_readback);

                _readback = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };
            }

            var previousActive = RenderTexture.active;
            RenderTexture.active = target;
            _readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(target);

            foreach (var pixel in _readback.GetPixels32())
            {
                var id = DecodeId(pixel);

                if (id > 0 && id <= candidates.Count)
                    ids.Add(id - 1);
            }

            return ids;
        }

        /// <returns>The color in which a pass of <paramref name="material"/>, drawn as by Draw, draws
        /// <paramref name="renderer"/> at that point of the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left; clear where it is not.</returns>
        public static Color32 ReadPixel(Camera camera, Vector2 viewportPoint, Renderer renderer, Material material,
            int pass, Action<CommandBuffer, Component> setUp = null)
        {
            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(1, 1, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            Single[0] = renderer;
            Draw(target, camera.worldToCameraMatrix, PixelProjection(camera, viewportPoint), Single, _ => Vector4.zero,
                material, pass, setUp);

            if (_pixelReadback == null)
                _pixelReadback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };

            var previousActive = RenderTexture.active;
            RenderTexture.active = target;
            _pixelReadback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(target);
            return _pixelReadback.GetPixel(0, 0);
        }

        /// <summary>Draws the silhouette of <paramref name="renderers"/> seen by the camera, in white.</summary>
        public static void DrawSilhouette(RenderTexture target, Camera camera, IEnumerable<Renderer> renderers)
        {
            Drawn.Clear();

            foreach (var r in renderers)
            {
                if (IsDrawn(r, camera.cullingMask))
                    Drawn.Add(r);
            }

            Draw(target, camera, Matrix4x4.identity, Drawn, _ => Vector4.one);
        }

        /// <summary>The material drawing each object in its color, which <see cref="EncodeId"/> makes an id.
        /// </summary>
        public static Material IdMaterial => _material != null
            ? _material
            : _material = new Material(Resources.Load<Shader>("Shaders/ObjectId"))
                { hideFlags = HideFlags.HideAndDontSave };

        /// <summary>The projection of <paramref name="camera"/> zoomed on the pixel at that point of its viewport,
        /// (0, 0) at bottom left, so that a target of one pixel shows it.</summary>
        public static Matrix4x4 PixelProjection(Camera camera, Vector2 viewportPoint) =>
            ViewportRectMatrix(new Rect(viewportPoint, Vector2.zero), camera.pixelWidth, camera.pixelHeight) *
            camera.projectionMatrix;

        /// <summary>Whether a camera of that culling mask draws the terrain's heightmap.</summary>
        /// <param name="isActive">Whether a GameObject is active, as the hierarchy says when null.</param>
        public static bool IsDrawn(Terrain terrain, int cullingMask, Predicate<GameObject> isActive = null)
        {
            return terrain != null && terrain.enabled && terrain.drawHeightmap && terrain.terrainData != null &&
                   terrain.shadowCastingMode != ShadowCastingMode.ShadowsOnly &&
                   IsOnADrawnRenderingLayer(terrain.renderingLayerMask) &&
                   (cullingMask & (1 << terrain.gameObject.layer)) != 0 &&
                   (isActive?.Invoke(terrain.gameObject) ?? terrain.gameObject.activeInHierarchy);
        }

        // A render pipeline draws only what is on a rendering layer, any by default: nothing on none. Built-in ignores
        // them.
        private static bool IsOnADrawnRenderingLayer(uint renderingLayerMask) =>
            renderingLayerMask != 0 || GraphicsSettings.currentRenderPipeline == null;

        /// <summary>Whether the camera draws the UI graphic: visible, on a world space canvas or a screen space one of
        /// that camera. Overlay canvases are drawn over the cameras', by none.</summary>
        /// <param name="isActive">Whether a GameObject is active, as the hierarchy says when null.</param>
        public static bool IsDrawn(Graphic graphic, Camera camera, Predicate<GameObject> isActive = null) =>
            ShownCanvas(graphic, camera.cullingMask, isActive) is { } canvas &&
            (canvas.renderMode == RenderMode.WorldSpace ||
             canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera == camera);

        /// <summary>Whether a camera of that culling mask draws the UI graphic in the world: visible, on a world space
        /// canvas. A screen space canvas is drawn in front of one camera only, or over them all.</summary>
        /// <param name="isActive">Whether a GameObject is active, as the hierarchy says when null.</param>
        public static bool IsDrawn(Graphic graphic, int cullingMask, Predicate<GameObject> isActive = null) =>
            ShownCanvas(graphic, cullingMask, isActive) is { renderMode: RenderMode.WorldSpace };

        // The root canvas of the graphic, if it shows it to a camera of that culling mask; else null.
        private static Canvas ShownCanvas(Graphic graphic, int cullingMask, Predicate<GameObject> isActive)
        {
            if (graphic == null || !graphic.enabled ||
                !(isActive?.Invoke(graphic.gameObject) ?? graphic.gameObject.activeInHierarchy) ||
                graphic.canvasRenderer.cull || (cullingMask & (1 << graphic.gameObject.layer)) == 0 ||
                graphic.canvasRenderer.GetInheritedAlpha() * graphic.color.a <= 0 ||
                graphic.TryGetComponent<Mask>(out var mask) && mask.enabled && !mask.showMaskGraphic)
                return null;

            return RootCanvas(graphic);
        }

        // Graphic.canvas is null while the graphic is deactivated, e.g. with the main replay's roots.
        private static Canvas RootCanvas(Graphic graphic)
        {
            graphic.GetComponentsInParent(true, Canvases);
            // A loop: LastOrDefault enumerates through a new object.
            for (var i = Canvases.Count - 1; i >= 0; i--)
            {
                if (Canvases[i].enabled)
                    return Canvases[i];
            }

            return null;
        }

        // The order its canvas draws the graphic in: its rank in the hierarchy of the canvas, which draws in that order.
        // Not its depth, which Unity updates only as it draws the canvas, once per viewer frame, unknown (-1) while
        // deactivated: a generation replays many frames per viewer frame, and would see their order as fast as it runs.
        private static int DrawOrder(Graphic graphic)
        {
            var canvas = RootCanvas(graphic);
            if (canvas == null)
                return 0;

            if (!CanvasGraphics.TryGetValue(canvas, out var graphics))
                CanvasGraphics[canvas] = graphics = new List<Graphic>();
            if (CanvasesRead.Add(canvas))
                canvas.GetComponentsInChildren(true, graphics);
            return graphics.IndexOf(graphic);
        }

        /// <summary>Whether a camera of that culling mask draws the renderer, as Unity decides: an object it does not
        /// show must not be picked, nor hide another.</summary>
        /// <param name="isActive">Whether a GameObject is active, as the hierarchy says when null.</param>
        public static bool IsDrawn(Renderer r, int cullingMask, Predicate<GameObject> isActive = null)
        {
            if (r == null || !r.enabled || r.forceRenderingOff ||
                r.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                !IsOnADrawnRenderingLayer(r.renderingLayerMask) || (cullingMask & (1 << r.gameObject.layer)) == 0 ||
                !(isActive?.Invoke(r.gameObject) ?? r.gameObject.activeInHierarchy))
                return false;

            // Unity draws a submesh per material: none without any, but a missing one in the error shader's magenta.
            r.GetSharedMaterials(DrawnMaterials);
            return DrawnMaterials.Count > 0;
        }

        /// <summary>
        /// Fills <paramref name="seen"/> with the renderers a viewpoint of that culling mask draws (see
        /// <see cref="IsDrawn(Renderer, int, Predicate{GameObject})"/>), but those <paramref name="hidden"/> accepts,
        /// that it can see: in its frustum, and at the level of their LOD group it shows. Every frame of a redraw:
        /// allocates nothing.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="projection">Projection matrix, in OpenGL convention.</param>
        /// <param name="hidden">Renderers left out, or null for none.</param>
        /// <param name="isActive">Whether a GameObject is active, as the hierarchy says when null.</param>
        public static void Cull(IReadOnlyList<Renderer> renderers, IReadOnlyList<LODGroup> lodGroups, Matrix4x4 view,
            Matrix4x4 projection, int cullingMask, Predicate<Component> hidden, List<Renderer> seen,
            Predicate<GameObject> isActive = null)
        {
            LodHidden.Clear();
            Vector3 eye = view.inverse.GetColumn(3);
            for (var i = 0; i < lodGroups.Count; i++)
                AddHiddenLods(lodGroups[i], eye, projection, isActive);

            GeometryUtility.CalculateFrustumPlanes(projection * view, Frustum);
            seen.Clear();
            for (var i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                // The frustum first: a narrow viewpoint rejects most renderers there, in fewer native calls.
                if (r != null && GeometryUtility.TestPlanesAABB(Frustum, r.bounds) && hidden?.Invoke(r) != true &&
                    IsDrawn(r, cullingMask, isActive) && !LodHidden.Contains(r))
                    seen.Add(r);
            }
        }

        // Unity's rule: the first level whose screen relative transition height the group's height on screen reaches,
        // none past the last one.
        private static void AddHiddenLods(LODGroup lodGroup, Vector3 eye, Matrix4x4 projection,
            Predicate<GameObject> isActive)
        {
            // A disabled group shows all of its levels.
            if (lodGroup == null || !lodGroup.enabled ||
                !(isActive?.Invoke(lodGroup.gameObject) ?? lodGroup.gameObject.activeInHierarchy))
                return;

            var t = lodGroup.transform;
            var scale = t.lossyScale;
            var size = lodGroup.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            // m11 is 1 / tan(fov / 2) in perspective, 1 / size in orthographic, where m33 is 1.
            var distance = projection.m33 == 1
                ? 1
                : Mathf.Max(Vector3.Distance(eye, t.TransformPoint(lodGroup.localReferencePoint)), 1e-6f);
            var height = size * 0.5f * Mathf.Abs(projection.m11) / distance * QualitySettings.lodBias;

            if (_lodsChanges != LODGroupPlayerModule.LodsChanges)
            {
                Lods.Clear();
                _lodsChanges = LODGroupPlayerModule.LodsChanges;
            }

            if (!Lods.TryGetValue(lodGroup, out var lods))
                Lods[lodGroup] = lods = lodGroup.GetLODs();
            var shown = lods.Length;
            for (var i = 0; i < lods.Length && shown == lods.Length; i++)
            {
                if (height >= lods[i].screenRelativeTransitionHeight)
                    shown = i;
            }

            for (var i = 0; i < lods.Length; i++)
            {
                if (i == shown)
                    continue;

                foreach (var r in lods[i].renderers)
                {
                    if (r != null)
                        LodHidden.Add(r);
                }
            }

            // A renderer shared with the shown level stays shown.
            if (shown < lods.Length)
            {
                foreach (var r in lods[shown].renderers)
                    LodHidden.Remove(r);
            }
        }

        // The heightmap as a mesh in the terrain's space, downsampled, built again when the heightmap or size change.
        private static Mesh TerrainMesh(TerrainData data)
        {
            if (TerrainMeshes.TryGetValue(data, out var cached) && cached.Mesh != null && cached.Size == data.size)
                return cached.Mesh;

            if (cached.Mesh != null)
                Object.Destroy(cached.Mesh);

            var resolution = data.heightmapResolution;
            var n = Mathf.Min(resolution, TerrainMeshResolution);
            var size = data.size;
            var vertices = new Vector3[n * n];
            var triangles = new int[(n - 1) * (n - 1) * 6];

            for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var height = data.GetHeight(x * (resolution - 1) / (n - 1), z * (resolution - 1) / (n - 1));
                vertices[z * n + x] = new Vector3(x * size.x / (n - 1), height, z * size.z / (n - 1));
            }

            var index = 0;
            for (var z = 0; z < n - 1; z++)
            for (var x = 0; x < n - 1; x++)
            {
                // Clockwise seen from above, the side Unity draws.
                var corner = z * n + x;
                triangles[index++] = corner;
                triangles[index++] = corner + n;
                triangles[index++] = corner + 1;
                triangles[index++] = corner + 1;
                triangles[index++] = corner + n;
                triangles[index++] = corner + n + 1;
            }

            var mesh = new Mesh { name = "PLUME terrain occluder", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            TerrainMeshes[data] = (mesh, size);
            return mesh;
        }

        private static void Draw(RenderTexture target, Camera camera, Matrix4x4 projectionOffset,
            IReadOnlyList<Component> renderers, Func<int, Vector4> color)
        {
            Draw(target, camera.worldToCameraMatrix, projectionOffset * camera.projectionMatrix, renderers, color,
                IdMaterial, 0);
        }

        /// <summary>
        /// Clears the target and draws renderers, terrains and UI graphics with a pass of <paramref name="material"/>,
        /// whose shader reads Unity's object matrix, and the view, color and cull mode as ObjectId's does, and the
        /// index of the first triangle of the submesh drawn in its mesh as SurfaceIds's does. A terrain is drawn as its
        /// heightmap, downsampled; a graphic as its rectangle, clipped by the masks above it that are rectangles too.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="projection">Projection matrix, in OpenGL convention.</param>
        /// <param name="drawn">Renderers, terrains and graphics; any other component is not drawn.</param>
        /// <param name="color">The color of each drawn component, by its index.</param>
        /// <param name="setUp">Sets more properties of a component, before it is drawn.</param>
        /// <param name="secondTarget">Of the size of the target, for a pass writing two targets; none when null.
        /// </param>
        public static void Draw(RenderTexture target, Matrix4x4 view, Matrix4x4 projection,
            IReadOnlyList<Component> drawn, Func<int, Vector4> color, Material material, int pass,
            Action<CommandBuffer, Component> setUp = null, RenderTexture secondTarget = null)
        {
            CommandBuffer.Clear();
            Record(CommandBuffer, target, view, projection, drawn, color, material, pass, setUp,
                secondTarget: secondTarget);
            Graphics.ExecuteCommandBuffer(CommandBuffer);
        }

        /// <summary>Records in <paramref name="cmd"/> what <see cref="Draw"/> draws, to execute at once: the quads of
        /// the graphics are shared by every draw.</summary>
        /// <param name="materialOf">The material of a component's submesh, in place of <paramref name="material"/>,
        /// or null for it.</param>
        public static void Record(CommandBuffer cmd, RenderTexture target, Matrix4x4 view, Matrix4x4 projection,
            IReadOnlyList<Component> drawn, Func<int, Vector4> color, Material material, int pass,
            Action<CommandBuffer, Component> setUp = null, Func<Component, int, Material> materialOf = null,
            RenderTexture secondTarget = null)
        {
            if (secondTarget == null)
                cmd.SetRenderTarget(target);
            else
                cmd.SetRenderTarget(new RenderTargetIdentifier[] { target, secondTarget }, target.depthBuffer);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetGlobalMatrix(ViewProjectionProperty, GL.GetGPUProjectionMatrix(projection, true) * view);
            var quads = 0;
            CanvasesRead.Clear();
            // shortcut: forgets the canvases' lists past this many, e.g. those of destroyed canvases.
            if (CanvasGraphics.Count > 256)
                CanvasGraphics.Clear();

            for (var i = 0; i < drawn.Count; i++)
            {
                cmd.SetGlobalVector(ObjectIdProperty, color(i));
                cmd.SetGlobalFloat(FirstTriangleProperty, 0);

                switch (drawn[i])
                {
                    case Renderer r:
                        setUp?.Invoke(cmd, r);

                        // One submesh per material, as the renderer draws them.
                        r.GetSharedMaterials(Materials);
                        var subMeshCount = Mathf.Max(1, Materials.Count);
                        var mesh = RendererGeometry.MeshOf(r);
                        for (var subMesh = 0; subMesh < subMeshCount; subMesh++)
                        {
                            // shortcut: assumes the submeshes before are triangles, as Unity's mesh importers make
                            // them.
                            cmd.SetGlobalFloat(FirstTriangleProperty, mesh != null && mesh.subMeshCount > 0
                                ? mesh.GetIndexStart(Mathf.Min(subMesh, mesh.subMeshCount - 1)) / 3
                                : 0);
                            cmd.SetGlobalFloat(CullProperty,
                                (float)CullOf(subMesh < Materials.Count ? Materials[subMesh] : null));
                            cmd.DrawRenderer(r, materialOf?.Invoke(r, subMesh) ?? material, subMesh, pass);
                        }

                        break;
                    case Terrain terrain:
                        cmd.SetGlobalFloat(CullProperty, (float)CullMode.Back);
                        setUp?.Invoke(cmd, terrain);
                        cmd.DrawMesh(TerrainMesh(terrain.terrainData), Matrix4x4.Translate(terrain.GetPosition()),
                            materialOf?.Invoke(terrain, 0) ?? material, 0, pass);
                        break;
                    case Graphic graphic when ClippedRect(graphic) is { } rect:
                        // UI shaders draw both sides.
                        cmd.SetGlobalFloat(CullProperty, (float)CullMode.Off);
                        setUp?.Invoke(cmd, graphic);
                        cmd.DrawMesh(Quad(quads++, rect), QuadToWorld(graphic),
                            materialOf?.Invoke(graphic, 0) ?? material, 0, pass);
                        break;
                }
            }
        }

        /// <summary>World bounds of the quad <see cref="Draw"/> draws for the UI graphic, before its masks clip it,
        /// whatever its order in its canvas below <paramref name="graphics"/>, e.g. the number of graphics in the scene.
        /// </summary>
        public static Bounds BoundsOf(Graphic graphic, int graphics)
        {
            var rect = graphic.rectTransform.rect;
            var toWorld = graphic.transform.localToWorldMatrix;
            var bounds = new Bounds(toWorld.MultiplyPoint3x4(rect.min), Vector3.zero);
            bounds.Encapsulate(toWorld.MultiplyPoint3x4(new Vector3(rect.xMin, rect.yMax)));
            bounds.Encapsulate(toWorld.MultiplyPoint3x4(rect.max));
            bounds.Encapsulate(toWorld.MultiplyPoint3x4(new Vector3(rect.xMax, rect.yMin)));
            // Up to as near as the last of them: its order, read in the hierarchy, costs more than the bounds.
            var nearest = toWorld.MultiplyVector(new Vector3(0, 0, -Nearer(graphic, graphics)));
            bounds.Encapsulate(bounds.min + nearest);
            bounds.Encapsulate(bounds.max + nearest);
            return bounds;
        }

        // From the graphic's space to the world, where its quad is drawn: coplanar graphics are drawn without depth by
        // the canvas in their order, so each is nearer than those before.
        // shortcut: nearer along the canvas's front, farther for a canvas seen from behind.
        private static Matrix4x4 QuadToWorld(Graphic graphic) =>
            graphic.transform.localToWorldMatrix *
            Matrix4x4.Translate(new Vector3(0, 0, -Nearer(graphic, Mathf.Max(DrawOrder(graphic), 0))));

        // How much nearer than the canvas a graphic of that order is drawn, along its axis.
        private static float Nearer(Graphic graphic, int order) =>
            order * GraphicSpacing / Mathf.Max(Mathf.Abs(graphic.transform.lossyScale.z), 1e-6f);

        // The rectangle of the graphic in its space, clipped by its masks that are rectangles in that space, i.e. only
        // moved and scaled relative to it; null when they clip it all.
        private static Rect? ClippedRect(Graphic graphic)
        {
            var rect = graphic.rectTransform.rect;
            if (graphic is not MaskableGraphic { maskable: true })
                return rect;

            // Also those deactivated with the graphic, as IsDrawn's graphics may be.
            graphic.GetComponentsInParent(true, RectMasks);
            graphic.GetComponentsInParent(true, Masks);
            var worldToGraphic = graphic.transform.worldToLocalMatrix;
            // Plain loops: called for every graphic of every draw, where LINQ allocated a few objects each time.
            foreach (var mask in RectMasks)
            {
                if (mask.enabled && !ClipBy(mask.transform, worldToGraphic, ref rect))
                    return null;
            }

            foreach (var mask in Masks)
            {
                if (mask.enabled && mask.graphic != null && mask.graphic.enabled &&
                    !ClipBy(mask.transform, worldToGraphic, ref rect))
                    return null;
            }

            return rect;
        }

        // Clips the rectangle by the mask's when the mask is only moved and scaled relative to it; false when nothing
        // is left.
        private static bool ClipBy(Transform mask, Matrix4x4 worldToGraphic, ref Rect rect)
        {
            var toGraphic = worldToGraphic * mask.localToWorldMatrix;
            if (!IsMovedAndScaled(toGraphic))
                return true;

            var maskRect = ((RectTransform)mask).rect;
            Vector2 a = toGraphic.MultiplyPoint3x4(maskRect.min);
            Vector2 b = toGraphic.MultiplyPoint3x4(maskRect.max);
            rect = Rect.MinMaxRect(Mathf.Max(rect.xMin, Mathf.Min(a.x, b.x)),
                Mathf.Max(rect.yMin, Mathf.Min(a.y, b.y)), Mathf.Min(rect.xMax, Mathf.Max(a.x, b.x)),
                Mathf.Min(rect.yMax, Mathf.Max(a.y, b.y)));
            return rect.width > 0 && rect.height > 0;
        }

        // Whether the matrix maps the XY plane onto itself without rotating it: x and y only scaled, z left 0.
        private static bool IsMovedAndScaled(Matrix4x4 m)
        {
            const float tolerance = 1e-4f;
            return Mathf.Abs(m.m01) + Mathf.Abs(m.m10) + Mathf.Abs(m.m20) + Mathf.Abs(m.m21) <=
                   tolerance * (Mathf.Abs(m.m00) + Mathf.Abs(m.m11));
        }

        // A quad over the rectangle, the order-th of a draw: each graphic of a draw needs its own.
        private static Mesh Quad(int order, Rect rect)
        {
            if (order == Quads.Count)
                Quads.Add(new Mesh { name = "PLUME graphic quad", hideFlags = HideFlags.HideAndDontSave });

            QuadCorners[0] = new Vector3(rect.xMin, rect.yMin);
            QuadCorners[1] = new Vector3(rect.xMin, rect.yMax);
            QuadCorners[2] = new Vector3(rect.xMax, rect.yMax);
            QuadCorners[3] = new Vector3(rect.xMax, rect.yMin);
            var mesh = Quads[order];
            mesh.vertices = QuadCorners;
            mesh.triangles = QuadTriangles;
            return mesh;
        }

        // The faces the material culls, by its cull property: HDRP's, or URP's and most custom shaders'.
        // shortcut: a shader with a fixed Cull state is taken as culling back faces; read the state if one is not.
        private static CullMode CullOf(Material material)
        {
            if (material == null)
                return CullMode.Back;
            if (material.HasProperty("_CullMode"))
                return (CullMode)material.GetFloat("_CullMode");
            return material.HasProperty("_Cull") ? (CullMode)material.GetFloat("_Cull") : CullMode.Back;
        }

        // Zooms the projection on the rectangle, so that it covers the whole target; an empty rectangle is the pixel
        // at its position.
        private static Matrix4x4 ViewportRectMatrix(Rect viewportRect, int pixelWidth, int pixelHeight)
        {
            var size = new Vector2(Mathf.Max(viewportRect.width, 1f / pixelWidth),
                Mathf.Max(viewportRect.height, 1f / pixelHeight));
            var center = viewportRect.width > 0 ? viewportRect.center : viewportRect.position;
            var matrix = Matrix4x4.identity;
            matrix.m00 = 1 / size.x;
            matrix.m11 = 1 / size.y;
            matrix.m03 = -(center.x * 2 - 1) / size.x;
            matrix.m13 = -(center.y * 2 - 1) / size.y;
            return matrix;
        }

        /// <summary>The color of an id, from 1 to 2^24 - 1, as <see cref="IdMaterial"/> draws it; 0 is none.
        /// </summary>
        public static Vector4 EncodeId(int id)
        {
            return new Vector4(id & 0xFF, (id >> 8) & 0xFF, (id >> 16) & 0xFF, 255) / 255f;
        }

        /// <summary>The id of a color <see cref="EncodeId"/> made, read back.</summary>
        public static int DecodeId(Color32 color)
        {
            return color.r | color.g << 8 | color.b << 16;
        }
    }
}
