using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// Icons of the objects shown in the viewer, like those of the Unity editor, which are not available at runtime.
    /// They are drawn at twice the size they are shown at, for high DPI screens.
    /// </summary>
    public static class Icons
    {
        private const string Folder = "UI/Images/Dark/Components/";

        public const string GameObject = Folder + "gameobject";
        public const string Scene = Folder + "scene";

        // By type name: the components the record holds, and the common ones of their families.
        private static readonly Dictionary<string, string> ByType = new()
        {
            ["Transform"] = "transform", ["RectTransform"] = "rect_transform",
            ["MeshFilter"] = "mesh_filter", ["MeshRenderer"] = "mesh_renderer",
            ["SkinnedMeshRenderer"] = "skinned_mesh", ["SpriteRenderer"] = "sprite_renderer",
            ["LineRenderer"] = "line_renderer", ["TrailRenderer"] = "trail_renderer", ["LODGroup"] = "lod_group",
            ["Terrain"] = "terrain",
            ["BoxCollider"] = "box_collider", ["SphereCollider"] = "sphere_collider",
            ["CapsuleCollider"] = "capsule_collider", ["MeshCollider"] = "mesh_collider",
            ["TerrainCollider"] = "terrain_collider", ["CharacterController"] = "character_controller",
            ["Rigidbody"] = "rigidbody",
            ["Camera"] = "camera", ["Light"] = "light", ["ReflectionProbe"] = "reflection_probe",
            ["LensFlare"] = "lens_flare", ["LensFlareComponentSRP"] = "lens_flare", ["DecalProjector"] = "decal_projector",
            ["Volume"] = "volume", ["ReflectionProxyVolume"] = "volume", ["LocalVolumetricFog"] = "fog",
            ["StaticLightingSky"] = "sky",
            ["AudioSource"] = "audio", ["AudioListener"] = "audio", ["Animator"] = "animator", ["Animation"] = "animator",
            ["ParticleSystem"] = "particles", ["ParticleSystemRenderer"] = "particles", ["VisualEffect"] = "vfx",
            ["Canvas"] = "canvas", ["CanvasRenderer"] = "canvas", ["CanvasGroup"] = "canvas_group",
            ["CanvasScaler"] = "canvas_scaler",
            ["Image"] = "image", ["RawImage"] = "raw_image",
            ["Text"] = "text", ["TextMeshPro"] = "text", ["TextMeshProUGUI"] = "text",
            ["Button"] = "button", ["Toggle"] = "toggle", ["Slider"] = "slider", ["Scrollbar"] = "scrollbar",
            ["ScrollRect"] = "scroll_rect", ["Dropdown"] = "dropdown", ["TMP_Dropdown"] = "dropdown",
            ["InputField"] = "input_field", ["TMP_InputField"] = "input_field",
            ["Mask"] = "mask", ["RectMask2D"] = "mask",
            ["GridLayoutGroup"] = "layout", ["HorizontalLayoutGroup"] = "layout", ["VerticalLayoutGroup"] = "layout",
            ["LayoutElement"] = "layout_element", ["ContentSizeFitter"] = "layout_element",
            ["AspectRatioFitter"] = "layout_element", ["Shadow"] = "shadow", ["Outline"] = "shadow"
        };

        private static readonly Dictionary<string, Texture2D> Loaded = new();

        /// <summary>
        /// Resource path of the icon of a component type, by name (e.g. "MeshRenderer"): its own, else its family's
        /// (e.g. any XR interactor, a render pipeline's additional camera data).
        /// </summary>
        public static string ForComponent(string type)
        {
            if (ByType.TryGetValue(type, out var icon))
                return Folder + icon;

            icon = type switch
            {
                _ when type.StartsWith("XR") => type.Contains("Interactor") ? "xr_interactor" : "xr_interactable",
                _ when type.EndsWith("CameraData") || type.Contains("Camera") => "camera",
                _ when type.EndsWith("LightData") || type.Contains("Light") => "light",
                _ when type.EndsWith("ReflectionData") || type.Contains("Probe") => "reflection_probe",
                _ when type.Contains("Collider") => "box_collider",
                _ when type.StartsWith("Rigidbody") => "rigidbody",
                _ when type.Contains("Particle") => "particles",
                _ when type.EndsWith("Renderer") => "mesh_renderer",
                _ when type.StartsWith("Anim") => "animator",
                _ when type.StartsWith("Audio") => "audio",
                _ when type.Contains("Fog") => "fog",
                _ when type.Contains("Volume") => "volume",
                _ when type.Contains("Layout") => "layout",
                _ => "component"
            };
            return Folder + icon;
        }

        /// <summary>The icon at a resource path, loaded once.</summary>
        public static Texture2D Load(string path)
        {
            if (!Loaded.TryGetValue(path, out var icon) || icon == null)
                Loaded[path] = icon = Resources.Load<Texture2D>(path);

            return icon;
        }
    }
}
