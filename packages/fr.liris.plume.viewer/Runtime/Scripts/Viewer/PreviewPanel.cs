using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// A preview of the replay, with cameras of its own: the main window can show several, from different points of
    /// view. Its toolbar chooses the camera (the recorded main camera, a free camera or a top view) and the aspect
    /// ratio. The preview last hovered or focused is the active one, whose camera the pickers and analyses use.
    /// </summary>
    public sealed class PreviewPanel : IDisposable
    {
        /// <summary>The preview last hovered or focused, or null when none is open.</summary>
        public static PreviewPanel Active { get; private set; }

        // Aspect ratios offered after the recorded one, as width:height.
        private static readonly Vector2Int[] AspectPresets =
        {
            new(16, 9), new(16, 10), new(4, 3), new(21, 9), new(1, 1), new(9, 16)
        };

        // Height of the texture for landscape aspect ratios, width for portrait ones.
        private const int Resolution = 1080;

        public VisualElement Root { get; }

        /// <summary>Shows the render, stretched to it: a point of it is a point of the camera's viewport.</summary>
        public VisualElement Render { get; }

        public PreviewCameraRig Rig { get; }

        private readonly Player.Player _player;
        private readonly AspectRatioContainerElement _aspectRatio;
        private readonly EnumField _cameraField;
        private readonly DropdownField _aspectField;
        private readonly Button _resetViewButton;
        private readonly ToggleButton _maximizeButton;
        private readonly Func<bool> _isMaximized;
        private readonly PreviewHighlight _selection;
        private readonly Action _stateChanged;
        private Vector2Int _aspect;

        /// <param name="aspectIndex">Index of the aspect ratio choice: 0 for the recorded one, then the presets.
        /// </param>
        /// <param name="toggleMaximize">Maximizes the preview in the main window, or restores it.</param>
        /// <param name="stateChanged">Called when the camera or aspect ratio is changed, to save them.</param>
        public PreviewPanel(Player.Player player, PreviewCameraType cameraType, int aspectIndex,
            Action toggleMaximize, Func<bool> isMaximized, Action stateChanged)
        {
            _player = player;
            _isMaximized = isMaximized;
            Root = Resources.Load<VisualTreeAsset>("UI/Uxml/preview").Instantiate();
            Root.AddToClassList("preview-panel");
            _aspectRatio = Root.Q<AspectRatioContainerElement>("aspect-ratio");
            Render = Root.Q("render");
            _cameraField = Root.Q<EnumField>("camera-selection");
            _aspectField = Root.Q<DropdownField>("aspect-selection");
            _resetViewButton = Root.Q<Button>("reset-view");
            _maximizeButton = Root.Q<ToggleButton>("toggle-maximize-preview-btn");

            Rig = player.AcquirePreviewRig();
            Rig.SetCurrent(cameraType);
            Render.style.backgroundImage = Background.FromRenderTexture(Rig.Texture);

            _stateChanged = stateChanged;
            _cameraField.Init(cameraType);
            _cameraField.RegisterValueChangedCallback(evt => SetCamera((PreviewCameraType)evt.newValue));
            _resetViewButton.clicked += () => Rig.Current.ResetView();
            _maximizeButton.toggled += _ => toggleMaximize();

            var aspectChoices = new List<string> { "Recorded (unknown)" };
            foreach (var preset in AspectPresets)
                aspectChoices.Add($"{preset.x}:{preset.y}");
            _aspectField.choices = aspectChoices;
            _aspectField.index = Mathf.Clamp(aspectIndex, 0, AspectPresets.Length);
            _aspectField.RegisterValueChangedCallback(_ => stateChanged());

            Root.RegisterCallback<PointerEnterEvent>(_ => Activate());
            Render.RegisterCallback<FocusInEvent>(_ => Activate());
            Render.AddManipulator(new PreviewNavigation(Rig, SwitchToFreeCamera));
            Render.AddManipulator(new PreviewSelection(() => Rig.Current.GetCamera()));
            _aspectRatio.RegisterCallback<NavigationMoveEvent>(OnNavigationMove);
            _aspectRatio.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    _aspectRatio.Blur();
            });

            _selection = PreviewHighlight.ForSelection(() => Rig.Current.GetCamera());
            ViewerSelection.changed += OnSelectionChanged;
            OnSelectionChanged(ViewerSelection.GameObject);
            RefreshCameraControls();

            Active ??= this;
        }

        /// <summary>State saved with the layout: the camera and the aspect ratio, given back as
        /// <see cref="ParseState"/> reads them.</summary>
        public string SaveState()
        {
            return $"{(int)Rig.Current.GetCameraType()};{_aspectField.index}";
        }

        public static (PreviewCameraType camera, int aspectIndex) ParseState(string state)
        {
            var parts = (state ?? "").Split(';');

            return parts.Length == 2 && int.TryParse(parts[0], out var camera) &&
                   Enum.IsDefined(typeof(PreviewCameraType), camera) && int.TryParse(parts[1], out var aspect)
                ? ((PreviewCameraType)camera, aspect)
                : (PreviewCameraType.Main, 0);
        }

        /// <summary>Called every frame.</summary>
        public void Update(bool generating)
        {
            // A preview in a tab not shown renders nothing, for no cost.
            var visible = Render.panel != null && Render.layout.width > 0;
            var camera = Rig.Current.GetCamera();

            if (camera.enabled != visible)
                camera.enabled = visible;

            if (!visible)
                return;

            _maximizeButton.SetStateWithoutNotify(_isMaximized());
            Render.Q<Label>("generating-label").style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            UpdateAspect();
        }

        public void Dispose()
        {
            ViewerSelection.changed -= OnSelectionChanged;
            _selection.Hide();
            _player.ReleasePreviewRig(Rig);

            if (Active == this)
                Active = null;
        }

        /// <summary>Makes another preview active when the active one is closed.</summary>
        public static void ActivateIfNone(PreviewPanel preview)
        {
            if (Active == null && preview != null)
                preview.Activate();
        }

        private void Activate()
        {
            Active = this;
            _player.SetActivePreviewRig(Rig);
        }

        private void SetCamera(PreviewCameraType type)
        {
            Rig.SetCurrent(type);
            _cameraField.SetValueWithoutNotify(type);
            RefreshCameraControls();
            _stateChanged();
        }

        // The recorded main camera does not move: navigating continues from its view with the free camera.
        private void SwitchToFreeCamera()
        {
            Rig.Free.ResetView();
            SetCamera(PreviewCameraType.Free);
        }

        private void RefreshCameraControls()
        {
            var type = Rig.Current.GetCameraType();
            _resetViewButton.SetEnabled(type != PreviewCameraType.Main);
            Render.Q<Label>("free-camera-instructions").style.display =
                type == PreviewCameraType.Free ? DisplayStyle.Flex : DisplayStyle.None;
            Render.Q<Label>("top-view-camera-instructions").style.display =
                type == PreviewCameraType.TopView ? DisplayStyle.Flex : DisplayStyle.None;
            Render.Q<Label>("main-camera-instructions").style.display =
                type == PreviewCameraType.Main ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static void OnNavigationMove(NavigationMoveEvent evt)
        {
            // Navigation keys (WASD, arrows, joystick) move the camera, not the focus to another panel.
#pragma warning disable CS0618 // PreventDefault kept for Unity 2022 compat; StopPropagation semantics differ
            evt.PreventDefault();
#pragma warning restore CS0618
        }

        // The recorded size is known once the main camera is replayed, and changes with the recorded window.
        private void UpdateAspect()
        {
            var hasRecordedSize = _player.GetMainCamera().TryGetRecordedPixelSize(out var recordedSize);
            var recordedLabel = hasRecordedSize
                ? $"Recorded ({recordedSize.x}×{recordedSize.y})"
                : "Recorded (unknown)";
            var choices = _aspectField.choices;

            if (choices[0] != recordedLabel)
            {
                var index = _aspectField.index;
                choices[0] = recordedLabel;
                _aspectField.choices = choices;

                if (index == 0)
                    _aspectField.SetValueWithoutNotify(recordedLabel);
            }

            var selected = _aspectField.index;
            var aspect = selected > 0 && selected <= AspectPresets.Length
                ? AspectPresets[selected - 1]
                : hasRecordedSize ? recordedSize : AspectPresets[0];

            if (aspect == _aspect)
                return;

            _aspect = aspect;
            _aspectRatio.SetAspectRatio(aspect.x, aspect.y);

            var ratio = aspect.x / (float)aspect.y;
            if (ratio >= 1)
                Rig.SetSize(Mathf.RoundToInt(Resolution * ratio), Resolution);
            else
                Rig.SetSize(Resolution, Mathf.RoundToInt(Resolution / ratio));
        }

        // Outlines the selected object, found by its GUID so that it stays outlined after a jump in time, which
        // replays it again.
        private void OnSelectionChanged(Guid gameObject)
        {
            if (gameObject == Guid.Empty)
                _selection.Hide();
            else
                _selection.Show(Render, () => ReplayObjects.IsAvailable
                ? ViewerSelection.Objects.Select(ReplayObjects.FindGameObject)
                : Enumerable.Empty<GameObject>());
        }
    }
}
