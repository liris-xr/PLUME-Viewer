using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    public class DepthVisualizerPresenter : MonoBehaviour
    {
        public DepthVisualizer module;
        public DepthVisualizerUI ui;

        private void Update()
        {
            module.isEnabled = ui.EnabledToggle.value;
            module.colormap = (DepthColormap)ui.ColormapField.value;
            module.autoRange = ui.AutoRangeToggle.value;
            module.near = ui.NearField.value;
            module.far = ui.FarField.value;
            module.opacity = ui.OpacitySlider.value;
            // The manual range, unused while the range is automatic.
            ui.NearField.SetEnabled(!module.autoRange);
            ui.FarField.SetEnabled(!module.autoRange);

            var unavailability = PreviewDepth.Unavailability;
            ui.UnavailableBox.text = unavailability;
            ui.UnavailableBox.style.display = unavailability != null ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
