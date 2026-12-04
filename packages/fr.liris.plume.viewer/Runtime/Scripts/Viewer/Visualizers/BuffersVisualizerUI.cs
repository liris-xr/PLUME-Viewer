using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class BuffersVisualizerUI : VisualizerUI<BuffersVisualizer>
    {
        public Toggle EnabledToggle { get; private set; }
        public EnumField ViewField { get; private set; }
        public VisualElement DepthSettings { get; private set; }
        public EnumField ColormapField { get; private set; }
        public Toggle AutoRangeToggle { get; private set; }
        public FloatField NearField { get; private set; }
        public FloatField FarField { get; private set; }
        public Slider OpacitySlider { get; private set; }
        public HelpBox UnavailableBox { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            EnabledToggle = Options.Q<Toggle>("enabled");
            ViewField = Options.Q<EnumField>("view");
            ViewField.Init(BufferView.Depth);
            DepthSettings = Options.Q("depth-settings");
            ColormapField = Options.Q<EnumField>("colormap");
            ColormapField.Init(DepthColormap.Viridis);
            AutoRangeToggle = Options.Q<Toggle>("auto-range");
            NearField = Options.Q<FloatField>("near");
            FarField = Options.Q<FloatField>("far");
            OpacitySlider = Options.Q<Slider>("opacity");
            UnavailableBox = Options.Q<HelpBox>("unavailable");
        }

        public override string GetTitle() => "Buffers";
    }
}
