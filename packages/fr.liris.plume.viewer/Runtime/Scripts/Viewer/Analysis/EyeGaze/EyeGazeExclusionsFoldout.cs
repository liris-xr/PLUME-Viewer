using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// How much of the gaze is used, in one line, unfolding to why the rest is left out, by reason and by span: alike
    /// in the gaze frame field and in the results.
    /// </summary>
    public class EyeGazeExclusionsFoldout : Foldout
    {
        private readonly Label _details = new();

        public EyeGazeExclusionsFoldout()
        {
            value = false;
            style.color = EyeGazeFrameField.WarningColor;
            _details.style.whiteSpace = WhiteSpace.Normal;
            Add(_details);
            Show(null);
        }

        /// <summary>Shows the gaze <paramref name="tally"/> leaves out, or nothing when it leaves none out.</summary>
        public void Show(EyeGazeSourceTally tally)
        {
            var summary = tally?.Summarize();
            text = summary;
            _details.text = summary == null ? "" : string.Join("\n", tally.DescribeExclusionsByLine());
            style.display = summary == null ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
