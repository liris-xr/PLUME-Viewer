using System.Linq;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class EyeGazeVisualizerPresenter : MonoBehaviour
    {
        public string defaultXrCameraId = "";
        public float defaultFovealAngleDeg = 2.5f;
        public float defaultNSigmas = 4f;
        public Colormap defaultColormap = Colormap.Turbo;

        public EyeGazeVisualizer module;
        public EyeGazeVisualizerUI ui;

        private void Start()
        {
            ui.EnabledToggle.value = false;
            ui.XrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(defaultXrCameraId), ObjectHints.Tagged("MainCamera"));
            ui.GazePositionActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position");
            ui.GazeRotationActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation");
            ui.FovealAngleField.value = defaultFovealAngleDeg;
            ui.NSigmasField.value = defaultNSigmas;
            ui.ColormapField.value = defaultColormap;
        }

        private Record _sourceRecord;

        private void FixedUpdate()
        {
            module.isEnabled = ui.EnabledToggle.value;

            if (module.player.IsRecordLoaded)
            {
                // One gaze source per record, shared with the gaze analyses.
                if (_sourceRecord != module.player.Record)
                {
                    _sourceRecord = module.player.Record;
                    EyeGazeSourceSettings.For(_sourceRecord).Bind(ui.XrCameraField, ui.GazePositionActionField,
                        ui.GazeRotationActionField, ui.GazeFrameField, ui.FovealAngleField, ui.NSigmasField);
                }

                ui.GazeFrameField.Refresh(module.player.Record, ui.XrCameraField.References.FirstOrDefault(),
                    ui.GazePositionActionField.ActionName, ui.GazeRotationActionField.ActionName,
                    module.player.Record.FullRange);
            }
            module.gazeOverTime = ui.GazeFrameField.Gaze;
            module.halfAngleDeg = ui.FovealAngleField.value;
            module.nSigmas = ui.NSigmasField.value;
            module.colormap = ui.ColormapField.value;
            module.showCone = ui.ShowConeToggle.value;
            module.ignored = ui.IgnoredField.References;
            // A slot kept while enabled, hidden but laid out without a status, for playback not to shift the panel.
            ui.StatusBox.text = module.Status ?? "";
            ui.StatusBox.style.display = module.isEnabled ? DisplayStyle.Flex : DisplayStyle.None;
            ui.StatusBox.style.visibility = module.Status != null ? Visibility.Visible : Visibility.Hidden;
        }
    }
}
