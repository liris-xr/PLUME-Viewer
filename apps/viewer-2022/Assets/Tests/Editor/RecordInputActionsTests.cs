using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Common;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Pickers;

namespace PLUME.Tests
{
    public class RecordInputActionsTests
    {
        private const string HeadPosition = "XRI Head/Position";
        private const string GazePosition = "XRI Head/Eye Gaze Position";

        // As XRI's starter actions: the head position and the eye gaze position's fallback both bind the HMD's center
        // eye; the gaze reads it as the second part of a Vector3Fallback composite, with an empty third part.
        private static readonly string[] GazeBindings =
            { "Vector3Fallback", "<EyeGaze>/pose/position", "<XRHMD>/centerEyePosition", "" };

        private static SamplesSortedList<RawSample<InputAction>> Samples()
        {
            var samples = new SamplesSortedList<RawSample<InputAction>>();
            for (ulong t = 1; t <= 10; t++)
            {
                samples.Add(new RawSample<InputAction>(t, new InputAction
                {
                    Name = HeadPosition, BindingPaths = { "<XRHMD>/centerEyePosition" },
                    Phase = InputActionPhase.Performed, Vector3 = new Vector3 { X = t }
                }));
                if (t % 2 == 0)
                    samples.Add(new RawSample<InputAction>(t, new InputAction
                    {
                        Name = GazePosition, BindingPaths = { GazeBindings }, Phase = InputActionPhase.Performed,
                        Vector3 = new Vector3 { Y = t }
                    }));
            }

            return samples;
        }

        private static InputActionControls GazeControls() => new()
        {
            Action = GazePosition,
            Controls =
            {
                new InputActionControl
                {
                    Path = "/EyeTrackingOpenXR/pose/position", BindingIndex = 1, Device = 1, Part = "first",
                    Space = ControlSpace.Tracking
                },
                new InputActionControl
                {
                    Path = "/HeadTrackingOpenXR/centereyeposition", BindingIndex = 2, Device = 2, Part = "second",
                    Space = ControlSpace.Tracking
                }
            }
        };

        [Test]
        public void PickingTheGazeAction_TakesOnlyItsSamples_ThoughItSharesAPathWithTheHead()
        {
            var gaze = RecordInputActions.SamplesOf(Samples().AsReadOnly(), GazePosition, InputAction.ValueOneofCase.Vector3);

            Assert.AreEqual(5, gaze.Count);
            Assert.IsTrue(gaze.All(s => s.Payload.Name == GazePosition));
        }

        [Test]
        public void Picker_ListsActions_WithTheirBoundParts()
        {
            var actions = RecordInputActions.List(Samples(), new[] { GazeControls() });

            CollectionAssert.AreEqual(new[] { GazePosition, HeadPosition }, actions.Select(a => a.Name));
            var gaze = actions[0];
            CollectionAssert.AreEqual(
                new[] { "first: <EyeGaze>/pose/position", "second: <XRHMD>/centerEyePosition" }, gaze.Bindings);
            Assert.AreEqual(5, gaze.SampleCount);
            // Filtering on a recorded path finds it.
            CollectionAssert.Contains(gaze.BindingPaths, "<EyeGaze>/pose/position");
            CollectionAssert.DoesNotContain(gaze.BindingPaths, "");
        }

        [Test]
        public void DefaultPick_IsTheActionBoundToTheEyeGazePose()
        {
            var actions = RecordInputActions.List(Samples(), new[] { GazeControls() });

            Assert.AreEqual(GazePosition, InputActionHints.BoundTo("<EyeGaze>/pose/position")(actions)?.Name);
            Assert.IsNull(InputActionHints.BoundTo("<EyeGaze>/pose/rotation")(actions));
        }

        [Test]
        public void FallbackComposite_ReadsItsFirstPart_ElseItsSecond()
        {
            var both = GazeControls();
            var headOnly = new InputActionControls { Action = GazePosition, Controls = { both.Controls[1] } };

            CollectionAssert.AreEqual(new[] { "first" },
                RecordInputActions.SourceControls(both, out var fallback).Select(c => c.Part));
            Assert.IsFalse(fallback);
            CollectionAssert.AreEqual(new[] { "second" },
                RecordInputActions.SourceControls(headOnly, out fallback).Select(c => c.Part));
            Assert.IsTrue(fallback);
        }

