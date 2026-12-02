using System;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Moves the camera of a preview like the Unity scene view: dragging with the right button looks around, flying
    /// with WASD/QE meanwhile (Shift faster, the wheel changes the speed); the middle button pans; Alt with the left
    /// button orbits, with the right button zooms; the wheel zooms; F frames the selection. The recorded main camera
    /// does not move: navigating switches to the free camera, from where the main camera is.
    /// </summary>
    public sealed class PreviewNavigation : Manipulator
    {
        private enum Mode
        {
            None,
            Fly,
            Pan,
            Orbit,
            Zoom
        }

        // Zoom per pixel of a drag with Alt and the right button, in wheel steps.
        private const float DragZoomPerPixel = 0.02f;

        private readonly PreviewCameraRig _rig;
        private readonly Action _switchToFreeCamera;
        private Mode _mode;
        private int _pointerId = -1;
        private int _button;

        /// <param name="switchToFreeCamera">Shows the free camera instead of the main camera, from the same view.
        /// </param>
        public PreviewNavigation(PreviewCameraRig rig, Action switchToFreeCamera)
        {
            _rig = rig;
            _switchToFreeCamera = switchToFreeCamera;
        }

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<PointerDownEvent>(OnPointerDown);
            target.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            target.RegisterCallback<PointerUpEvent>(OnPointerUp);
            target.RegisterCallback<PointerCaptureOutEvent>(_ => End());
            target.RegisterCallback<WheelEvent>(OnWheel);
            target.RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnPointerDown);
            target.UnregisterCallback<PointerMoveEvent>(OnPointerMove);
            target.UnregisterCallback<PointerUpEvent>(OnPointerUp);
            target.UnregisterCallback<WheelEvent>(OnWheel);
            target.UnregisterCallback<KeyDownEvent>(OnKeyDown);
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (_mode != Mode.None || PreviewPickSession.IsActive)
                return;

            _mode = (MouseButton)evt.button switch
            {
                MouseButton.RightMouse => evt.altKey ? Mode.Zoom : Mode.Fly,
                MouseButton.MiddleMouse => Mode.Pan,
                MouseButton.LeftMouse when evt.altKey => Mode.Orbit,
                _ => Mode.None
            };

            if (_mode == Mode.None)
                return;

            EnsureMovable();
            _button = evt.button;
            _pointerId = evt.pointerId;
            target.CapturePointer(_pointerId);
            target.Focus();
            SetFlying(_mode == Mode.Fly);
            // Not a click selecting an object.
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (_mode == Mode.None || evt.pointerId != _pointerId)
                return;

            var delta = (Vector2)evt.deltaPosition;
            var height = target.contentRect.height;
            var camera = _rig.Current;

            switch (_mode)
            {
                case Mode.Fly when camera is FreeCamera free:
                    free.Look(delta);
                    break;
                case Mode.Orbit when camera is FreeCamera free:
                    free.Orbit(delta);
                    break;
                case Mode.Pan or Mode.Fly or Mode.Orbit:
                    Pan(delta, height);
                    break;
                case Mode.Zoom:
                    Zoom((delta.x - delta.y) * DragZoomPerPixel);
                    break;
            }

            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (_mode == Mode.None || evt.pointerId != _pointerId || evt.button != _button)
                return;

            evt.StopPropagation();
            target.ReleasePointer(_pointerId);
            End();
        }

        private void End()
        {
            _mode = Mode.None;
            _pointerId = -1;
            SetFlying(false);
        }

        private void OnWheel(WheelEvent evt)
        {
            // Down is positive, zooming out.
            var steps = -Mathf.Sign(evt.delta.y);

            if (_mode == Mode.Fly && _rig.Current is FreeCamera flying)
            {
                flying.ChangeFlySpeed(steps);
            }
            else
            {
                EnsureMovable();
                Zoom(steps);
            }

            evt.StopPropagation();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.F || evt.actionKey || !TryGetSelectionBounds(out var bounds))
                return;

            EnsureMovable();

            if (_rig.Current is FreeCamera free)
                free.Frame(bounds);
            else if (_rig.Current is TopViewCamera topView)
                topView.Frame(bounds);

            evt.StopPropagation();
        }

        private void EnsureMovable()
        {
            if (_rig.Current is MainCamera)
                _switchToFreeCamera();
        }

        private void Pan(Vector2 delta, float height)
        {
            if (_rig.Current is FreeCamera free)
                free.Pan(delta, height);
            else if (_rig.Current is TopViewCamera topView)
                topView.Pan(delta, height);
        }

        private void Zoom(float steps)
        {
            if (_rig.Current is FreeCamera free)
                free.Dolly(steps);
            else if (_rig.Current is TopViewCamera topView)
                topView.Zoom(steps);
        }

        private void SetFlying(bool flying)
        {
            _rig.Free.Flying = flying && _rig.Current == _rig.Free;
            _rig.TopView.Flying = flying && _rig.Current == _rig.TopView;
        }

        // Bounds of the renderers of the selected objects, or a box around those without, like the scene view.
        private static bool TryGetSelectionBounds(out Bounds bounds)
        {
            var objects = ViewerSelection.Objects.Select(ReplayObjects.FindGameObject).Where(go => go != null);
            var boxes = objects.SelectMany(go =>
            {
                var renderers = go.GetComponentsInChildren<Renderer>();
                return renderers.Length > 0
                    ? renderers.Select(r => r.bounds)
                    : new[] { new Bounds(go.transform.position, Vector3.one) };
            }).ToList();

            bounds = boxes.FirstOrDefault();

            foreach (var box in boxes)
                bounds.Encapsulate(box);

            return boxes.Count > 0;
        }
    }
}
