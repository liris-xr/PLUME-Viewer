using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Inspector
{
    /// <summary>
    /// The value of an inspector row: vectors and rotations in X/Y/Z columns, colors as a swatch and their hexadecimal
    /// code, other values as text. Its children are made again only when the kind of value changes.
    /// </summary>
    public class InspectorValue : VisualElement
    {
        private enum Kind
        {
            None,
            Text,
            Axes,
            Color
        }

        private Kind _kind;

        public InspectorValue()
        {
            name = "value";
            AddToClassList("inspector__value");
        }

        /// <param name="isMask">Whether an integer value is a layer mask, see <see cref="ComponentProperties.IsMask"/>.</param>
        public void Show(object value, bool isMask)
        {
            var text = ComponentProperties.Format(value, isMask);
            var axes = ComponentProperties.Axes(value);
            var unavailable = value == ComponentProperties.NotRecordedYet;
            tooltip = unavailable ? "Not recorded yet at the current time" : text;
            EnableInClassList("inspector__value--unavailable", unavailable);

            if (axes != null)
            {
                SetKind(Kind.Axes, axes.Length);

                for (var i = 0; i < axes.Length; i++)
                {
                    ((Label)ElementAt(i).ElementAt(0)).text = axes[i].Name;
                    ((Label)ElementAt(i).ElementAt(1)).text = axes[i].Text;
                }
            }
            else if (value is Color or Color32)
            {
                SetKind(Kind.Color, 1);
                var color = value is Color32 color32 ? (Color)color32 : (Color)value;
                // Opaque, like the Unity color field: the alpha is told by the text.
                ElementAt(0).style.backgroundColor = new Color(color.r, color.g, color.b, 1);
                ((Label)ElementAt(1)).text = ComponentProperties.FormatColor(color);
            }
            else
            {
                SetKind(Kind.Text, 1);
                ((Label)ElementAt(0)).text = text;
            }
        }

        /// <summary>Shows that the value could not be read, e.g. a getter unsupported by the replayed pipeline.</summary>
        public void ShowUnavailable(string reason)
        {
            SetKind(Kind.Text, 1);
            ((Label)ElementAt(0)).text = "—";
            tooltip = reason;
            EnableInClassList("inspector__value--unavailable", true);
        }

        private void SetKind(Kind kind, int count)
        {
            if (kind == _kind && (kind != Kind.Axes || childCount == count))
                return;

            _kind = kind;
            Clear();

            switch (kind)
            {
                case Kind.Axes:
                    for (var i = 0; i < count; i++)
                    {
                        var axis = new VisualElement();
                        axis.AddToClassList("inspector__axis");
                        axis.Add(new Label { name = "axis-name" }.AsWritten());
                        axis.Add(new Label { name = "axis-value" }.AsWritten());
                        Add(axis);
                    }

                    break;
                case Kind.Color:
                    var swatch = new VisualElement();
                    swatch.AddToClassList("inspector__swatch");
                    Add(swatch);
                    Add(new Label().AsWritten());
                    break;
                default:
                    Add(new Label().AsWritten());
                    break;
            }
        }
    }
}
