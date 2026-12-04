using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazePreviewAnalysisModuleUI : AnalysisModuleUI<EyeGazePreviewAnalysisModule>
    {
        public Toggle EnabledToggle { get; private set; }
        public ObjectPickerField XrCameraField { get; private set; }
        public InputBindingField GazePositionBindingField { get; private set; }
        public InputBindingField GazeRotationBindingField { get; private set; }
        public EnumField CoordinateSystemEnumField { get; private set; }
        public EnumField DataConventionEnumField { get; private set; }
        public FloatField FovealAngleField { get; private set; }
        public FloatField NearOffsetField { get; private set; }
        public FloatField ConeLengthField { get; private set; }

        protected new void Awake()
        {
            base.Awake();

            EnabledToggle = Options.Q<Toggle>("enabled");
            XrCameraField = Options.Q<ObjectPickerField>("xr-camera");
            GazePositionBindingField = Options.Q<InputBindingField>("gaze-position-binding");
            GazeRotationBindingField = Options.Q<InputBindingField>("gaze-rotation-binding");
            CoordinateSystemEnumField = Options.Q<EnumField>("coordinate-system");
            DataConventionEnumField = Options.Q<EnumField>("data-convention");
            FovealAngleField = Options.Q<FloatField>("foveal-angle");
            NearOffsetField = Options.Q<FloatField>("near-offset");
            ConeLengthField = Options.Q<FloatField>("cone-length");
        }

        public override string GetTitle() => "Eye Gaze Preview";
    }
}
