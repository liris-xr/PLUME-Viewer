using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Selects objects in a preview like the Unity scene view. A click selects the object under the pointer at the
    /// root of its hierarchy; clicking the same spot again selects the next object down to the part clicked, then the
    /// objects behind it, before starting over. Ctrl+click toggles an object, Shift+click adds it; dragging selects
    /// the objects seen in a rectangle. The object a click would select is outlined under the pointer.
    /// </summary>
    public sealed class PreviewSelection : Manipulator
    {
        // A press moving less is a click, more a rectangle selection.
        private const float DragDistance = 4;

        // Clicks closer than this to the last one go deeper rather than starting over.
        private const float SameSpotDistance = 4;

        // Objects behind each other looked for under a click.
        private const int MaxDepth = 8;

        private const long HoverIntervalMs = 50;

        private readonly Func<Camera> _camera;
        private int _pointerId = -1;
        private Vector2 _pressPosition;
        private VisualElement _rectangle;

        // Objects a click at the last spot goes through, in order.
        private List<Guid> _cycle = new();
        private Vector2 _lastClick = new(float.NaN, float.NaN);

        private Vector2? _hoverPosition;
        private IVisualElementScheduledItem _hoverUpdate;

        /// <param name="camera">Camera rendering the preview.</param>
        public PreviewSelection(Func<Camera> camera)
        {
            _camera = camera;
        }

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<PointerDownEvent>(OnPointerDown);
            target.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            target.RegisterCallback<PointerUpEvent>(OnPointerUp);
            target.RegisterCallback<PointerLeaveEvent>(OnPointerLeave);
            target.RegisterCallback<PointerCaptureOutEvent>(_ => EndPress());
            _hoverUpdate = target.schedule.Execute(UpdateHover).Every(HoverIntervalMs);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnPointerDown);
            target.UnregisterCallback<PointerMoveEvent>(OnPointerMove);
            target.UnregisterCallback<PointerUpEvent>(OnPointerUp);
            target.UnregisterCallback<PointerLeaveEvent>(OnPointerLeave);
            _hoverUpdate?.Pause();
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != (int)MouseButton.LeftMouse || evt.altKey || _pointerId != -1 ||
                PreviewPickSession.IsActive)
                return;

            _pointerId = evt.pointerId;
            _pressPosition = evt.localPosition;
            target.CapturePointer(_pointerId);
            target.Focus();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (_pointerId == -1)
            {
                // Hovering, no button pressed: outlined at the next update.
                _hoverPosition = evt.pressedButtons == 0 ? evt.localPosition : null;
                return;
            }

            if (_rectangle == null && Vector2.Distance(evt.localPosition, _pressPosition) < DragDistance)
                return;

            if (_rectangle == null)
            {
                _rectangle = new VisualElement { pickingMode = PickingMode.Ignore };
                _rectangle.AddToClassList("preview-selection-rectangle");
                target.Add(_rectangle);
                PreviewHighlight.Preselection.Hide();
            }

            var rect = RectBetween(_pressPosition, evt.localPosition);
            _rectangle.style.left = rect.x;
            _rectangle.style.top = rect.y;
            _rectangle.style.width = rect.width;
            _rectangle.style.height = rect.height;
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != _pointerId)
                return;

            var add = evt.shiftKey || evt.actionKey;

            if (_rectangle != null)
                SelectInRectangle(RectBetween(_pressPosition, evt.localPosition), add);
            else
                Click(evt.localPosition, evt.actionKey, evt.shiftKey);

            target.ReleasePointer(_pointerId);
            EndPress();
        }

        private void OnPointerLeave(PointerLeaveEvent evt)
        {
            _hoverPosition = null;
            PreviewHighlight.Preselection.Hide();
        }

        private void EndPress()
        {
            _pointerId = -1;
            _rectangle?.RemoveFromHierarchy();
            _rectangle = null;
        }

        private void Click(Vector2 position, bool toggle, bool add)
        {
            var sameSpot = Vector2.Distance(position, _lastClick) <= SameSpotDistance;
            _lastClick = position;

            if (!sameSpot)
                _cycle = ObjectsAt(position);

            if (_cycle.Count == 0)
            {
                if (!toggle && !add)
                    ViewerSelection.Select(Guid.Empty);
                return;
            }

            // The next object after the one selected last, the first one otherwise.
            var next = sameSpot ? _cycle[(_cycle.IndexOf(ViewerSelection.GameObject) + 1) % _cycle.Count] : _cycle[0];

            if (toggle)
                ViewerSelection.Toggle(next);
            else if (add)
                ViewerSelection.Add(new[] { next });
            else
                ViewerSelection.Select(next);
        }

        // For each object under the point, front to back: the recorded GameObjects from the root of its hierarchy
        // down to it.
        private List<Guid> ObjectsAt(Vector2 position)
        {
            if (!ReplayObjects.IsAvailable || !ReplayObjects.Catalog.IsBuilt)
                return new List<Guid>();

            return ObjectIdRenderer.PickAll(_camera(), ToViewport(position), ReplayObjects.Renderers, MaxDepth)
                .SelectMany(r => ReplayObjects.RecordedPath(r.gameObject))
                .Select(info => info.Guid)
                .Distinct()
                .ToList();
        }

        // The objects seen in the rectangle, each at the root of its hierarchy like a first click.
        private void SelectInRectangle(Rect rect, bool add)
        {
            if (!ReplayObjects.IsAvailable || !ReplayObjects.Catalog.IsBuilt || rect.width < 1 || rect.height < 1)
                return;

            var min = ToViewport(new Vector2(rect.xMin, rect.yMax));
            var max = ToViewport(new Vector2(rect.xMax, rect.yMin));
            var objects = ObjectIdRenderer.PickRect(_camera(), Rect.MinMaxRect(min.x, min.y, max.x, max.y),
                    ReplayObjects.Renderers)
                .Select(r => ReplayObjects.RecordedPath(r.gameObject).FirstOrDefault())
                .Where(info => info != null)
                .Select(info => info.Guid)
                .Distinct()
                .ToList();

            if (add)
                ViewerSelection.Add(objects);
            else
                ViewerSelection.Select(objects);
        }

        private void UpdateHover()
        {
            if (_hoverPosition is not { } position || _pointerId != -1 || PreviewPickSession.IsActive ||
                !ReplayObjects.IsAvailable || !ReplayObjects.Catalog.IsBuilt)
                return;

            _hoverPosition = null;
            var renderer = ObjectIdRenderer.Pick(_camera(), ToViewport(position), ReplayObjects.Renderers);
            var info = renderer != null ? ReplayObjects.RecordedPath(renderer.gameObject).FirstOrDefault() : null;

            if (info == null)
                PreviewHighlight.Preselection.Hide();
            else
                PreviewHighlight.Preselection.Show(target, () => ReplayObjects.FindGameObject(info.Guid));
        }

        // The render fills the target, y down; the viewport's y is up.
        private Vector2 ToViewport(Vector2 local)
        {
            var size = target.contentRect.size;
            return new Vector2(local.x / size.x, 1 - local.y / size.y);
        }

        private static Rect RectBetween(Vector2 a, Vector2 b)
        {
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }
    }
}
