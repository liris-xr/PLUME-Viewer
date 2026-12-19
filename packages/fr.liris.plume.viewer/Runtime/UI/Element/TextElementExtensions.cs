using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    public static class TextElementExtensions
    {
        /// <summary>
        /// Shows the text as written, for names, values and paths from the record or the user: "\r" in a path
        /// "\rework" is no carriage return, nor "&lt;b&gt;" in a name a bold tag.
        /// </summary>
        public static T AsWritten<T>(this T element) where T : TextElement
        {
            element.parseEscapeSequences = false;
            element.enableRichText = false;
            return element;
        }
    }
}
