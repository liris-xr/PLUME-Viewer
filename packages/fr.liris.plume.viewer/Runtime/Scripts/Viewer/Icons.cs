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

        private static readonly HashSet<string> UiTypes = new()
        {
            "Image", "RawImage", "Text", "TMPText", "TextMeshPro", "TextMeshProUGUI", "Button", "Toggle", "Slider",
            "Scrollbar", "ScrollRect", "Dropdown", "InputField", "Mask", "RectMask2D", "Selectable", "Shadow",
            "ContentSizeFitter", "AspectRatioFitter", "LayoutElement", "GridLayoutGroup",
            "HorizontalOrVerticalLayoutGroup", "HorizontalLayoutGroup", "VerticalLayoutGroup"
        };

        private static readonly Dictionary<string, Texture2D> Loaded = new();

        /// <summary>Resource path of the icon of a component type, by name (e.g. "MeshRenderer").</summary>
        public static string ForComponent(string type)
        {
            if (type is "Transform" or "RectTransform")
                return Folder + "transform";
            if (type.StartsWith("Canvas") || UiTypes.Contains(type))
                return Folder + "ui";
            if (type.StartsWith("XR"))
                return Folder + "xr";
            if (type.Contains("Camera"))
                return Folder + "camera";
            if (type.Contains("Probe"))
                return Folder + "probe";
            if (type.Contains("Light") || type == "LensFlare")
                return Folder + "light";
            if (type == "SkinnedMeshRenderer")
                return Folder + "skinned_mesh";
            if (type == "MeshFilter")
                return Folder + "mesh_filter";
            if (type.Contains("Particle") || type == "VisualEffect")
                return Folder + "particles";
            if (type.EndsWith("Renderer") || type == "LODGroup")
                return Folder + "mesh_renderer";
            if (type.Contains("Collider") || type == "CharacterController")
                return Folder + "collider";
            if (type.StartsWith("Rigidbody"))
                return Folder + "rigidbody";
            if (type.StartsWith("Anim"))
                return Folder + "animator";
            if (type.StartsWith("Audio"))
                return Folder + "audio";
            if (type.Contains("Volume") || type.Contains("Fog") || type.Contains("Sky") || type == "DecalProjector")
                return Folder + "volume";

            return Folder + "component";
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
