using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace SplatFX
{
    // All distances and velocities are in tracking space. Locomotion and snap turns
    // must never count as throwing the card.
    public sealed class DormHandInput
    {
        public struct Sample
        {
            public bool valid, controller, pinch, fist, reset;
            public Vector3 palm, tip;
            public Quaternion rotation;
            public bool hasRotation;
        }

        readonly List<XRHandSubsystem> systems = new List<XRHandSubsystem>();
        XRHandSubsystem hands;
        float nextScan;
        bool leftPinchHeld, rightPinchHeld;

        public void Poll(out Sample left, out Sample right)
        {
            if ((hands == null || !hands.running) && Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + .8f;
                SubsystemManager.GetSubsystems(systems);
                hands = systems.Find(s => s.running);
            }
            left = Read(true);
            right = Read(false);
        }

        Sample Read(bool left)
        {
            if (hands != null && hands.running)
            {
                var h = left ? hands.leftHand : hands.rightHand;
                var palmJoint = h.GetJoint(XRHandJointID.Palm);
                if (h.isTracked && palmJoint.TryGetPose(out var palmPose)
                    && Joint(h, XRHandJointID.IndexTip, out var tip)
                    && Joint(h, XRHandJointID.ThumbTip, out var thumb))
                {
                    var palm = palmPose.position;
                    // Three reliable joints are enough to aim and pinch.
                    // A fist requires every fingertip curled tightly into the palm. The old
                    // 6.8 cm threshold also matched a relaxed hand at the side, which fired
                    // fistDown by accident and paused the 4DGS actor after its first pass.
                    bool closed = Joint(h, XRHandJointID.MiddleTip, out var middle)
                               && Joint(h, XRHandJointID.RingTip, out var ring)
                               && Joint(h, XRHandJointID.LittleTip, out var little)
                               && (tip-palm).magnitude < .058f && (middle-palm).magnitude < .056f
                               && (ring-palm).magnitude < .056f && (little-palm).magnitude < .056f
                               && (thumb-palm).magnitude < .076f;
                    // 1.2 cm press threshold, with a 2.0 cm release threshold so a
                    // sustained pinch stays stable while the hand travels/drags.
                    float gap = (thumb-tip).magnitude;
                    bool held = left ? leftPinchHeld : rightPinchHeld;
                    if (closed) held = false;
                    else if (!held && gap < .012f) held = true;
                    else if (held && gap > .020f) held = false;
                    if (left) leftPinchHeld = held; else rightPinchHeld = held;
                    return new Sample { valid = true, palm = palm, tip = tip,
                        pinch = !closed && held, fist = closed,
                        rotation = palmPose.rotation, hasRotation = true };
                }
            }
            if (left) leftPinchHeld = false; else rightPinchHeld = false;
            var d = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
            if (!d.isValid || !d.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked
                || !d.TryGetFeatureValue(CommonUsages.devicePosition, out var position)) return default;
            d.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger);
            d.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
            d.TryGetFeatureValue(CommonUsages.secondaryButton, out bool reset);
            bool hasRotation = d.TryGetFeatureValue(CommonUsages.deviceRotation, out var deviceRotation);
            return new Sample { valid = true, controller = true, palm = position, tip = position,
                                pinch = trigger, fist = grip, reset = reset,
                                rotation = deviceRotation, hasRotation = hasRotation };
        }

        static bool Joint(XRHand h, XRHandJointID id, out Vector3 pos)
        {
            bool valid = h.GetJoint(id).TryGetPose(out var pose);
            pos = pose.position;
            return valid;
        }

        public sealed class Motion
        {
            public bool pinchDown, fistDown, tossed, resetDown;
            public Vector3 velocity;
            Vector3 previous;
            bool tracking, wasController, wasReset;
            float openTime, holdTime, swing, relaxed;
            bool armed, canClose;

            public void Step(Sample s, Vector3 forward, float dt)
            {
                pinchDown = fistDown = tossed = resetDown = false;
                if (!s.valid || !tracking || wasController != s.controller || dt <= 0 || dt > .12f
                    || (s.palm-previous).magnitude > .24f)
                {
                    openTime = holdTime = relaxed = swing = 0;
                    armed = canClose = false;
                    velocity = default;
                }
                else
                {
                    resetDown = s.reset && !wasReset;
                    if (!s.pinch && !s.fist)
                    {
                        openTime += dt;
                        if (openTime > .115f) armed = true;
                    }
                    else
                    {
                        pinchDown = s.pinch && armed;
                        armed = false;
                        openTime = 0;
                    }
                    if (!s.fist)
                    {
                        relaxed += dt;
                        if (relaxed > .17f) canClose = true;
                        holdTime = 0;
                    }
                    else
                    {
                        relaxed = 0;
                        holdTime += dt;
                        if (canClose && holdTime >= .20f) { canClose = false; fistDown = true; }
                    }
                    Vector3 delta = s.palm - previous;
                    velocity = Vector3.Lerp(velocity, delta / dt, 1-Mathf.Exp(-24*dt));
                    float speed = Vector3.Dot(velocity, forward);
                    swing = speed > .53f ? swing + Mathf.Max(0,Vector3.Dot(delta,forward)) : 0;
                    tossed = speed > 1.12f && swing > .115f;
                }
                wasReset = s.reset;
                previous = s.palm;
                tracking = s.valid;
                wasController = s.controller;
            }
        }
    }
}
