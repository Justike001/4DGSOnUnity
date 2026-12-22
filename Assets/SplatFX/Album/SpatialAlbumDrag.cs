using UnityEngine;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        [Header("Bottom bar album grab")]
        [Tooltip("Pinch travel before a bottom-bar pinch turns into an album move/rotate.")]
        [Range(.005f, .08f)] public float albumDragMoveThreshold = .022f;
        [Tooltip("Palm travel is multiplied by this so the album can be placed across a larger range.")]
        [Range(1f, 6f)] public float albumDragMoveGain = 3f;
        [Tooltip("Hand yaw (degrees) before the grab rotates the album around its Y axis.")]
        [Range(1f, 15f)] public float albumDragRotationThreshold = 4f;
        [Range(.5f, 1.5f)] public float albumDragRotationGain = 1f;

        bool pinchPending, pinchDragging;
        int pinchSide;
        Vector3 pinchStartPalm, pinchStartRoot, pinchStartAnchor, pinchPalm;
        Quaternion pinchStartRotation;
        Vector3 pinchStartForward, pinchStartRight, pinchStartUp, yawLocalAxis;
        float pinchStartYaw, pinchLastYaw;
        bool pinchClickValid;
        int pinchClickHit;
        Ray pinchClickAim;

        public bool DraggingAlbum => pinchDragging;

        void ResetAlbumDrag()
        {
            pinchPending = pinchDragging = false;
            pinchSide = 0;
            pinchStartPalm = pinchStartRoot = pinchStartAnchor = pinchPalm = Vector3.zero;
            pinchStartRotation = Quaternion.identity;
            pinchStartForward = pinchStartRight = pinchStartUp = yawLocalAxis = Vector3.zero;
            pinchStartYaw = pinchLastYaw = 0f;
            pinchClickValid = false;
            pinchClickHit = None;
            pinchClickAim = default;
        }

        void CancelUiForDrag()
        {
            pageHand = 0;
            pointerDown = None;
            mouseHeld = false;
            dragging = false;
            gripSide = 0;
            leftPointer.Hide();
            rightPointer.Hide();
            ClearFocus();
        }

        Vector3 ChooseYawAxis(Sample hand, Vector3 up)
        {
            if (!hand.hasRotation) return Vector3.zero;
            Vector3 upLocal = eye.parent.InverseTransformDirection(up);
            Vector3 best = Vector3.zero;
            float bestLen = -1f;
            foreach (var axis in new[] { Vector3.up, Vector3.right, Vector3.forward })
            {
                float len = Vector3.ProjectOnPlane(hand.rotation * axis, upLocal).sqrMagnitude;
                if (len > bestLen) { bestLen = len; best = axis; }
            }
            return bestLen > 1e-4f ? best : Vector3.zero;
        }

        bool TryHandYaw(Sample hand, out float angle)
        {
            Vector3 v;
            if (hand.hasRotation && yawLocalAxis != Vector3.zero)
                v = Vector3.ProjectOnPlane(eye.parent.TransformDirection(hand.rotation * yawLocalAxis), pinchStartUp);
            else
                v = Vector3.ProjectOnPlane(eye.parent.TransformPoint(hand.tip)
                                         - eye.parent.TransformPoint(hand.palm), pinchStartUp);
            if (v.sqrMagnitude < 1e-6f) { angle = pinchLastYaw; return false; }
            angle = Mathf.Atan2(Vector3.Dot(v, pinchStartRight),
                                Vector3.Dot(v, pinchStartForward)) * Mathf.Rad2Deg;
            return true;
        }

        /// <summary>Starts a deferred bottom-bar click/drag on pinch-down.</summary>
        void BeginBottomBarGrab(Sample hand, int side, Ray aim, bool clickValid)
        {
            pinchPending = true;
            pinchDragging = false;
            pinchSide = side;
            pinchStartPalm = pinchPalm = eye.parent.TransformPoint(hand.palm);
            pinchStartRoot = root.position;
            pinchStartAnchor = anchor;
            pinchStartRotation = root.rotation;
            pinchStartForward = root.forward;
            pinchStartRight = root.right;
            pinchStartUp = root.up;
            yawLocalAxis = ChooseYawAxis(hand, pinchStartUp);
            pinchLastYaw = 0f;
            TryHandYaw(hand, out pinchLastYaw);
            pinchStartYaw = pinchLastYaw;
            pinchClickValid = clickValid;
            pinchClickHit = clickValid ? Overview : None;
            pinchClickAim = aim;
        }

        void ExecutePendingPinchClick(int hit, Sample l, Sample r, Ray aim)
        {
            if (hit == Main && !gridTarget) return;
            if (hit == None)
            {
                if (inside)
                {
                    if (gridTarget) ToggleGrid();
                    else CloseInRoom();
                }
                return;
            }
            Pinch(hit, l, r, aim);
        }

        /// <summary>
        /// Bottom-bar grab gesture. Only a pinch started on the Overview bar
        /// reaches this path: dragging moves (with gain) and hand yaw rotates the
        /// whole album around its local Y axis; a stationary pinch still toggles
        /// the grid on release. Media pinch-drags remain page turns.
        /// </summary>
        bool StepAlbumDrag(Sample l, Sample r, float dt)
        {
            bool rootVisible = root != null && root.gameObject.activeInHierarchy;
            if (!rootVisible)
            {
                if (pinchPending || pinchDragging) ResetAlbumDrag();
                return false;
            }
            if (!pinchPending && !pinchDragging) return false;

            Sample hand = pinchSide < 0 ? l : r;
            if (!hand.valid || !hand.pinch)
            {
                bool wasDragging = pinchDragging;
                bool doClick = pinchPending && !pinchDragging && pinchClickValid;
                int hit = pinchClickHit;
                Ray aim = pinchClickAim;
                pinchPending = pinchDragging = false;
                pinchClickValid = false;
                pinchSide = 0;
                if (wasDragging)
                {
                    swipeCool = Mathf.Max(swipeCool, .12f);
                    return false;
                }
                if (doClick)
                {
                    ExecutePendingPinchClick(hit, l, r, aim);
                    return true;
                }
                return false;
            }

            Vector3 p = eye.parent.TransformPoint(hand.palm);
            float yaw = pinchLastYaw;
            if (TryHandYaw(hand, out float currentYaw)) { yaw = currentYaw; pinchLastYaw = currentYaw; }
            float yawDelta = Mathf.DeltaAngle(pinchStartYaw, yaw) * albumDragRotationGain;

            if (!pinchDragging)
            {
                if ((p - pinchStartPalm).magnitude < albumDragMoveThreshold
                    && Mathf.Abs(yawDelta) < albumDragRotationThreshold)
                    return false;
                pinchDragging = true;
                pinchPending = false;
                pinchClickValid = false;
                pinchPalm = p;
                CancelUiForDrag();
            }
            else
            {
                pinchPalm = Vector3.Lerp(pinchPalm, p, 1 - Mathf.Exp(-30 * Mathf.Max(dt, .0001f)));
            }

            Vector3 shift = (pinchPalm - pinchStartPalm) * albumDragMoveGain;
            anchor = pinchStartAnchor + shift;
            root.position = pinchStartRoot + shift;
            root.rotation = Quaternion.AngleAxis(yawDelta, pinchStartUp) * pinchStartRotation;
            return true;
        }
    }
}
