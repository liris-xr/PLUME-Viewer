using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class BuffersVisualizerPresenter : MonoBehaviour
    {
        public BuffersVisualizer module;
        public BuffersVisualizerUI ui;

        private void Update()
        {
            module.isEnabled = ui.EnabledToggle.value;
            module.view = (BufferView)ui.ViewField.value;
            module.colormap = ui.ColormapField.value;
            module.scale = (DepthScale)ui.ScaleField.value;
            module.autoRange = ui.AutoRangeToggle.value;
            module.near = ui.NearField.value;
            module.far = ui.FarField.value;
            module.viewSpaceNormals = ui.ViewSpaceToggle.value;
            module.cellSize = ui.CellSizeField.value;
            module.metricStripes = ui.MetricStripesToggle.value;
            module.opacity = ui.OpacitySlider.value;

            // Only the settings of the view shown; the manual range, unused while the range is automatic.
            Show(ui.DepthSettings, module.view == BufferView.Depth);
            Show(ui.ColormapField, module.view == BufferView.Depth);
            Show(ui.NormalsSettings, module.view == BufferView.Normals);
            Show(ui.WorldPositionSettings, module.view == BufferView.WorldPosition);
            Show(ui.LocalPositionSettings, module.view == BufferView.LocalPosition);
            ui.NearField.SetEnabled(!module.autoRange);
            ui.FarField.SetEnabled(!module.autoRange);

            var unavailability = module.CameraBuffer != null ? PreviewBuffer.Unavailability : null;
            ui.UnavailableBox.text = unavailability;
            Show(ui.UnavailableBox, unavailability != null);
        }

        private static void Show(VisualElement element, bool shown)
        {
            element.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
