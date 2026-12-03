using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PLUME.Viewer
{
    /// <summary>
    /// Camera moved like the Unity scene view's, by its preview (see <see cref="PreviewNavigation"/>): it looks around,
    /// flies with WASD/QE while <see cref="Flying"/>, pans, orbits and zooms around a pivot in front of it.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class FreeCamera : PreviewCamera
    {
        private Camera _camera;

        /// <summary>
        /// Rotation speed when using the mouse.
        /// </summary>
        public float lookSpeedMouse = 4.0f;

        /// <summary>
        /// Movement speed.
        /// </summary>
        public float moveSpeed = 10.0f;

        /// <summary>
        /// Value added to the speed when incrementing.
        /// </summary>
        public float moveSpeedIncrement = 2.5f;

        // Degrees per pixel per unit of lookSpeedMouse: 0.2 degree per pixel by default, like the scene view.
        private const float LookDegreesPerPixel = 0.05f;
        private const float ShiftSpeedFactor = 3f;
        private const float MinPivotDistance = 0.1f;

        /// <summary>Moves with WASD/QE (and the arrows, PageUp/PageDown), e.g. while the right button is held.
        /// </summary>
        public bool Flying { get; set; }

        // Distance to the point orbited around and zoomed to, in front of the camera.
        private float _pivotDistance = 5f;

        private InputAction _moveAction;
        private InputAction _speedAction;
        private InputAction _yMoveAction;

        private Vector3 Pivot => transform.position + transform.forward * _pivotDistance;

        private InputActionMap _inputs;

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            RegisterInputs();
        }

        private void OnEnable()
        {
            _inputs.Enable();
        }

        private void OnDisable()
        {
            _inputs.Disable();
        }

        private void OnDestroy()
        {
            _inputs.Dispose();
        }

        private void RegisterInputs()
        {
            var map = _inputs = new InputActionMap("Free Camera");
            _moveAction = map.AddAction("move");
            _speedAction = map.AddAction("speed");
            _yMoveAction = map.AddAction("yMove");

            _moveAction.AddCompositeBinding("Dpad")
                .With("Up", "<Keyboard>/w")
                .With("Up", "<Keyboard>/upArrow")
                .With("Down", "<Keyboard>/s")
                .With("Down", "<Keyboard>/downArrow")
                .With("Left", "<Keyboard>/a")
                .With("Left", "<Keyboard>/leftArrow")
                .With("Right", "<Keyboard>/d")
                .With("Right", "<Keyboard>/rightArrow");
            _speedAction.AddCompositeBinding("Dpad")
                .With("Up", "<Keyboard>/home")
                .With("Down", "<Keyboard>/end");
            _yMoveAction.AddCompositeBinding("Dpad")
                .With("Up", "<Keyboard>/pageUp")
                .With("Down", "<Keyboard>/pageDown")
                .With("Up", "<Keyboard>/e")
                .With("Down", "<Keyboard>/q");
        }

        private void Update()
        {
            if (!Flying)
                return;

            var speedChange = _speedAction.ReadValue<Vector2>().y;

            if (speedChange != 0)
                moveSpeed = Mathf.Max(moveSpeedIncrement, moveSpeed + speedChange * moveSpeedIncrement);

            var move = _moveAction.ReadValue<Vector2>();
            var vertical = _yMoveAction.ReadValue<Vector2>().y;
            var speed = Time.unscaledDeltaTime * moveSpeed *
                        (Keyboard.current?.shiftKey.isPressed == true ? ShiftSpeedFactor : 1);
            var t = transform;
            t.position += (t.forward * move.y + t.right * move.x + Vector3.up * vertical) * speed;
        }

        /// <param name="delta">Pointer movement, in pixels, y down.</param>
        public void Look(Vector2 delta)
        {
            Rotate(delta);
        }

        /// <summary>Turns around the pivot, keeping looking at it.</summary>
        public void Orbit(Vector2 delta)
        {
            var pivot = Pivot;
            Rotate(delta);
            transform.position = pivot - transform.forward * _pivotDistance;
        }

        /// <summary>Moves sideways so that the scene under the pointer follows it.</summary>
        /// <param name="viewHeight">Height of the preview, in the pixels of <paramref name="delta"/>.</param>
        public void Pan(Vector2 delta, float viewHeight)
        {
            var worldPerPixel = 2 * _pivotDistance * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) /
                                Mathf.Max(1, viewHeight);
            var t = transform;
            t.position += (-t.right * delta.x + t.up * delta.y) * worldPerPixel;
        }

        /// <summary>Moves toward the pivot, in steps proportional to its distance.</summary>
        /// <param name="amount">Positive to move forward, e.g. a wheel step.</param>
        public void Dolly(float amount)
        {
            var step = Mathf.Max(MinPivotDistance, _pivotDistance) * 0.15f * amount;
            transform.position += transform.forward * step;
            _pivotDistance = Mathf.Max(MinPivotDistance, _pivotDistance - step);
        }

        /// <param name="amount">Positive to fly faster, e.g. a wheel step while flying.</param>
        public void ChangeFlySpeed(float amount)
        {
            moveSpeed = Mathf.Clamp(moveSpeed * Mathf.Pow(1.25f, amount), 0.1f, 1000f);
        }

        /// <summary>Looks at <paramref name="bounds"/> from where they fill the view, keeping the direction.</summary>
        public void Frame(Bounds bounds)
        {
            var radius = Mathf.Max(bounds.extents.magnitude, 0.1f);
            _pivotDistance = radius / Mathf.Sin(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            transform.position = bounds.center - transform.forward * _pivotDistance;
        }

        // Yaw around the world up, pitch clamped short of vertical.
        private void Rotate(Vector2 delta)
        {
            var angles = transform.eulerAngles;
            var pitch = angles.x > 180 ? angles.x - 360 : angles.x;
            pitch = Mathf.Clamp(pitch + delta.y * lookSpeedMouse * LookDegreesPerPixel, -89f, 89f);
            var yaw = angles.y + delta.x * lookSpeedMouse * LookDegreesPerPixel;
            transform.rotation = Quaternion.Euler(pitch, yaw, 0);
        }

        public override Camera GetCamera()
        {
            if (_camera == null)
                _camera = GetComponent<Camera>();
            
            return _camera;
        }

        public override void SetEnabled(bool enabled)
        {
            var cam = GetCamera();

            if (cam != null)
            {
                cam.targetTexture = enabled ? PreviewRenderTexture : null;
                cam.enabled = enabled;
            }
        }

        public override PreviewCameraType GetCameraType()
        {
            return PreviewCameraType.Free;
        }

        public override void ResetView()
        {
            var player = Player.Player.Instance;
            // Explicit null comparisons: ?. would bypass the operator that reports a destroyed object as null.
            var previewCamera = player == null ? null : player.GetMainCamera();
            var cam = previewCamera == null ? null : previewCamera.GetCamera();

            if (cam == null)
            {
                transform.position = new Vector3(-2.24f, 1.84f, 0.58f);
                transform.rotation = Quaternion.Euler(25f, -140f, 0f);
            }
            else
            {
                var t = transform;
                var camTransform = cam.transform;
                t.position = camTransform.position;
                var eulerAngles = camTransform.rotation.eulerAngles;
                eulerAngles.z = 0;
                t.rotation = Quaternion.Euler(eulerAngles);
            }
        }
    }
}