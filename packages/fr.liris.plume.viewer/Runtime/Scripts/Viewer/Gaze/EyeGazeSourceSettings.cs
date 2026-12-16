using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// The eye gaze source of a record: its XR camera, gaze actions, and frame and head pose choice, and the foveal angle
    /// and spread its footprint is weighted with. One per record, shared by the fields of every
    /// <see cref="GazeSource"/>, the gaze visualizer's and the gaze analyses': each is bound to it, so that editing one
    /// updates the others. A result keeps the source it was generated with.
    /// </summary>
    internal sealed class EyeGazeSourceSettings
    {
        private static readonly ConditionalWeakTable<Record, EyeGazeSourceSettings> PerRecord = new();

        /// <summary>Null until set: fields bound before keep their own (suggested) value.</summary>
        public string XrCamera { get; private set; }

        public string PositionAction { get; private set; }
        public string RotationAction { get; private set; }
        public int FrameChoice { get; private set; } = -1;
        public bool HeadPoseAccepted { get; private set; }

        /// <summary>Null until set, as <see cref="XrCamera"/>.</summary>
        public float? FovealAngle { get; private set; }

        public float? Spread { get; private set; }

        /// <summary>Raised when a value changes, not when set to the value it has.</summary>
        public event Action changed;

        public static EyeGazeSourceSettings For(Record record) =>
            PerRecord.GetValue(record, _ => new EyeGazeSourceSettings());

        public void SetXrCamera(string value) => Set(XrCamera, value, () => XrCamera = value);
        public void SetPositionAction(string value) => Set(PositionAction, value, () => PositionAction = value);
        public void SetRotationAction(string value) => Set(RotationAction, value, () => RotationAction = value);
        public void SetFovealAngle(float value) => Set(FovealAngle, value, () => FovealAngle = value);
        public void SetSpread(float value) => Set(Spread, value, () => Spread = value);

        public void SetFrame(int choice, bool headPoseAccepted)
        {
            if (choice == FrameChoice && headPoseAccepted == HeadPoseAccepted)
                return;

            FrameChoice = choice;
            HeadPoseAccepted = headPoseAccepted;
            changed?.Invoke();
        }

        /// <summary>Keeps these fields and the settings the same, from whichever is edited; the foveal angle and
        /// spread when their panel has them.</summary>
        public void Bind(ObjectPickerField xrCamera, InputActionField positionAction, InputActionField rotationAction,
            GazeSourceField frame, FloatField fovealAngle = null, FloatField spread = null)
        {
            // Through the fields' values, so that they notify as when edited and keep the value over their suggestion.
            void Pull()
            {
                if (XrCamera != null && xrCamera.value != XrCamera) xrCamera.value = XrCamera;
                if (PositionAction != null && positionAction.value != PositionAction)
                    positionAction.value = PositionAction;
                if (RotationAction != null && rotationAction.value != RotationAction)
                    rotationAction.value = RotationAction;
                if (frame.ChoiceIndex != FrameChoice) frame.ChoiceIndex = FrameChoice;
                if (frame.HeadPoseAccepted != HeadPoseAccepted) frame.HeadPoseAccepted = HeadPoseAccepted;
                if (fovealAngle != null && FovealAngle is { } angle && fovealAngle.value != angle)
                    fovealAngle.value = angle;
                if (spread != null && Spread is { } sigmas && spread.value != sigmas) spread.value = sigmas;
            }

            Pull();
            changed += Pull;
            xrCamera.RegisterValueChangedCallback(e => SetXrCamera(e.newValue));
            positionAction.RegisterValueChangedCallback(e => SetPositionAction(e.newValue));
            rotationAction.RegisterValueChangedCallback(e => SetRotationAction(e.newValue));
            frame.changed += () => SetFrame(frame.ChoiceIndex, frame.HeadPoseAccepted);
            fovealAngle?.RegisterValueChangedCallback(e => SetFovealAngle(e.newValue));
            spread?.RegisterValueChangedCallback(e => SetSpread(e.newValue));
        }

        private void Set<T>(T current, T value, Action set)
        {
            if (EqualityComparer<T>.Default.Equals(current, value))
                return;

            set();
            changed?.Invoke();
        }
    }
}
