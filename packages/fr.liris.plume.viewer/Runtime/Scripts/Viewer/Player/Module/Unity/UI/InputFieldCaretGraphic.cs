using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Draws an input field's caret, or its selection, over its text component, as Unity's input fields do. Placed as
    /// a child of the text, with the same rect and pivot, so that the text's coordinates are its own.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class InputFieldCaretGraphic : MaskableGraphic
    {
        public Graphic text;
        public bool isFocused;

        // Indices in the text string.
        public int caretPosition;
        public int selectionAnchorPosition;

        public Color caretColor = new(0.196f, 0.196f, 0.196f, 1f);
        public Color selectionColor = new(0.659f, 0.808f, 1f, 0.753f);
        public int caretWidth = 1;
        public float caretBlinkRate = 0.85f;

        // The input field's whole text: a single-line legacy field only displays the part of it that fits.
        public string fieldText;

        // Record time at which the caret last moved, which restarts its blinking.
        private ulong _blinkStartTime;

        // Start in the field's text of the part a single-line legacy field displays.
        private int _legacyDrawStart;

        public void RestartBlinking(ulong recordTime)
        {
            _blinkStartTime = recordTime;
        }

        protected override void Awake()
        {
            base.Awake();
            raycastTarget = false;
        }

        // The text's layout changes without notice (edits, layout, font loading): redrawn while there is something to
        // draw.
        private void LateUpdate()
        {
            if (isFocused)
                SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();

            if (!isFocused || text == null)
                return;

            var start = Mathf.Min(caretPosition, selectionAnchorPosition);
            var end = Mathf.Max(caretPosition, selectionAnchorPosition);

            switch (text)
            {
                case TMP_Text tmpText:
                    PopulateTmp(vh, tmpText, start, end);
                    break;
                case Text legacyText:
                    PopulateLegacy(vh, legacyText, start, end);
                    break;
            }
        }

        private void PopulateTmp(VertexHelper vh, TMP_Text tmpText, int start, int end)
        {
            if (tmpText.havePropertiesChanged)
                tmpText.ForceMeshUpdate();

            var textInfo = tmpText.textInfo;
            var count = textInfo.characterCount;
            start = GetTmpCharacterIndex(textInfo, start);
            end = GetTmpCharacterIndex(textInfo, end);

            if (count == 0)
            {
                if (!IsCaretShown())
                    return;

                var rect = tmpText.rectTransform.rect;
                var halfHeight = tmpText.fontSize / 2;
                AddQuad(vh, rect.xMin + tmpText.margin.x, rect.center.y - halfHeight, caretWidth, halfHeight * 2,
                    caretColor);
                return;
            }

            if (start == end)
            {
                if (!IsCaretShown())
                    return;

                var index = Mathf.Clamp(start, 0, count - 1);
                var character = textInfo.characterInfo[index];
                var line = textInfo.lineInfo[character.lineNumber];
                var x = start < count ? character.origin : character.xAdvance;
                AddQuad(vh, x, line.descender, caretWidth, line.ascender - line.descender, caretColor);
                return;
            }

            // One rectangle per line of the selection.
            end = Mathf.Min(end, count);
            for (var i = Mathf.Max(start, 0); i < end;)
            {
                var lineNumber = textInfo.characterInfo[i].lineNumber;
                var line = textInfo.lineInfo[lineNumber];
                var left = textInfo.characterInfo[i].origin;
                var right = textInfo.characterInfo[i].xAdvance;

                for (; i < end && textInfo.characterInfo[i].lineNumber == lineNumber; i++)
                    right = Mathf.Max(right, textInfo.characterInfo[i].xAdvance);

                AddQuad(vh, left, line.descender, right - left, line.ascender - line.descender, selectionColor);
            }
        }

        // The first character at or after a string index (rich text tags have no character), the character count past
        // the last one.
        private static int GetTmpCharacterIndex(TMP_TextInfo textInfo, int stringIndex)
        {
            for (var i = 0; i < textInfo.characterCount; i++)
            {
                if (textInfo.characterInfo[i].index >= stringIndex)
                    return i;
            }

            return textInfo.characterCount;
        }

        private void PopulateLegacy(VertexHelper vh, Text legacyText, int start, int end)
        {
            var generator = legacyText.cachedTextGenerator;
            var characters = generator.characters;
            var lines = generator.lines;

            if (characters.Count == 0 || lines.Count == 0)
                return;

            var unitsPerPixel = 1 / legacyText.pixelsPerUnit;

            // Positions in the field's text, made relative to the displayed part.
            var drawStart = GetLegacyDrawStart(legacyText.text ?? "");
            start = Mathf.Clamp(start - drawStart, 0, characters.Count - 1);
            end = Mathf.Clamp(end - drawStart, 0, characters.Count - 1);

            if (start == end)
            {
                if (!IsCaretShown())
                    return;

                var index = start;
                var line = lines[GetLegacyLine(generator, index)];
                AddQuad(vh, characters[index].cursorPos.x * unitsPerPixel, (line.topY - line.height) * unitsPerPixel,
                    caretWidth, line.height * unitsPerPixel, caretColor);
                return;
            }

            for (var i = start; i < end;)
            {
                var lineIndex = GetLegacyLine(generator, i);
                var line = lines[lineIndex];
                var left = characters[i].cursorPos.x;
                var right = left;

                for (; i < end && GetLegacyLine(generator, i) == lineIndex; i++)
                    right = characters[i].cursorPos.x + characters[i].charWidth;

                AddQuad(vh, left * unitsPerPixel, (line.topY - line.height) * unitsPerPixel,
                    (right - left) * unitsPerPixel, line.height * unitsPerPixel, selectionColor);
            }
        }

        // As Unity's caret blink: shown for the first half of each period since the caret last moved.
        private bool IsCaretShown()
        {
            var player = Player.Instance;

            if (caretBlinkRate <= 0 || player == null)
                return true;

            var now = player.GetCurrentPlayTimeInNanoseconds();

            if (now < _blinkStartTime)
                return true;

            var period = 1 / caretBlinkRate;
            var elapsed = (now - _blinkStartTime) / 1e9;
            return elapsed % period < period / 2;
        }

        /// <summary>
        /// Start in the field's text of the part a legacy field displays. A multi-line field displays all of it. A
        /// single-line one displays the part that fits, from a start that Unity only moves to keep the caret in view:
        /// the displayed text is looked for in the field's text, where it starts closest to the previous start, in
        /// reach of the caret. A masked text (e.g. a password) is not found: the previous start is moved just enough to
        /// keep the caret in view.
        /// </summary>
        private int GetLegacyDrawStart(string displayed)
        {
            if (string.IsNullOrEmpty(fieldText) || displayed.Length >= fieldText.Length)
                return _legacyDrawStart = 0;

            var maxStart = fieldText.Length - displayed.Length;
            var minReach = Mathf.Clamp(caretPosition - displayed.Length, 0, maxStart);
            var maxReach = Mathf.Clamp(caretPosition, 0, maxStart);
            var best = -1;

            if (displayed.Length > 0)
            {
                for (var i = fieldText.IndexOf(displayed, StringComparison.Ordinal);
                     i >= 0;
                     i = fieldText.IndexOf(displayed, i + 1, StringComparison.Ordinal))
                {
                    if (i >= minReach && i <= maxReach &&
                        (best < 0 || Mathf.Abs(i - _legacyDrawStart) < Mathf.Abs(best - _legacyDrawStart)))
                        best = i;
                }
            }

            return _legacyDrawStart = best >= 0 ? best : Mathf.Clamp(_legacyDrawStart, minReach, maxReach);
        }

        private static int GetLegacyLine(TextGenerator generator, int characterIndex)
        {
            var lines = generator.lines;
            for (var i = lines.Count - 1; i > 0; i--)
            {
                if (lines[i].startCharIdx <= characterIndex)
                    return i;
            }

            return 0;
        }

        private static void AddQuad(VertexHelper vh, float x, float y, float width, float height, Color32 color)
        {
            var first = vh.currentVertCount;
            vh.AddVert(new Vector3(x, y), color, Vector2.zero);
            vh.AddVert(new Vector3(x, y + height), color, Vector2.zero);
            vh.AddVert(new Vector3(x + width, y + height), color, Vector2.zero);
            vh.AddVert(new Vector3(x + width, y), color, Vector2.zero);
            vh.AddTriangle(first, first + 1, first + 2);
            vh.AddTriangle(first + 2, first + 3, first);
        }
    }
}
