using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// How much of the gaze is usable, in an Info box, unfolding to why the rest is left out, by reason and by span:
    /// alike in the gaze frame field and in the results.
    /// </summary>
    public class EyeGazeExclusionsBox : HelpBox
    {
        private readonly Label _details = new();

        public EyeGazeExclusionsBox() : base("", HelpBoxMessageType.Info)
        {
            // The details unfold under the summary, aligned with it: not indented by the foldouts around the box,
            // whose depth would push the toggle out of it.
            var summary = this.Q<Label>(className: labelUssClassName);
            var column = new VisualElement { style = { flexGrow = 1, flexShrink = 1 } };
            Insert(IndexOf(summary), column);
            column.Add(summary);
            var foldout = new Foldout { text = "Details", value = false };
            foldout.Q(className: Foldout.toggleUssClassName).style.marginLeft = 0;
            foldout.contentContainer.style.marginLeft = 0;
            _details.style.whiteSpace = WhiteSpace.Normal;
            foldout.Add(_details);
            column.Add(foldout);
            Show(null);
        }

        /// <summary>Shows the gaze <paramref name="tally"/> leaves out, or nothing when it leaves none out.</summary>
        public void Show(EyeGazeSourceTally tally)
        {
            var summary = tally?.Summarize();
            text = summary ?? "";
            _details.text = summary == null ? "" : string.Join("\n", tally.DescribeExclusionsByLine());
            style.display = summary == null ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
