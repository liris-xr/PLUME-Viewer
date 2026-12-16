using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Lets the user pick an object by clicking it in the preview, highlighting and naming the object under the cursor
    /// meanwhile. Ends after a pick, unless Shift is held to pick several, or with Escape. One session at a time.
    /// </summary>
    public sealed class PreviewPickSession
    {
        private const long HoverIntervalMs = 60;

        private static PreviewPickSession _active;

        /// <summary>A session is picking, which a click in the preview ends rather than selecting.</summary>
        public static bool IsActive => _active != null;

        private readonly VisualElement _preview;
        private readonly ObjectConstraint _constraint;
        private readonly Action<RecordObjectInfo> _picked;
        private readonly bool _multiple;
        private readonly Label _banner;
        private readonly IVisualElementScheduledItem _hoverUpdate;

        private Vector2 _pointer;
        private bool _pointerMoved;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="picked">Called with each object picked, accepted by <paramref name="constraint"/>.</param>
        /// <param name="multiple">Whether several objects can be picked, holding Shift.</param>
        public static void Start(VisualElement preview, ObjectConstraint constraint, Action<RecordObjectInfo> picked,
            bool multiple = false)
        {
            _active?.End();
            _active = new PreviewPickSession(preview, constraint, picked, multiple);
        }

        private PreviewPickSession(VisualElement preview, ObjectConstraint constraint, Action<RecordObjectInfo> picked,
            bool multiple)
        {
            _preview = preview;
            _constraint = constraint;
            _picked = picked;
            _multiple = multiple;

            _banner = new Label { pickingMode = PickingMode.Ignore };
            _banner.styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/picker"));
            _banner.AddToClassList("picker-window__preview-banner");
            SetBanner(null);
            _preview.Add(_banner);

            _preview.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            _preview.RegisterCallback<PointerMoveEvent>(OnPointerMove, TrickleDown.TrickleDown);
            _preview.panel.visualTree.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            _hoverUpdate = _preview.schedule.Execute(UpdateHover).Every(HoverIntervalMs);
        }

        private void End()
        {
            _hoverUpdate.Pause();
            _preview.UnregisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            _preview.UnregisterCallback<PointerMoveEvent>(OnPointerMove, TrickleDown.TrickleDown);
            _preview.panel?.visualTree.UnregisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            _banner.RemoveFromHierarchy();
            PreviewHighlight.Hover.Hide();

            if (_active == this)
                _active = null;
        }

        private RecordObjectInfo PickAt(Vector2 localPosition)
        {
            if (!ReplayObjects.IsAvailable || !ReplayObjects.Catalog.IsBuilt)
                return null;

            var size = _preview.contentRect.size;
            var viewportPoint = new Vector2(localPosition.x / size.x, 1 - localPosition.y / size.y);
            var camera = ReplayObjects.PreviewCamera;
            var picked = ObjectIdRenderer.Pick(camera, viewportPoint, ReplayObjects.DrawnBy(camera));
            return picked != null ? ReplayObjects.Resolve(picked.gameObject, _constraint) : null;
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0)
                return;

            evt.StopPropagation();
            var info = PickAt(evt.localPosition);

            if (info != null)
                _picked(info);

            if (!_multiple || !evt.shiftKey)
                End();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            _pointer = evt.localPosition;
            _pointerMoved = true;
        }

        private void UpdateHover()
        {
            if (!_pointerMoved)
                return;

            _pointerMoved = false;
            var hovered = PickAt(_pointer);
            SetBanner(hovered);
            PreviewHighlight.Hover.Show(_preview, hovered != null ? ReplayObjects.FindGameObject(hovered.Guid) : null);
        }

        private void SetBanner(RecordObjectInfo hovered)
        {
            var target = hovered != null ? $"<b>{hovered.Path}</b>" : "Click an object to select it";
            _banner.text = target + (_multiple ? "   ·   Shift+click to pick several" : "") + "   ·   Esc to cancel";
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Escape)
                return;

            evt.StopPropagation();
            End();
        }
    }
}
