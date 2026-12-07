using UnityEngine;

namespace PLUME.Viewer.Player
{
    /// <summary>Unity's built-in assets, which records reference but their bundles lack: referenced here to be built
    /// with the viewer.</summary>
    public class BuiltinAssets : MonoBehaviour
    {
        public Mesh cube;
        public Mesh sphere;
        public Mesh cylinder;
        public Mesh quad;
        public Mesh plane;
        public Mesh capsule;

        public Material defaultSkybox;
        public Material defaultMaterial;
        public Material defaultDiffuse;
        public Material defaultTerrainStandard;
        public Material defaultLine;

        public Sprite background;
        public Sprite checkmark;
        public Sprite dropdownArrow;
        public Sprite inputFieldBackground;
        public Sprite knob;
        public Sprite uiSprite;
        public Sprite uiMask;

        public Font legacyRuntime;
    }
}
