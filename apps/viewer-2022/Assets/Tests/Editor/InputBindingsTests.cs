using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer;

namespace PLUME.Tests
{
    // Which controls an action reads, as the gaze resolver judges a source by them.
    public class InputBindingsTests
    {
        private const string HeadPosition = "XRI Head/Position";
        private const string GazePosition = "XRI Head/Eye Gaze Position";

        // As XRI's starter actions: the eye gaze position's fallback binds the HMD's center eye, as the second part of
        // a Vector3Fallback composite, with an empty third part.
        private static readonly string[] GazeBindings =
            { "Vector3Fallback", "<EyeGaze>/pose/position", "<XRHMD>/centerEyePosition", "" };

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
        public void FallbackComposite_ReadsItsFirstPart_ElseItsSecond()
        {
            var both = GazeControls();
            var headOnly = new InputActionControls { Action = GazePosition, Controls = { both.Controls[1] } };

            CollectionAssert.AreEqual(new[] { "first" },
                InputBindings.SourceControls(both, out var fallback).Select(c => c.Part));
            Assert.IsFalse(fallback);
            CollectionAssert.AreEqual(new[] { "second" },
                InputBindings.SourceControls(headOnly, out fallback).Select(c => c.Part));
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
                InputBindings.SourceControls(thirdOnly, out var fallback).Select(c => c.Part));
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
            Assert.IsTrue(InputBindings.Reads("<XRHMD>/centerEyePosition", bindings, null, Devices(OpenXrHmd)));
            Assert.IsFalse(InputBindings.Reads("<XRHMD>/centerEyeRotation", bindings, null, Devices(OpenXrHmd)));
        }

        [Test]
        public void ControllerBindings_MatchTheirHandAndTheLayoutsTheirsIsBasedOn()
        {
            // XRI 3's left controller, then an OpenXR vendor profile's.
            var xri = new[] { "<XRController>{LeftHand}/devicePosition", "<XRHandDevice>{LeftHand}/devicePosition" };
            var vendor = new[] { "<OculusTouchController>{LeftHand}/devicePosition" };
            var devices = new[] { LeftTouchController };

            Assert.IsTrue(InputBindings.IsBoundTo("<XRController>{LeftHand}/devicePosition", xri, devices));
            Assert.IsTrue(InputBindings.IsBoundTo("<XRController>/devicePosition", xri, devices));
            Assert.IsFalse(InputBindings.IsBoundTo("<XRController>{RightHand}/devicePosition", xri, devices));
            Assert.IsTrue(InputBindings.IsBoundTo("<XRController>{LeftHand}/devicePosition", vendor, devices));
            // Without a device of the vendor layout, nothing tells it is a controller's.
            Assert.IsFalse(InputBindings.IsBoundTo("<XRController>{LeftHand}/devicePosition", vendor,
                new InputDevice[0]));
        }

        [Test]
        public void FallbackComposite_IsBoundToEachPart_ButReadsTheBoundOne()
        {
            var devices = Devices(EyeTracker, OpenXrHmd);
            var headOnly = new InputActionControls { Action = GazePosition, Controls = { GazeControls().Controls[1] } };

            Assert.IsTrue(InputBindings.Reads("<EyeGaze>/pose/position", GazeBindings, null, devices));
            Assert.IsTrue(InputBindings.Reads("<XRHMD>/centerEyePosition", GazeBindings, null, devices));
            Assert.IsTrue(InputBindings.Reads("<EyeGaze>/pose/position", GazeBindings, GazeControls(), devices));
            Assert.IsFalse(InputBindings.Reads("<XRHMD>/centerEyePosition", GazeBindings, GazeControls(), devices));
            Assert.IsFalse(InputBindings.Reads("<EyeGaze>/pose/position", GazeBindings, headOnly, devices));
            Assert.IsTrue(InputBindings.Reads("<XRHMD>/centerEyePosition", GazeBindings, headOnly, devices));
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

            Assert.IsTrue(InputBindings.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(OpenXrHmd, "/HeadTrackingOpenXR/centereyeposition"), devices));
            // Bound to the phone: not the headset, though a binding names it.
            Assert.IsFalse(InputBindings.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(Phone, "/HandheldARInputDevice/devicePosition"), devices));
            // Bound to no control: none read.
            Assert.IsFalse(InputBindings.Reads("<XRHMD>/centerEyePosition", bindings,
                new InputActionControls { Action = HeadPosition }, devices));
            // A device not recorded: the bindings tell.
            Assert.IsTrue(InputBindings.Reads("<XRHMD>/centerEyePosition", bindings,
                BoundTo(OpenXrHmd, "/HeadTrackingOpenXR/centerEyePosition"), Devices(Phone)));
        }
    }
}
