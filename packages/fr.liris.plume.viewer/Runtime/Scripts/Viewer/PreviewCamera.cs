using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PLUME.Viewer
{
    [RequireComponent(typeof(Camera))]
    public abstract class PreviewCamera : MonoBehaviour
    {
        [NonSerialized] public RenderTexture PreviewRenderTexture;

        private Camera _camera;

        public Camera GetCamera()
        {
            if (_camera == null)
                _camera = GetComponent<Camera>();

            return _camera;
        }

        /// <summary>Renders into the preview's texture, or stops rendering.</summary>
        public void SetEnabled(bool enabled)
        {
            var cam = GetCamera();

            if (cam == null)
                return;

            cam.targetTexture = enabled ? PreviewRenderTexture : null;
            cam.enabled = enabled;
        }

        public abstract PreviewCameraType GetCameraType();

        public abstract void ResetView();
    }

    /// <summary>
    /// A preview camera moved by the user, which flies with WASD/QE (and the arrows, PageUp/PageDown) while
    /// <see cref="Flying"/>, faster with Shift; Home/End change its speed.
    /// </summary>
    public abstract class FlyingPreviewCamera : PreviewCamera
    {
        /// <summary>
        /// Movement speed.
        /// </summary>
        public float moveSpeed = 10.0f;

        /// <summary>
        /// Value added to the speed when incrementing.
        /// </summary>
        public float moveSpeedIncrement = 2.5f;

        private const float ShiftSpeedFactor = 3f;

        /// <summary>Moves with WASD/QE (and the arrows, PageUp/PageDown), e.g. while the right button is held.
        /// </summary>
        public bool Flying { get; set; }

        private InputActionMap _inputs;
        private InputAction _moveAction;
        private InputAction _speedAction;
        private InputAction _yMoveAction;

        private void Awake()
        {
            _inputs = new InputActionMap(GetType().Name);
            _moveAction = _inputs.AddAction("move");
            _speedAction = _inputs.AddAction("speed");
            _yMoveAction = _inputs.AddAction("yMove");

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
            Fly(move, vertical, speed);
        }

        /// <param name="move">Forward (y) and sideways (x) input, each in [-1, 1].</param>
        /// <param name="vertical">Up input, in [-1, 1].</param>
        /// <param name="distance">Distance covered for a full input.</param>
        protected abstract void Fly(Vector2 move, float vertical, float distance);
    }

    public enum PreviewCameraType
    {
        Free,
        TopView,
        Main
    }
}