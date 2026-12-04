using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazePreviewAnalysisModulePresenter : MonoBehaviour
    {
        public string defaultXrCameraId = "";
        public string defaultGazePositionBindingPath = "<EyeGaze>/pose/position";
        public string defaultGazeRotationBindingPath = "<EyeGaze>/pose/rotation";
        public float defaultFovealAngleDeg = 2.5f;
        public float defaultNearOffset = 0.15f;
        public float defaultConeLength = 2f;

        public EyeGazePreviewAnalysisModule module;
        public EyeGazePreviewAnalysisModuleUI ui;

        private void Start()
        {
            ui.EnabledToggle.value = false;
            ui.XrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId), ObjectHints.Tagged("MainCamera"));
            ui.GazePositionBindingField.Hint = InputBindingHints.Paths(defaultGazePositionBindingPath);
            ui.GazeRotationBindingField.Hint = InputBindingHints.Paths(defaultGazeRotationBindingPath);
            ui.FovealAngleField.value = defaultFovealAngleDeg;
            ui.NearOffsetField.value = defaultNearOffset;
            ui.ConeLengthField.value = defaultConeLength;
        }

        private void FixedUpdate()
        {
            module.isEnabled = ui.EnabledToggle.value;
            module.xrCameraId = ui.XrCameraField.value.Trim();
            module.gazePositionBindingPath = ui.GazePositionBindingField.Path;
            module.gazeRotationBindingPath = ui.GazeRotationBindingField.Path;
            module.chosenFrame = ui.GazeFrameField.ChosenFrame;
            module.useHeadPose = ui.GazeFrameField.UseHeadPose;

            if (module.player.IsRecordLoaded)
                ui.GazeFrameField.Refresh(module.player.Record, ui.XrCameraField.References.FirstOrDefault(),
                    ui.GazePositionBindingField.Path, ui.GazeRotationBindingField.Path, 0, module.player.Record.Duration);
            module.halfAngleDeg = ui.FovealAngleField.value;
            module.nearOffset = ui.NearOffsetField.value;
            module.coneLength = ui.ConeLengthField.value;
        }
    }
}
