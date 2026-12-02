using NUnit.Framework;
using PLUME.UI.Element;
using PLUME.Viewer;

namespace PLUME.Tests
{
    public class PlaybackControlsTests
    {
        private const ulong Second = 1_000_000_000;

        [TestCase("29", 29 * Second)]
        [TestCase("29.9", 29_900_000_000UL)]
        [TestCase("1:05.2", 65_200_000_000UL)]
        [TestCase("01:05.", 65 * Second)]
        [TestCase("00:01:05.200", 65_200_000_000UL)]
        [TestCase("2:00:00", 7200 * Second)]
        [TestCase("75", 75 * Second)]
        [TestCase(" 0:00.001 ", 1_000_000UL)]
        public void TryParse_ReadsTimes(string text, ulong expected)
        {
            Assert.IsTrue(TimeFieldElement.TryParse(text, out var time));
            Assert.AreEqual(expected, time);
        }

        [TestCase("")]
        [TestCase("abc")]
        [TestCase("1:75")]
        [TestCase("1:60:00")]
        [TestCase("-5")]
        [TestCase("1:2:3:4")]
        [TestCase("1::05")]
        public void TryParse_RefusesNonTimes(string text)
        {
            Assert.IsFalse(TimeFieldElement.TryParse(text, out _));
        }

        [Test]
        public void Format_ShowsHoursOnlyWhenAsked()
        {
            Assert.AreEqual("00:29.080", TimeFieldElement.Format(29_080_000_000, false));
            Assert.AreEqual("72:05.000", TimeFieldElement.Format(4325 * Second, false));
            Assert.AreEqual("1:12:05.000", TimeFieldElement.Format(4325 * Second, true));
        }

        [Test]
        public void Format_IsReadBack()
        {
            const ulong time = 4325_123_000_000;
            Assert.IsTrue(TimeFieldElement.TryParse(TimeFieldElement.Format(time, true), out var parsed));
            Assert.AreEqual(time, parsed);
        }

        [TestCase(1f, 1, 1.5f)]
        [TestCase(1f, -1, 0.75f)]
        [TestCase(1.2f, 1, 1.5f)]
        [TestCase(1.2f, -1, 1f)]
        [TestCase(4f, 1, 4f)]
        [TestCase(0.1f, -1, 0.1f)]
        [TestCase(5f, -1, 4f)]
        public void StepSpeed_GoesToTheNextPreset(float speed, int direction, float expected)
        {
            Assert.AreEqual(expected, MainWindowPresenter.StepSpeed(speed, direction));
        }
    }
}
