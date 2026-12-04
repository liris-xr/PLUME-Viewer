using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazePreviewAnalysisModuleUI : AnalysisModuleUI<EyeGazePreviewAnalysisModule>
    {
        public Toggle EnabledToggle { get; private set; }
        public ObjectPickerField XrCameraField { get; private set; }
        public InputActionField GazePositionActionField { get; private set; }
        public InputActionField GazeRotationActionField { get; private set; }
        public EyeGazeFrameField GazeFrameField { get; private set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NearOffsetField { get; private set; }
        public FloatField ConeLengthField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            EnabledToggle = Options.Q<Toggle>("enabled");
            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            GazePositionActionField = Options.Q<InputActionField>("gaze-position-action");
            GazeRotationActionField = Options.Q<InputActionField>("gaze-rotation-action");
            GazeFrameField = Options.Q<EyeGazeFrameField>("gaze-frame");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NearOffsetField = Options.Q<FloatField>("near-offset");
            ConeLengthField = Options.Q<FloatField>("cone-length");
        }

        public override string GetTitle() => "Eye Gaze Preview";
    }
}
