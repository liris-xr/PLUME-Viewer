#define USE_INPUT_SYSTEM
using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif

namespace PLUME.Viewer
{
    [RequireComponent(typeof(Camera))]
    public class MainCamera : PreviewCamera
    {
        // The camera we will copy the settings to.
        private Camera _camera;

        private Camera _followedMainCamera;
        private int _copiedChanges = -1;

        /// <summary>The other cameras of the preview, rendering with the recorded main camera's frame settings too, so
        /// that they look like the recorded application.</summary>
        internal PreviewCamera[] Siblings = Array.Empty<PreviewCamera>();

        public void Awake()
        {
            _camera = GetComponent<Camera>();
        }

        /// <summary>
        /// The size the followed main camera rendered at in the recorded application (e.g. its window size), unknown
        /// for records without it.
        /// </summary>
        public bool TryGetRecordedPixelSize(out Vector2Int size)
        {
            size = default;
            var cameraModule = GetMainCameraModule();
            return _followedMainCamera != null && cameraModule != null &&
                   cameraModule.TryGetRecordedPixelSize(_followedMainCamera, out size) &&
                   size.x > 0 && size.y > 0;
        }

        // The main replay's: the replays of the analyses have camera modules of their own.
        private static CameraPlayerModule GetMainCameraModule()
        {
            var player = Player.Player.Instance;
            return player == null ? null : player.GetPlayerModule<CameraPlayerModule>();
        }

        public override Camera GetCamera()
        {
            if (_camera == null)
                _camera = GetComponent<Camera>();

            return _camera;
        }

        public void FixedUpdate()
        {
            var mainCamera = FindRecordedMainCamera();

            // Copied again when it changes, e.g. its physical properties or frame settings recorded after it appeared.
            if (mainCamera != _followedMainCamera || CameraPlayerModule.Changes != _copiedChanges)
            {
                _copiedChanges = CameraPlayerModule.Changes;

                if (mainCamera != null)
                {
                    // Copy all of its properties except the viewer-owned output settings (CopyFrom would otherwise
                    // clobber them with the recorded camera's values, e.g. resetting the preview to Display 1 and its
                    // clear flags).
                    var prevTargetTexture = _camera.targetTexture;
                    var prevTargetDisplay = _camera.targetDisplay;
                    var prevClearFlags = _camera.clearFlags;
                    var prevBackgroundColor = _camera.backgroundColor;
                    _camera.CopyFrom(mainCamera);
                    _camera.targetTexture = prevTargetTexture;
                    _camera.targetDisplay = prevTargetDisplay;
                    _camera.clearFlags = prevClearFlags;
                    _camera.backgroundColor = prevBackgroundColor;
                    // The preview's aspect, not one copied from the recorded camera.
                    _camera.ResetAspect();
#if HDRP_ENABLED
                    CopyHDCameraData(mainCamera);
#endif
                }

                _followedMainCamera = mainCamera;
            }
        }

        public void LateUpdate()
        {
            if (_followedMainCamera != null)
            {
                // Copy world transform.
                _followedMainCamera.transform.GetPositionAndRotation(out var position, out var rotation);
                transform.SetPositionAndRotation(position, rotation);
            }
        }

        /// <summary>
        /// The camera that was the main camera of the recorded application: the first camera tagged MainCamera, enabled
        /// and active in the recording (in hierarchy order), in the scene that was active in the recording. Falls back to such a camera in
        /// the other replay scenes (e.g. an XR rig in DontDestroyOnLoad). Unlike Camera.main, this ignores Unity's active
        /// scene, which the player changes to create objects, and the scenes of other contexts (e.g. a heatmap being
        /// generated).
        /// </summary>
        private Camera FindRecordedMainCamera()
        {
            var player = Player.Player.Instance;
            var ctx = player == null ? null : player.GetMainPlayerContext();
            var cameraModule = GetMainCameraModule();

            if (ctx == null || cameraModule == null)
                return null;

            var activeScene = ctx.GetRecordedActiveScene();

            Camera inActiveScene = null;
            Camera inOtherScene = null;

            foreach (var candidate in cameraModule.ReplayedCameras)
            {
                if (candidate == null || !cameraModule.WasEnabled(candidate) ||
                    !candidate.gameObject.activeInHierarchy || !candidate.CompareTag("MainCamera"))
                    continue;

                var scene = candidate.gameObject.scene;

                if (activeScene.IsValid() && scene == activeScene)
                {
                    if (inActiveScene == null || IsBeforeInHierarchy(candidate.transform, inActiveScene.transform))
                        inActiveScene = candidate;
                }
                else if (ctx.ContainsScene(scene))
                {
                    if (inOtherScene == null || IsBeforeInHierarchy(candidate.transform, inOtherScene.transform))
                        inOtherScene = candidate;
                }
            }

            return inActiveScene != null ? inActiveScene : inOtherScene;
        }

        // Whether a comes before b in a depth-first walk of the hierarchy (scenes are compared by handle).
        private static bool IsBeforeInHierarchy(Transform a, Transform b)
        {
            if (a.gameObject.scene != b.gameObject.scene)
                return a.gameObject.scene.handle < b.gameObject.scene.handle;

            var pathA = GetSiblingIndexPath(a);
            var pathB = GetSiblingIndexPath(b);

            for (var i = 0; i < Mathf.Min(pathA.Count, pathB.Count); ++i)
            {
                if (pathA[i] != pathB[i])
                    return pathA[i] < pathB[i];
            }

            return pathA.Count < pathB.Count;
        }

        private static List<int> GetSiblingIndexPath(Transform t)
        {
            var path = new List<int>();

            for (var current = t; current != null; current = current.parent)
                path.Add(current.GetSiblingIndex());

            path.Reverse();
            return path;
        }

#if HDRP_ENABLED
        // Anti-aliasing, frame settings and the other HDRP settings of the recorded camera: the others of the preview
        // only take its frame settings, being moved by the user.
        private void CopyHDCameraData(Camera recordedCamera)
        {
            if (!recordedCamera.TryGetComponent<HDAdditionalCameraData>(out var recorded))
                return;

            recorded.CopyTo(GetHDCameraData(_camera));

            foreach (var sibling in Siblings)
            {
                var data = GetHDCameraData(sibling.GetCamera());
                data.customRenderingSettings = recorded.customRenderingSettings;
                data.renderingPathCustomFrameSettings = recorded.renderingPathCustomFrameSettings;
                data.renderingPathCustomFrameSettingsOverrideMask =
                    recorded.renderingPathCustomFrameSettingsOverrideMask;
            }
        }

        private static HDAdditionalCameraData GetHDCameraData(Camera camera) =>
            camera.TryGetComponent<HDAdditionalCameraData>(out var data)
                ? data
                : camera.gameObject.AddComponent<HDAdditionalCameraData>();
#endif

        public override void SetEnabled(bool enabled)
        {
            GetCamera().targetTexture = enabled ? PreviewRenderTexture : null;
            GetCamera().enabled = enabled;
        }

        public override PreviewCameraType GetCameraType()
        {
            return PreviewCameraType.Main;
        }

        public override void ResetView()
        {
        }
    }
}