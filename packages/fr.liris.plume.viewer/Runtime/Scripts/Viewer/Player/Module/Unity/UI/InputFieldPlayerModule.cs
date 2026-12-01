using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Replays the caret and selection of input fields (InputField and TMP_InputField). The input fields themselves
    /// are not created: their logic would edit the replayed text and create their own caret objects. Their text and
    /// placeholder are replayed by the text and graphic modules.
    /// </summary>
    public class InputFieldPlayerModule : PlayerModule
    {
        private readonly Dictionary<string, InputFieldCaretGraphic> _carets = new();

        // The carets are destroyed with the replayed texts they are children of.
        public override void Reset()
        {
            _carets.Clear();
        }

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case InputFieldDestroy inputFieldDestroy:
                {
                    if (_carets.Remove(inputFieldDestroy.Component.Guid, out var caret) && caret != null)
                        Destroy(caret.gameObject);
                    break;
                }
                case InputFieldUpdate inputFieldUpdate:
                {
                    var caret = GetOrCreateCaret(ctx, inputFieldUpdate);

                    if (caret == null)
                        break;

                    if (inputFieldUpdate.HasText)
                        caret.fieldText = inputFieldUpdate.Text;

                    if (inputFieldUpdate.HasIsFocused)
                        caret.isFocused = inputFieldUpdate.IsFocused;

                    if (inputFieldUpdate.HasCaretPosition)
                        caret.caretPosition = inputFieldUpdate.CaretPosition;

                    if (inputFieldUpdate.HasSelectionAnchorPosition)
                        caret.selectionAnchorPosition = inputFieldUpdate.SelectionAnchorPosition;

                    if (inputFieldUpdate.CaretColor != null)
                        caret.caretColor = inputFieldUpdate.CaretColor.ToEngineType();

                    if (inputFieldUpdate.SelectionColor != null)
                        caret.selectionColor = inputFieldUpdate.SelectionColor.ToEngineType();

                    if (inputFieldUpdate.HasCaretWidth)
                        caret.caretWidth = inputFieldUpdate.CaretWidth;

                    if (inputFieldUpdate.HasCaretBlinkRate)
                        caret.caretBlinkRate = inputFieldUpdate.CaretBlinkRate;

                    // As in Unity, the caret is shown again whenever it moves or the field gets focus.
                    if (inputFieldUpdate.HasCaretPosition || inputFieldUpdate.HasSelectionAnchorPosition ||
                        inputFieldUpdate is { HasIsFocused: true, IsFocused: true })
                        caret.RestartBlinking(rawSample.Timestamp);

                    caret.SetVerticesDirty();
                    break;
                }
            }
        }

        // The text component is only sent when it changes.
        private InputFieldCaretGraphic GetOrCreateCaret(PlayerContext ctx, InputFieldUpdate update)
        {
            _carets.TryGetValue(update.Component.Guid, out var caret);

            var text = update.TextComponent == null
                ? caret == null ? null : caret.text
                : ctx.GetOrCreateComponentByIdentifier<Graphic>(update.TextComponent);

            if (text == null)
                return caret;

            if (caret == null)
            {
                var go = new GameObject("Input Field Caret", typeof(RectTransform));
                caret = go.AddComponent<InputFieldCaretGraphic>();
                _carets[update.Component.Guid] = caret;
            }

            caret.text = text;
            return caret;
        }

        // Parents each caret under its field's caret object, before the text so that the selection is drawn under it,
        // or under the text until the field creates it. Done once the frame is played, when the siblings are in their
        // recorded order.
        public override void OnFramePlayed(PlayerContext ctx)
        {
            foreach (var caret in _carets.Values)
            {
                if (caret == null || caret.text == null)
                    continue;

                var host = FindUnityCaret(caret.text) ?? caret.text.rectTransform;

                if (caret.transform.parent == host)
                    continue;

                var rectTransform = (RectTransform)caret.transform;
                rectTransform.SetParent(host, false);
                rectTransform.anchorMin = Vector2.zero;
                rectTransform.anchorMax = Vector2.one;
                rectTransform.offsetMin = Vector2.zero;
                rectTransform.offsetMax = Vector2.zero;
                rectTransform.pivot = host.pivot;
            }
        }

        // The caret object of InputField and TMP_InputField: the text's closest previous sibling with a canvas renderer
        // but no graphic (its graphic, when it has one, is not replayed).
        private static RectTransform FindUnityCaret(Graphic text)
        {
            var parent = text.transform.parent;

            if (parent == null)
                return null;

            for (var i = text.transform.GetSiblingIndex() - 1; i >= 0; i--)
            {
                var sibling = parent.GetChild(i);

                if (sibling is RectTransform rectTransform && sibling.GetComponent<CanvasRenderer>() != null &&
                    sibling.GetComponent<Graphic>() == null)
                    return rectTransform;
            }

            return null;
        }
    }
}
