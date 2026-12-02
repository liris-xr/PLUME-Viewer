using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element.Docking
{
    /// <summary>
    /// Shows a <see cref="DockFloat"/>: a window over the docked groups, moved by dragging its tab bar and resized by
    /// dragging its edges, like an undocked editor window. Its tabs are dragged back to dock them.
    /// </summary>
    internal sealed class DockFloatView : VisualElement
    {
        private static readonly Vector2 MinSize = new(160, 100);

        private readonly DockArea _area;
        private readonly DockFloat _float;

        public DockFloatView(DockArea area, DockFloat floating)
        {
            _area = area;
            _float = floating;
            AddToClassList("dock-float");
            ApplyRect(floating.Rect);

            var tabs = new DockTabsView(area, floating.Tabs);
            Add(tabs);

            // The empty part of the tab bar moves the window.
            tabs.TabBar.AddManipulator(new DragRect(this, (rect, delta) => new Rect(rect.position + delta, rect.size), tabs.TabBar));

            // Every edge and corner, like a window of the system; the corners last, above the edges where they meet.
            foreach (var (name, left, top, right, bottom) in new[]
                     {
                         ("left", true, false, false, false), ("right", false, false, true, false),
                         ("top", false, true, false, false), ("bottom", false, false, false, true),
                         ("top-left", true, true, false, false), ("top-right", false, true, true, false),
                         ("bottom-left", true, false, false, true), ("bottom-right", false, false, true, true)
                     })
            {
                var handle = new VisualElement();
                handle.AddToClassList("dock-float__resize");
                handle.AddToClassList("dock-float__resize--" + name);
                handle.AddManipulator(new DragRect(this, (rect, delta) => Resize(rect, delta, left, top, right, bottom),
                    null));
                Add(handle);
            }

            RegisterCallback<PointerDownEvent>(_ => BringToFront(), TrickleDown.TrickleDown);
        }

        private static Rect Resize(Rect rect, Vector2 delta, bool left, bool top, bool right, bool bottom)
        {
            var xMin = left ? Mathf.Min(rect.xMin + delta.x, rect.xMax - MinSize.x) : rect.xMin;
            var yMin = top ? Mathf.Min(rect.yMin + delta.y, rect.yMax - MinSize.y) : rect.yMin;
            var xMax = right ? Mathf.Max(rect.xMax + delta.x, rect.xMin + MinSize.x) : rect.xMax;
            var yMax = bottom ? Mathf.Max(rect.yMax + delta.y, rect.yMin + MinSize.y) : rect.yMax;
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        private void ApplyRect(Rect rect)
        {
            style.left = rect.x;
            style.top = rect.y;
            style.width = rect.width;
            style.height = rect.height;
        }

        // Moves or resizes the window while its target is dragged.
        private sealed class DragRect : PointerManipulator
        {
            private readonly DockFloatView _view;
            private readonly System.Func<Rect, Vector2, Rect> _apply;

            // Only a press on this element itself starts a drag, not on its children (e.g. the tabs of a tab bar).
            private readonly VisualElement _only;
            private Vector2 _start;
            private Rect _startRect;
            private int _pointerId = -1;

            public DragRect(DockFloatView view, System.Func<Rect, Vector2, Rect> apply, VisualElement only)
            {
                _view = view;
                _apply = apply;
                _only = only;
                activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
            }

            protected override void RegisterCallbacksOnTarget()
            {
                target.RegisterCallback<PointerDownEvent>(OnPointerDown);
                target.RegisterCallback<PointerMoveEvent>(OnPointerMove);
                target.RegisterCallback<PointerUpEvent>(OnPointerUp);
            }

            protected override void UnregisterCallbacksFromTarget()
            {
                target.UnregisterCallback<PointerDownEvent>(OnPointerDown);
                target.UnregisterCallback<PointerMoveEvent>(OnPointerMove);
                target.UnregisterCallback<PointerUpEvent>(OnPointerUp);
            }

            private void OnPointerDown(PointerDownEvent evt)
            {
                if (!CanStartManipulation(evt) || _only != null && evt.target != _only)
                    return;

                _pointerId = evt.pointerId;
                _start = evt.position;
                _startRect = _view._float.Rect;
                target.CapturePointer(_pointerId);
                evt.StopPropagation();
            }

            private void OnPointerMove(PointerMoveEvent evt)
            {
                if (evt.pointerId != _pointerId || !target.HasPointerCapture(_pointerId))
                    return;

                var rect = _apply(_startRect, (Vector2)evt.position - _start);

                // At least part of the window stays in the area, to be grabbed again.
                var area = _view._area.contentRect;
                rect.x = Mathf.Clamp(rect.x, area.xMin - rect.width + 60, area.xMax - 60);
                rect.y = Mathf.Clamp(rect.y, area.yMin, area.yMax - 24);

                _view._float.Rect = rect;
                _view.ApplyRect(rect);
                evt.StopPropagation();
            }

            private void OnPointerUp(PointerUpEvent evt)
            {
                if (evt.pointerId != _pointerId)
                    return;

                target.ReleasePointer(_pointerId);
                _pointerId = -1;
                _view._area.LayoutChanged();
                evt.StopPropagation();
            }
        }
    }
}
