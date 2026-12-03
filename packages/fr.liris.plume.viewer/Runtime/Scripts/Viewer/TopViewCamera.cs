using UnityEngine;
using UnityEngine.InputSystem;

namespace PLUME.Viewer
{
    /// <summary>
    /// Orthographic camera looking down, moved by its preview (see <see cref="PreviewNavigation"/>): it pans, zooms,
    /// and flies with WASD/QE while <see cref="Flying"/>.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class TopViewCamera : PreviewCamera
    {
        private Camera _camera;

        /// <summary>
        /// Movement speed.
        /// </summary>
        public float moveSpeed = 10.0f;

        /// <summary>
        /// Value added to the speed when incrementing.
        /// </summary>
        public float moveSpeedIncrement = 2.5f;

        private const float ShiftSpeedFactor = 3f;
        private const float MinOrthographicSize = 0.5f;

        /// <summary>Moves with WASD/QE (and the arrows, PageUp/PageDown), e.g. while the right button is held.
        /// </summary>
        public bool Flying { get; set; }

        private InputAction _moveAction;
        private InputAction _speedAction;
        private InputAction _yMoveAction;

        private InputActionMap _inputs;

        private void Awake()
        {
            _camera = GetComponent<Camera>();

            var map = _inputs = new InputActionMap("Top View Camera");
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
            transform.position += new Vector3(move.x, vertical, move.y) * speed;
        }

        /// <summary>Moves sideways so that the scene under the pointer follows it.</summary>
        /// <param name="delta">Pointer movement, in pixels, y down.</param>
        /// <param name="viewHeight">Height of the preview, in the pixels of <paramref name="delta"/>.</param>
        public void Pan(Vector2 delta, float viewHeight)
        {
            var worldPerPixel = 2 * _camera.orthographicSize / Mathf.Max(1, viewHeight);
            var t = transform;
            t.position += (-t.right * delta.x + t.up * delta.y) * worldPerPixel;
        }

        /// <param name="amount">Positive to zoom in, e.g. a wheel step.</param>
        public void Zoom(float amount)
        {
            _camera.orthographicSize = Mathf.Max(MinOrthographicSize,
                _camera.orthographicSize * Mathf.Pow(0.85f, amount));
        }

        /// <summary>Centers <paramref name="bounds"/> and zooms to show them whole.</summary>
        public void Frame(Bounds bounds)
        {
            var position = transform.position;
            transform.position = new Vector3(bounds.center.x, position.y, bounds.center.z);
            var extents = Mathf.Max(bounds.extents.z, bounds.extents.x / Mathf.Max(0.01f, _camera.aspect));
            _camera.orthographicSize = Mathf.Max(MinOrthographicSize, extents * 1.2f);
        }

        public override Camera GetCamera()
        {
            if(_camera == null)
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
            return PreviewCameraType.TopView;
        }

        public override void ResetView()
        {
            transform.position = new Vector3(0, 3.25f, -4);
            GetCamera().orthographicSize = 7;
        }
    }
}