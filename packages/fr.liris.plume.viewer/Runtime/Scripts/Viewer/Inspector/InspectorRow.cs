using System;
using PLUME.UI.Element;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Inspector
{
    /// <summary>
    /// A row of the inspector: its name and value on one line, or, for a composite value, child rows like the Unity
    /// inspector's, see <see cref="ComponentProperties.Parts"/>: always shown under the name for bounds, in a foldout
    /// collapsed by default for matrices, lists and nested messages.
    /// </summary>
    public class InspectorRow : VisualElement
    {
        private enum Layout
        {
            None,
            Line,
            Group,
            Foldout
        }

        private readonly string _tooltip;
        private readonly Action<InspectorRow, VisualElement> _setUp;
        private Layout _layout;
        private InspectorValue _value;
        private Foldout _foldout;
        private VisualElement _children;

        /// <param name="setUp">Called on this row and each child row made, with the element the pointer is over
        /// when over the row only, e.g. for its context menu.</param>
        public InspectorRow(string label, string memberPath, string tooltip, Action<InspectorRow, VisualElement> setUp)
        {
            _tooltip = tooltip;
            _setUp = setUp;
            Label = label;
            MemberPath = memberPath;
            AddToClassList("inspector__entry");
        }

        public string Label { get; }

        /// <summary>Path of the value from its component, e.g. "localBounds.center".</summary>
        public string MemberPath { get; }

        /// <summary>The value shown last, which copies take.</summary>
        public object Value { get; private set; }

        public void Show(object value, bool isMask)
        {
            Value = value;
            var parts = ComponentProperties.Parts(value);

            if (parts == null)
            {
                SetLayout(Layout.Line);
                _value.Show(value, isMask);
                return;
            }

            var (summary, folded, items) = parts.Value;
            SetLayout(folded ? Layout.Foldout : Layout.Group);

            if (folded)
            {
                _foldout.text = $"{Label}  {summary}";
                _foldout.tooltip = ComponentProperties.Format(value);
            }

            // The parts of a value are the same from one refresh to the next, unless e.g. a list grows.
            if (_children.childCount != items.Length)
            {
                _children.Clear();

                foreach (var (label, key, _) in items)
                {
                    var path = key.StartsWith("[") ? MemberPath + key : $"{MemberPath}.{key}";
                    _children.Add(new InspectorRow(label, path, $"{label} ({path})", _setUp));
                }
            }

            for (var i = 0; i < items.Length; i++)
                ((InspectorRow)_children.ElementAt(i)).Show(items[i].Value, false);
        }

        /// <summary>Shows that the value could not be read, e.g. a getter unsupported by the replayed pipeline.</summary>
        public void ShowUnavailable(string reason)
        {
            Value = null;
            SetLayout(Layout.Line);
            _value.ShowUnavailable(reason);
        }

        private void SetLayout(Layout layout)
        {
            if (layout == _layout)
                return;

            _layout = layout;
            Clear();
            _value = null;
            _foldout = null;
            _children = new VisualElement();
            _children.AddToClassList("inspector__children");

            if (layout == Layout.Foldout)
            {
                _foldout = new Foldout { value = false, text = Label };
                _foldout.Q<Label>(className: Toggle.textUssClassName).AsWritten();
                _foldout.AddToClassList("inspector__composite");
                _foldout.Add(_children);
                Add(_foldout);
                _setUp(this, _foldout.Q<Toggle>());
                return;
            }

            var line = new VisualElement();
            line.AddToClassList("inspector__property");
            line.Add(new Label(Label) { name = "name", tooltip = _tooltip }.AsWritten());
            _value = new InspectorValue();
            line.Add(_value);
            Add(line);

            if (layout == Layout.Group)
                Add(_children);

            _setUp(this, line);
        }
    }
}
