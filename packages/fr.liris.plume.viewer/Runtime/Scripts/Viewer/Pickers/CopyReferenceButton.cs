using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Small chain link button copying the reference of a recorded object, to be pasted in a picker field (Ctrl+V).
    /// </summary>
    public class CopyReferenceButton : Button
    {
        /// <param name="description">What is referenced, e.g. "GameObject" or "Camera".</param>
        public CopyReferenceButton(Guid reference, string description)
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/object_picker"));
            AddToClassList("copy-reference-button");
            tooltip = $"Copy {description} reference";
            clicked += () => GUIUtility.systemCopyBuffer = GuidList.Format(new[] { reference });
        }
    }
}
