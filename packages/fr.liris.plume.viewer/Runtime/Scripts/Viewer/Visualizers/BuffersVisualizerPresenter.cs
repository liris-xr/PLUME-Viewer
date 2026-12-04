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
            module.colormap = (DepthColormap)ui.ColormapField.value;
            module.autoRange = ui.AutoRangeToggle.value;
            module.near = ui.NearField.value;
            module.far = ui.FarField.value;
            module.opacity = ui.OpacitySlider.value;
            // Only the settings of the view shown; the manual range, unused while the range is automatic.
            ui.DepthSettings.style.display = module.view == BufferView.Depth ? DisplayStyle.Flex : DisplayStyle.None;
            ui.NearField.SetEnabled(!module.autoRange);
            ui.FarField.SetEnabled(!module.autoRange);

            var unavailability = module.ReadsCameraBuffers ? PreviewDepth.Unavailability : null;
            ui.UnavailableBox.text = unavailability;
            ui.UnavailableBox.style.display = unavailability != null ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
