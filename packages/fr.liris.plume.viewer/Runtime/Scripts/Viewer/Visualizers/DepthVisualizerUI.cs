using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class DepthVisualizerUI : VisualizerUI<DepthVisualizer>
    {
        public Toggle EnabledToggle { get; private set; }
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
            ColormapField = Options.Q<EnumField>("colormap");
            ColormapField.Init(DepthColormap.Viridis);
            AutoRangeToggle = Options.Q<Toggle>("auto-range");
            NearField = Options.Q<FloatField>("near");
            FarField = Options.Q<FloatField>("far");
            OpacitySlider = Options.Q<Slider>("opacity");
            UnavailableBox = Options.Q<HelpBox>("unavailable");
        }

        public override string GetTitle() => "Depth";
    }
}