        [Test]
        public void FallbackComposite_ReadsItsThirdPart_WhenOnlyItIsBound()
        {
            var thirdOnly = new InputActionControls
            {
                Action = GazePosition,
                Controls = { new InputActionControl { Path = "/Mouse/position", BindingIndex = 3, Device = 3, Part = "third" } }
            };

            CollectionAssert.AreEqual(new[] { "third" },
                RecordInputActions.SourceControls(thirdOnly, out var fallback).Select(c => c.Part));
            Assert.IsTrue(fallback);
        }

        private static readonly InputDevice OpenXrHmd = new()
        {
            Id = 2, Layout = "XRInputV1::HeadTrackingOpenXR", BaseLayouts = { "XRHMD", "TrackedDevice" }, Native = true
        };

        private static readonly InputDevice EyeTracker = new()
        {
            Id = 1, Layout = "EyeGaze", BaseLayouts = { "OpenXRDevice" }, Native = true
        };

        private static readonly InputDevice LeftTouchController = new()
        {
            Id = 4, Layout = "OculusTouchController",
            BaseLayouts = { "XRControllerWithRumble", "XRController", "TrackedDevice" }, Usages = { "LeftHand" }
        };

        private static readonly InputDevice Phone = new()
        {
            Id = 5, Layout = "HandheldARInputDevice", BaseLayouts = { "TrackedDevice" }
        };

        private static IReadOnlyDictionary<uint, InputDevice> Devices(params InputDevice[] devices) =>
            devices.ToDictionary(d => d.Id);

        // XRI 3's starter rig (and its camera factory) binds the head to the phone of handheld AR as well.
        [TestCase("<XRHMD>/centerEyePosition;<HandheldARInputDevice>/devicePosition")]
        // XRI 2's rig: the HMD alone.
        [TestCase("<XRHMD>/centerEyePosition")]
        // An OpenXR rig naming the headset's own layout, based on XRHMD as its recorded device tells.
        [TestCase("<XRInputV1::HeadTrackingOpenXR>/centereyeposition")]
        public void HeadBindings_ReadTheHeadsetsCenterEye(string bindingList)
        {
            var bindings = bindingList.Split(';');
            Assert.IsTrue(RecordInputActions.Reads("<XRHMD>/centerEyePosition", bindings, null, Devices(OpenXrHmd)));
            Assert.IsFalse(RecordInputActions.Reads("<XRHMD>/centerEyeRotation", bindings, null, Devices(OpenXrHmd)));
        }

        [Test]
        public void ControllerBindings_MatchTheirHandAndTheLayoutsTheirsIsBasedOn()
        {
            // XRI 3's left controller, then an OpenXR vendor profile's.
            var xri = new[] { "<XRController>{LeftHand}/devicePosition", "<XRHandDevice>{LeftHand}/devicePosition" };
            var vendor = new[] { "<OculusTouchController>{LeftHand}/devicePosition" };
            var devices = new[] { LeftTouchController };

            Assert.IsTrue(RecordInputActions.IsBoundTo("<XRController>{LeftHand}/devicePosition", xri, devices));
            Assert.IsTrue(RecordInputActions.IsBoundTo("<XRController>/devicePosition", xri, devices));
            Assert.IsFalse(RecordInputActions.IsBoundTo("<XRController>{RightHand}/devicePosition", xri, devices));
            Assert.IsTrue(RecordInputActions.IsBoundTo("<XRController>{LeftHand}/devicePosition", vendor, devices));
            // Without a device of the vendor layout, nothing tells it is a controller's.
            Assert.IsFalse(RecordInputActions.IsBoundTo("<XRController>{LeftHand}/devicePosition", vendor,
                new InputDevice[0]));
        }

