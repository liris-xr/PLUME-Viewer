using NUnit.Framework;
using PLUME.Viewer.Gaze;

namespace PLUME.Tests
{
    public class EyeGazeSourceSettingsTests
    {
        [Test]
        public void EditingTheSource_NotifiesEveryModule_OncePerChange()
        {
            var source = new EyeGazeSourceSettings();
            int heatmap = 0, visualizer = 0;
            source.changed += () => heatmap++;
            source.changed += () => visualizer++;

            source.SetPositionAction("XRI Head/Eye Gaze Position");
            source.SetFrame(0, false);
            source.SetFovealAngle(3);
            // A module applying the value it was notified of: no echo, so no loop between the modules.
            source.SetPositionAction("XRI Head/Eye Gaze Position");
            source.SetFrame(0, false);
            source.SetFovealAngle(3);

            Assert.AreEqual(3, heatmap);
            Assert.AreEqual(3, visualizer);
            Assert.AreEqual("XRI Head/Eye Gaze Position", source.PositionAction);
            Assert.AreEqual(0, source.FrameChoice);
            Assert.AreEqual(3, source.FovealAngle);
        }

        [Test]
        public void UnsetSource_LeavesTheFieldsTheirSuggestions()
        {
            var source = new EyeGazeSourceSettings();

            Assert.IsNull(source.XrCamera);
            Assert.IsNull(source.PositionAction);
            Assert.AreEqual(-1, source.FrameChoice);
            Assert.IsFalse(source.HeadPoseAccepted);
            Assert.IsNull(source.FovealAngle);
            Assert.IsNull(source.NSigmas);
        }
    }
}
