using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.UI.Element
{
    /// <summary>Element accepting what is dropped on it by a <see cref="DragSource"/>.</summary>
    public interface IDropTarget
    {
        bool CanAccept(object payload);

        void Accept(object payload);
    }

    /// <summary>Drop target told when a drag stops hovering it, e.g. to hide where the drop would go.</summary>
    public interface IDropFeedback
    {
        void DragExit();
    }

    /// <summary>Element reacting to a drag hovering it, e.g. a tab showing its content, like in the Unity editor.
    /// </summary>
    public interface IDragHoverTarget
    {
        void DragEnter();
    }

    /// <summary>
    /// Drags a payload from its element to an <see cref="IDropTarget"/>, like the drag and drop of the Unity editor,
    /// which runtime panels only have since Unity 6. The drag starts once the pointer moved a few pixels, so that a
    /// click still is a click. A target under the pointer is given <see cref="AcceptedUssClassName"/> or
    /// <see cref="RefusedUssClassName"/>; Escape cancels.
    /// </summary>
    public sealed class DragSource : PointerManipulator
    {
        public const string AcceptedUssClassName = "drop-target--accepted";
        public const string RefusedUssClassName = "drop-target--refused";

        private const float StartDistance = 5;

        /// <summary>Position of the pointer dragging, in panel space: e.g. for a target to show where the drop goes.
        /// </summary>
        public static Vector2 PointerPosition { get; private set; }

        private readonly Func<object> _payload;
        private readonly Func<object, string> _text;
        private readonly Action<VisualElement> _styleGhost;

        private int _pointerId = -1;
        private Vector3 _pressPosition;
        private object _dragged;
        private Label _ghost;
        private VisualElement _hovered;
        private IDragHoverTarget _hoveredHoverTarget;
        private VisualElement _root;

        /// <param name="payload">What is dragged, read when the drag starts; null to not drag.</param>
        /// <param name="text">Shown next to the pointer while dragging.</param>
        /// <param name="styleGhost">Styles the label following the pointer, e.g. like a tab; plain by default.</param>
        public DragSource(Func<object> payload, Func<object, string> text, Action<VisualElement> styleGhost = null)
        {
            _payload = payload;
            _text = text;
            _styleGhost = styleGhost;
            activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
        }

        protected override void RegisterCallbacksOnTarget()
        {
            // Before the target's own handlers, which may stop the event, e.g. a toggle's.
            target.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            target.RegisterCallback<PointerMoveEvent>(OnCapturedPointerMove, TrickleDown.TrickleDown);
            target.RegisterCallback<PointerUpEvent>(OnCapturedPointerUp, TrickleDown.TrickleDown);
            target.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            target.UnregisterCallback<PointerMoveEvent>(OnCapturedPointerMove, TrickleDown.TrickleDown);
            target.UnregisterCallback<PointerUpEvent>(OnCapturedPointerUp, TrickleDown.TrickleDown);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (!CanStartManipulation(evt) || _pointerId != -1)
                return;

            // Not captured yet: the press is still a click for the element, e.g. selecting a row. An ancestor may
            // capture the pointer meanwhile (e.g. a list view), so the root, through which every uncaptured event
            // trickles down, follows the pointer. Captured events only go to the capturing element: the target
            // follows them while it holds the capture.
            _pointerId = evt.pointerId;
            _pressPosition = evt.position;
            _root = target.panel.visualTree;
            _root.RegisterCallback<PointerMoveEvent>(OnPointerMove, TrickleDown.TrickleDown);
            _root.RegisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            _root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (_dragged != null)
                End(false);
        }

        // The pointer captured by the target, by the drag or by the target itself (e.g. a toggle): the root no
        // longer sees its events.
        private void OnCapturedPointerMove(PointerMoveEvent evt)
        {
            if (target.HasPointerCapture(evt.pointerId))
                OnPointerMove(evt);
        }

        private void OnCapturedPointerUp(PointerUpEvent evt)
        {
            if (target.HasPointerCapture(evt.pointerId))
                OnPointerUp(evt);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (evt.pointerId != _pointerId)
                return;

            if (_dragged == null)
            {
                if ((evt.position - _pressPosition).sqrMagnitude < StartDistance * StartDistance)
                    return;

                _dragged = _payload();

                if (_dragged == null)
                {
                    Release();
                    return;
                }

                target.CapturePointer(_pointerId);
                _ghost = MakeGhost(_text(_dragged));
                _styleGhost?.Invoke(_ghost);
                target.panel.visualTree.Add(_ghost);
            }

            PointerPosition = evt.position;
            _ghost.style.left = evt.position.x + 12;
            _ghost.style.top = evt.position.y + 4;
            var picked = target.panel.Pick(evt.position);
            HoverDragHoverTarget(picked?.GetFirstOfType<IDragHoverTarget>());
            Hover(FindTarget(picked));
            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != _pointerId)
                return;

            if (_dragged != null)
            {
                evt.StopPropagation();
                End(true);
            }

            Release();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (_dragged == null || evt.keyCode != KeyCode.Escape)
                return;

            evt.StopPropagation();
            End(false);
        }

        private void End(bool drop)
        {
            if (_dragged == null)
                return;

            var dragged = _dragged;
            var dropTarget = _hovered as IDropTarget;
            _dragged = null;
            _hoveredHoverTarget = null;
            Hover(null);
            _ghost?.RemoveFromHierarchy();
            _ghost = null;

            if (target.HasPointerCapture(_pointerId))
                target.ReleasePointer(_pointerId);

            Release();

            if (drop && dropTarget != null && dropTarget.CanAccept(dragged))
                dropTarget.Accept(dragged);
        }

        private void Release()
        {
            _pointerId = -1;
            _root?.UnregisterCallback<PointerMoveEvent>(OnPointerMove, TrickleDown.TrickleDown);
            _root?.UnregisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            _root?.UnregisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            _root = null;
        }

        private void HoverDragHoverTarget(IDragHoverTarget hoverTarget)
        {
            if (hoverTarget != null && hoverTarget != _hoveredHoverTarget)
                hoverTarget.DragEnter();

            _hoveredHoverTarget = hoverTarget;
        }

        // The closest target accepting the payload, or the closest refusing it: e.g. a tab dragged over a picker field
        // goes to the group of tabs around it.
        private VisualElement FindTarget(VisualElement picked)
        {
            VisualElement refusing = null;

            for (var element = picked; element != null; element = element.parent)
            {
                if (element is not IDropTarget dropTarget)
                    continue;

                if (dropTarget.CanAccept(_dragged))
                    return element;

                refusing ??= element;
            }

            return refusing;
        }

        private void Hover(VisualElement element)
        {
            if (_hovered != null)
            {
                _hovered.RemoveFromClassList(AcceptedUssClassName);
                _hovered.RemoveFromClassList(RefusedUssClassName);

                if (_hovered != element && _hovered is IDropFeedback feedback)
                    feedback.DragExit();
            }

            _hovered = element;

            if (_hovered == null)
                return;

            var accepted = ((IDropTarget)_hovered).CanAccept(_dragged);
            _hovered.AddToClassList(accepted ? AcceptedUssClassName : RefusedUssClassName);
            _ghost.style.opacity = accepted ? 1 : 0.5f;
        }

        private static Label MakeGhost(string text)
        {
            return new Label(text)
            {
                pickingMode = PickingMode.Ignore,
                style =
                {
                    position = Position.Absolute,
                    paddingLeft = 6, paddingRight = 6, paddingTop = 2, paddingBottom = 2,
                    backgroundColor = new Color(0.16f, 0.16f, 0.16f, 0.95f),
                    borderTopLeftRadius = 3, borderTopRightRadius = 3,
                    borderBottomLeftRadius = 3, borderBottomRightRadius = 3,
                    borderLeftWidth = 1, borderRightWidth = 1, borderTopWidth = 1, borderBottomWidth = 1,
                    borderLeftColor = new Color(0.1f, 0.1f, 0.1f), borderRightColor = new Color(0.1f, 0.1f, 0.1f),
                    borderTopColor = new Color(0.1f, 0.1f, 0.1f), borderBottomColor = new Color(0.1f, 0.1f, 0.1f),
                    color = new Color(0.9f, 0.9f, 0.9f)
                }
            }.AsWritten();
        }
    }
}