        [Test]
        public void FallbackComposite_IsBoundToEachPart_ButReadsTheBoundOne()
        {
            var devices = Devices(EyeTracker, OpenXrHmd);
            var headOnly = new InputActionControls { Action = GazePosition, Controls = { GazeControls().Controls[1] } };

            Assert.IsTrue(RecordInputActions.Reads("<EyeGaze>/pose/position", GazeBindings, null, devices));
            Assert.IsTrue(RecordInputActions.Reads("<XRHMD>/centerEyePosition", GazeBindings, null, devices));
            Assert.IsTrue(RecordInputActions.Reads("<EyeGaze>/pose/position", GazeBindings, GazeControls(), devices));
            Assert.IsFalse(RecordInputActions.Reads("<XRHMD>/centerEyePosition", GazeBindings, GazeControls(), devices));
            Assert.IsFalse(RecordInputActions.Reads("<EyeGaze>/pose/position", GazeBindings, headOnly, devices));
            Assert.IsTrue(RecordInputActions.Reads("<XRHMD>/centerEyePosition", GazeBindings, headOnly, devices));
        }

        [Test]
        public void BoundControls_OverrideTheBindingText()
        {
            var bindings = new[] { "<XRHMD>/centerEyePosition", "<HandheldARInputDevice>/devicePosition" };
            InputActionControls BoundTo(InputDevice device, string path) => new()
            {
                Action = HeadPosition,
                Controls = { new InputActionControl { Path = path, BindingIndex = 0, Device = device.Id } }
            };
            var devices = Devices(OpenXrHmd, Phone);

            Assert.IsTrue(RecordInputActions.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(OpenXrHmd, "/HeadTrackingOpenXR/centereyeposition"), devices));
            // Bound to the phone: not the headset, though a binding names it.
            Assert.IsFalse(RecordInputActions.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(Phone, "/HandheldARInputDevice/devicePosition"), devices));
            // Bound to no control: none read.
            Assert.IsFalse(RecordInputActions.Reads("<XRHMD>/centerEyePosition", bindings,
                new InputActionControls { Action = HeadPosition }, devices));
            // A device not recorded: the bindings tell.
            Assert.IsTrue(RecordInputActions.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(OpenXrHmd, "/HeadTrackingOpenXR/centerEyePosition"), Devices(Phone)));
        }

        [Test]
        public void Hint_MatchesABindingOfALayoutBasedOnTheHintedOne()
        {
            var samples = new[]
            {
                new RawSample<InputAction>(1, new InputAction
                {
                    Name = "XRI Left/Position", BindingPaths = { "<OculusTouchController>{LeftHand}/devicePosition" },
                    Phase = InputActionPhase.Performed, Vector3 = new Vector3()
                })
            };
            var actions = RecordInputActions.List(samples, Enumerable.Empty<InputActionControls>(),
                new[] { LeftTouchController });

            Assert.AreEqual("XRI Left/Position",
                InputActionHints.BoundTo("<XRController>{LeftHand}/devicePosition")(actions)?.Name);
            Assert.IsNull(InputActionHints.BoundTo("<XRController>{RightHand}/devicePosition")(actions));
        }

        [Test]
        public void AValue_IsHeldUntilTheNextSample_AndNoneOnceCanceled()
        {
            var record = new Record(null);
            record.AddInputActionSample(new RawSample<InputAction>(10, new InputAction
                { Name = "Move", Phase = InputActionPhase.Performed, Vector2 = new Vector2 { X = 1 } }));
            record.AddInputActionSample(new RawSample<InputAction>(20, new InputAction
                { Name = "Move", Phase = InputActionPhase.Canceled, Vector2 = new Vector2() }));

            Assert.IsNull(RecordInputActions.ValueAt<UnityEngine.Vector2>(record, "Move", 10));
            Assert.AreEqual(new UnityEngine.Vector2(1, 0),
                RecordInputActions.ValueAt<UnityEngine.Vector2>(record, "Move", 15));
            Assert.IsNull(RecordInputActions.ValueAt<UnityEngine.Vector2>(record, "Move", 25));
        }

        [Test]
        public void OldRecord_WithoutBoundControls_ListsTheRecordedPaths()
        {
            var actions = RecordInputActions.List(Samples(), Enumerable.Empty<InputActionControls>());

            var gaze = actions.Single(a => a.Name == GazePosition);
            CollectionAssert.AreEqual(GazeBindings.Where(p => p != ""), gaze.Bindings);
            Assert.AreEqual(GazePosition, InputActionHints.BoundTo("<EyeGaze>/pose/position")(actions)?.Name);
        }
    }
}
