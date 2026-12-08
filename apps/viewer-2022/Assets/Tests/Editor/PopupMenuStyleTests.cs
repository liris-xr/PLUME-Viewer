using NUnit.Framework;
using PLUME.UI.Element;

namespace PLUME.Tests
{
    // The widths a menu's USS sets, read as strings.
    public class PopupMenuStyleTests
    {
        [TestCase("200px", 200f)]
        [TestCase("150", 150f)]
        [TestCase("none", float.PositiveInfinity)]
        [TestCase(null, PopupMenuStyle.DefaultMaxWidth)]
        [TestCase("wide", PopupMenuStyle.DefaultMaxWidth)]
        public void MaxWidthIsInPixels_NoneForNoCap_TheDefaultOtherwise(string width, float pixels)
        {
            Assert.That(PopupMenuStyle.Pixels(width), Is.EqualTo(pixels));
        }
    }
}
