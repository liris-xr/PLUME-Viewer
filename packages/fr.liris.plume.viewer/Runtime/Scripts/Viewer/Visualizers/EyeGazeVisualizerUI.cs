using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class EyeGazeVisualizerUI : VisualizerUI<EyeGazeVisualizer>
    {
        public Toggle EnabledToggle { get; private set; }
        public ObjectPickerField XrCameraField { get; private set; }
        public InputActionField GazePositionActionField { get; private set; }
        public InputActionField GazeRotationActionField { get; private set; }
        public EyeGazeFrameField GazeFrameField { get; private set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NSigmasField { get; private set; }
        public ColormapField ColormapField { get; private set; }
        public Toggle ShowConeToggle { get; private set; }
        public ObjectPickerField IgnoredField { get; private set; }

        /// <summary>Why no gaze is shown, or that it lands on no surface.</summary>
        public HelpBox StatusBox { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            EnabledToggle = Options.Q<Toggle>("enabled");
            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            GazePositionActionField = Options.Q<InputActionField>("gaze-position-action");
            GazeRotationActionField = Options.Q<InputActionField>("gaze-rotation-action");
            GazeFrameField = Options.Q<EyeGazeFrameField>("gaze-frame");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NSigmasField = Options.Q<FloatField>("n-sigmas");
            ColormapField = Options.Q<ColormapField>("colormap");
            ShowConeToggle = Options.Q<Toggle>("show-cone");
            IgnoredField = Options.Q<ObjectPickerField>("ignored");
            StatusBox = Options.Q<HelpBox>("status");
        }

        public override string GetTitle() => "Eye Gaze";
    }
}
