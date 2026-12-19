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

        private static readonly InputDevice LeftTouchController = new()
        {
            Id = 4, Layout = "OculusTouchController",
            BaseLayouts = { "XRControllerWithRumble", "XRController", "TrackedDevice" }, Usages = { "LeftHand" }
        };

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
