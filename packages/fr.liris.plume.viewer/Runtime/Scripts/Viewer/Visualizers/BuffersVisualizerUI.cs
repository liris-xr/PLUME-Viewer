using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class BuffersVisualizerUI : VisualizerUI<BuffersVisualizer>
    {
        public Toggle EnabledToggle { get; private set; }
        public EnumField ViewField { get; private set; }
        public VisualElement DepthSettings { get; private set; }
        public ColormapField ColormapField { get; private set; }
        public EnumField ScaleField { get; private set; }
        public Toggle AutoRangeToggle { get; private set; }
        public FloatField NearField { get; private set; }
        public FloatField FarField { get; private set; }
        public VisualElement NormalsSettings { get; private set; }
        public Toggle ViewSpaceToggle { get; private set; }
        public VisualElement WorldPositionSettings { get; private set; }
        public FloatField CellSizeField { get; private set; }
        public VisualElement LocalPositionSettings { get; private set; }
        public Toggle MetricStripesToggle { get; private set; }
        public Slider OpacitySlider { get; private set; }
        public HelpBox UnavailableBox { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            EnabledToggle = Options.Q<Toggle>("enabled");
            ViewField = Options.Q<EnumField>("view");
            ViewField.Init(BufferView.Depth);
            ViewField.tooltip = "What the camera sees, as a draw mode: its depth, shading normals (normal maps " +
                                "included) and world positions; or the address heat is attached to: the object, " +
                                "its triangle, the barycentric coordinates in it, the position in its mesh.";
            DepthSettings = Options.Q("depth-settings");
            // A display setting, beside the opacity, of the views that have a color map.
            ColormapField = new ColormapField("Color map:");
            Options.Q("colormap-slot").Add(ColormapField);
            ScaleField = Options.Q<EnumField>("scale");
            ScaleField.Init(DepthScale.Inverse);
            AutoRangeToggle = Options.Q<Toggle>("auto-range");
            NearField = Options.Q<FloatField>("near");
            FarField = Options.Q<FloatField>("far");
            NormalsSettings = Options.Q("normals-settings");
            ViewSpaceToggle = Options.Q<Toggle>("view-space");
            WorldPositionSettings = Options.Q("world-position-settings");
            CellSizeField = Options.Q<FloatField>("cell-size");
            LocalPositionSettings = Options.Q("local-position-settings");
            MetricStripesToggle = Options.Q<Toggle>("metric-stripes");
            OpacitySlider = Options.Q<Slider>("opacity");
            UnavailableBox = Options.Q<HelpBox>("unavailable");
        }

        public override string GetTitle() => "Buffers";
    }
}
