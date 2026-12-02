using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.UI.Element
{
    /// <summary>
    /// Text field showing a placeholder while empty: TextField only has one since Unity 2023.1.
    /// </summary>
    public class SearchFieldElement : TextField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<SearchFieldElement, UxmlTraits>
        {
        }

        [Preserve]
        public new class UxmlTraits : TextField.UxmlTraits
        {
            private readonly UxmlStringAttributeDescription _placeholder = new() { name = "placeholder" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                ((SearchFieldElement)ve).Placeholder = _placeholder.GetValueFromBag(bag, cc);
            }
        }

        public string Placeholder
        {
            get => _placeholder.text;
            set => _placeholder.text = value;
        }

        private readonly Label _placeholder = new() { pickingMode = PickingMode.Ignore };

        public SearchFieldElement()
        {
            AddToClassList("search-field");
            _placeholder.AddToClassList("search-field__placeholder");
            _placeholder.style.position = Position.Absolute;
            _placeholder.style.left = 6;
            _placeholder.style.top = 0;
            _placeholder.style.bottom = 0;
            _placeholder.style.unityTextAlign = TextAnchor.MiddleLeft;
            _placeholder.style.unityFontStyleAndWeight = FontStyle.Italic;
            _placeholder.style.color = new Color(0.47f, 0.47f, 0.47f);
            Add(_placeholder);
        }

        // Also reached by value changes, which notify afterwards.
        public override void SetValueWithoutNotify(string newValue)
        {
            base.SetValueWithoutNotify(newValue);
            _placeholder.style.display = string.IsNullOrEmpty(newValue) ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
#pragma warning restore CS0618
