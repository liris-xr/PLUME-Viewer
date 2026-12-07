using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>
    /// A window over the panel, moved by its title bar, that leaves the rest of the panel usable, unlike a dialog: no
    /// backdrop. Closing it only hides it, keeping its content as it was.
    /// </summary>
    public sealed class FloatingWindow : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/floating_window";

        // Part of the title bar kept inside the parent, to grab the window again.
        private const float KeptInside = 60;

        private bool _placed;

        public FloatingWindow(string title, VisualElement content)
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("floating-window");

            var header = new VisualElement();
            header.AddToClassList("floating-window__header");
            header.Add(new Label(title));
            var close = new Button(RemoveFromHierarchy) { text = "✕", tooltip = "Close" };
            close.AddToClassList("floating-window__close");
            header.Add(close);
            header.AddManipulator(new Mover(this));
            Add(header);

            var scroll = new ScrollView();
            scroll.AddToClassList("floating-window__content");
            scroll.Add(content);
            Add(scroll);

            RegisterCallback<PointerDownEvent>(_ => BringToFront(), TrickleDown.TrickleDown);
        }

        /// <summary>Shows the window in <paramref name="parent"/>, where it was last, else centred near the top; or
        /// brings it forward if open.</summary>
        public void Show(VisualElement parent)
        {
            if (this.parent != parent)
                parent.Add(this);

            BringToFront();

            if (_placed)
                return;

            _placed = true;
            style.top = 80;
            RegisterCallback<GeometryChangedEvent>(CenterOnce);
        }

        // Once its width is known.
        private void CenterOnce(GeometryChangedEvent evt)
        {
            UnregisterCallback<GeometryChangedEvent>(CenterOnce);
            style.left = Mathf.Max(0, (parent.layout.width - evt.newRect.width) / 2);
        }

        private sealed class Mover : PointerManipulator
        {
            private readonly FloatingWindow _window;
            private Vector2 _start;
            private Vector2 _startPosition;
            private int _pointerId = -1;

            public Mover(FloatingWindow window)
            {
                _window = window;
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

            // Not from the close button.
            private void OnPointerDown(PointerDownEvent evt)
            {
                if (!CanStartManipulation(evt) || evt.target is Button)
                    return;

                _pointerId = evt.pointerId;
                _start = evt.position;
                _startPosition = _window.layout.position;
                target.CapturePointer(_pointerId);
                evt.StopPropagation();
            }

            private void OnPointerMove(PointerMoveEvent evt)
            {
                if (evt.pointerId != _pointerId || !target.HasPointerCapture(_pointerId))
                    return;

                var area = _window.parent.layout;
                var position = _startPosition + (Vector2)evt.position - _start;
                _window.style.left = Mathf.Clamp(position.x, KeptInside - _window.layout.width, area.width - KeptInside);
                _window.style.top = Mathf.Clamp(position.y, 0, area.height - target.layout.height);
                evt.StopPropagation();
            }

            private void OnPointerUp(PointerUpEvent evt)
            {
                if (evt.pointerId != _pointerId)
                    return;

                target.ReleasePointer(_pointerId);
                _pointerId = -1;
                evt.StopPropagation();
            }
        }
    }
}
