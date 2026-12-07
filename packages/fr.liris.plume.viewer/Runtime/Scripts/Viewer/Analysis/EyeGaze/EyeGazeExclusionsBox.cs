using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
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
            // The details unfold under the summary, across the box.
            style.flexWrap = Wrap.Wrap;
            var foldout = new Foldout { text = "Details", value = false };
            foldout.style.width = Length.Percent(100);
            _details.style.whiteSpace = WhiteSpace.Normal;
            foldout.Add(_details);
            Add(foldout);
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
