using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        [Header("Eye and hand input")]
        [Tooltip("Use tracked OpenXR gaze when available. Fall back to the palm ray on tracking loss.")]
        public bool preferEyeGaze = true;
        [Range(.04f,.2f)] public float focusSeconds = .075f;
        [Range(.15f,.65f)] public float blinkGraceSeconds = .32f;
        public bool UsingEyeGaze { get; private set; }

        const int Unset = -11;
        int candidate = Unset, focusedHit = Unset;
        float candidateAge, lostAge, validAge;
        bool filtered, fallbackActive;
        Vector3 smoothDirection;

        Ray? ReadGaze()
        {
            if(!preferEyeGaze || !XRSettings.isDeviceActive)return null;
            var device=InputSystem.GetDevice<EyeGazeInteraction.EyeGazeDevice>();
            if(device==null || !device.added || !device.enabled)return null;
            var pose=device.pose;
            if(!pose.isTracked.isPressed ||
               (pose.trackingState.ReadValue() & (int)InputTrackingState.Rotation)==0)return null;
            var q=pose.rotation.ReadValue();
            float norm=Quaternion.Dot(q,q);
            if(!(norm>.95f && norm<1.05f))return null;
            // The gaze pose is in tracking space, not relative to the HMD.
            // Rotation-only devices can use the stereo camera centre.
            Vector3 direction=eye.parent.TransformDirection(q*Vector3.forward);
            if(Vector3.Dot(direction,eye.forward)<.35f)return null;
            return new Ray(eye.position,direction);
        }

        void ClearFocus()
        {
            candidate=focusedHit=Unset;
            candidateAge=0;
            filtered=false;
            hover=None;
        }

        void ResetGaze()
        {
            ClearFocus();
            UsingEyeGaze=fallbackActive=false;
            lostAge=validAge=0;
        }

        // A blink keeps the visual focus but never authorizes a click. After
        // sustained loss, require a steady recovery before replacing the ray.
        bool EyeMode(bool valid,float dt)
        {
            if(valid)
            {
                if(lostAge>0)filtered=false;
                lostAge=0;
                validAge+=dt;
                if(!UsingEyeGaze && (!fallbackActive || validAge>=.12f))
                {
                    ClearFocus();
                    UsingEyeGaze=true;
                    fallbackActive=false;
                    leftPointer.Hide();
                    rightPointer.Hide();
                }
            }
            else
            {
                validAge=0;
                lostAge+=dt;
                if(UsingEyeGaze && lostAge>=blinkGraceSeconds)
                {
                    ClearFocus();
                    UsingEyeGaze=false;
                    fallbackActive=true;
                }
            }
            return UsingEyeGaze;
        }

        bool OutsideAlbum(Ray ray)
        {
            // Gaps between targets are not a close button.
            if(!new Plane(root.forward,root.position).Raycast(ray,out float d))return true;
            Vector3 p=root.InverseTransformPoint(ray.GetPoint(d));
            float halfWidth=gridTarget?1.24f:Mathf.Max(1.16f,Focused.size.x*.5f);
            return Mathf.Abs(p.x)>halfWidth+.09f || p.y>.78f || p.y< -1.12f;
        }

        bool EyeTarget(Ray? sample,float dt,out Ray aim)
        {
            aim=default;
            hover=focusedHit==Unset?None:focusedHit;
            if(!sample.HasValue)
            {
                candidate=Unset;
                candidateAge=0;
                return false;
            }
            Ray raw=sample.Value;
            float angle=filtered?Vector3.Angle(smoothDirection,raw.direction):0;
            // Dampen fixational jitter. Snap to large saccades rather than
            // sweeping through every control on the way to the destination.
            bool jump=angle>3.5f;
            if(!filtered || jump)smoothDirection=raw.direction;
            else smoothDirection=Vector3.Slerp(smoothDirection,raw.direction,
                1-Mathf.Exp(-dt*Mathf.Lerp(18,64,Mathf.InverseLerp(.5f,3f,angle))));
            filtered=true;
            aim=new Ray(raw.origin,smoothDirection);
            int hit=Hit(aim,true);
            if(jump || hit!=candidate)
            {
                candidate=hit;
                candidateAge=0;
            }
            candidateAge+=dt;
            float settle=hit==Main?.035f:hit==None?.12f:focusSeconds;
            if(candidateAge>=settle)focusedHit=hit;
            hover=focusedHit==Unset?None:focusedHit;
            // The previous highlight may linger through jitter. Only commit
            // the visible, settled target, never an old or invisible neighbour.
            if(hit!=focusedHit || jump || angle>2f || candidateAge<Mathf.Min(.03f,settle))return false;
            if(hit==None)return OutsideAlbum(aim);
            if(hit==Spatial)return Settled && spatial.t.gameObject.activeInHierarchy;
            if(hit>=0)return gridTarget?grid>.9f:FilmstripVisible;
            return !gridTarget || hit==Overview;
        }
    }
}
