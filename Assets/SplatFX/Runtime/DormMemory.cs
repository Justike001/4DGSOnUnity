using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;
using Phase = SplatFX.SplatFXMemoryCardSequence.Phase;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    [RequireComponent(typeof(SplatFXMemoryCardSequence))]
    public sealed class DormMemory : MonoBehaviour
    {
        public Transform head;
        public Text title, hint, cue;
        public CanvasGroup cueGroup;
        public float eyeOffset = -.12f;
        public float approachRange = 2.35f;
        public float heldWidth = .193f;

        SplatFXMemoryCardSequence seq;
        SplatFXVideoCard card;
        Transform origin, face;
        Vector3 home, grasp, throwStart, launch;
        Quaternion homeRot, throwRot;
        float age, preview, toss, focus, alpha, lost, resetTime, playbackAge;
        bool leftOwner, throwing, acquired, touched, paused;
        readonly DormHandInput input = new DormHandInput();
        readonly DormHandInput.Motion left = new DormHandInput.Motion(), right = new DormHandInput.Motion();

        void Awake()
        {
            seq = GetComponent<SplatFXMemoryCardSequence>();
            card = seq.card;
            face = card.transform;
            origin = head.parent;
            home = face.position;
            homeRot = face.rotation;
            seq.onReset.AddListener(ReturnHome);
            ReturnHome();
        }

        void ReturnHome()
        {
            cueGroup.alpha = 0;
            age = preview = alpha = focus = playbackAge = resetTime = lost = 0;
            acquired = touched = throwing = paused = false;
            face.SetPositionAndRotation(home,homeRot);
            card.canvasGroup.alpha = 0;
            card.SetInteractable(false);
            title.text = "I T H A C A     /     0 1";
            hint.text = "Tap to play";
            title.enabled = hint.enabled = true;
        }

        void Update()
        {
            input.Poll(out var l, out var r);
            Respond(l,r,Time.unscaledDeltaTime);
        }

        // Also used by the Play Mode probe with recorded or synthetic poses.
        public void Respond(Sample l, Sample r, float dt)
        {
            Vector3 forward = origin.InverseTransformDirection(head.forward);
            left.Step(l,forward,dt);
            right.Step(r,forward,dt);
            dt = Mathf.Min(dt,.05f);
            var kb = Keyboard.current;
            bool press = kb != null && (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame);
            if ((kb != null && kb.rKey.wasPressedThisFrame) || left.resetDown || right.resetDown)
            {
                seq.ResetToIdle();
                return;
            }
            switch (seq.phase)
            {
                case Phase.Idle:
                    FloatCard(l,r,press,dt);
                    break;
                case Phase.Preview:
                    Hold(l,r,press,dt);
                    break;
                case Phase.Revealed:
                    playbackAge += dt;
                    if (playbackAge > .25f && (left.fistDown || right.fistDown || press))
                    {
                        seq.actor.TogglePlay();
                        paused = !seq.actor.playing;
                        playbackAge = 0;
                    }
                    resetTime = paused && (l.pinch || r.pinch) ? resetTime+dt : 0;
                    UpdateCue(l,r);
                    if (resetTime > 1.1f) seq.ResetToIdle();
                    break;
            }
            if (card.isActiveAndEnabled)
            {
                var mat = card.FaceMaterial;
                Rect crop = card.ShowingVideo ? card.sourceUvRect : new Rect(0,0,1,1);
                mat.SetVector("_Crop",new Vector4(crop.x,crop.y,crop.width,crop.height));
                mat.SetFloat("_Hover",focus);
                mat.SetFloat("_Playing",Mathf.SmoothStep(0,1,preview*5));
                var video = card.videoPlayer;
                mat.SetFloat("_Progress",video.length > 0 ? (float)(video.time/video.length) : 0);
            }
        }

        void UpdateCue(Sample l, Sample r)
        {
            bool hands = (l.valid && !l.controller) || (r.valid && !r.controller);
            bool controllers = l.controller || r.controller;
            cueGroup.alpha = Mathf.SmoothStep(0,1,playbackAge*4)
                           * (paused ? 1 : 1-Mathf.SmoothStep(0,1,(playbackAge-2.6f)*1.5f));
            if (cueGroup.alpha <= 0) return;
            cue.text = hands ? (paused ? "Paused   /   Fist to resume" : "Fist to pause")
                     : controllers ? (paused ? "Paused   /   Grip to resume" : "Grip to pause")
                     : paused ? "Paused   /   Space to resume" : "Space to pause";
            Vector3 axis = seq.actor.transform.position-head.position;
            axis.y = 0;
            Vector3 point = head.position + axis + Vector3.up*(1.08f-head.position.y)
                          - Vector3.Cross(Vector3.up,axis.normalized)*.87f;
            cueGroup.transform.SetPositionAndRotation(point,Quaternion.LookRotation(point-head.position));
        }

        static float Damp(float speed,float dt) => 1-Mathf.Exp(-speed*dt);

        bool Touch(Sample s)
        {
            if (!s.valid || s.controller || s.fist) return false;
            Vector3 p = face.InverseTransformPoint(origin.TransformPoint(s.tip));
            return Mathf.Abs(p.x)<265 && Mathf.Abs(p.y)<470 && Mathf.Abs(p.z*face.lossyScale.z)<.04f;
        }

        void FloatCard(Sample l, Sample r, bool press, float dt)
        {
            age += dt;
            Vector3 eye = head.position;
            Vector3 toCard = home-eye;
            float distance = Vector3.ProjectOnPlane(toCard, Vector3.up).magnitude;
            float proximity = Mathf.InverseLerp(approachRange,approachRange-.88f,distance);
            float look = Vector3.Dot(head.forward,toCard.normalized);
            float visible = Mathf.SmoothStep(0,1,(age-.18f)/1.05f)*Mathf.SmoothStep(0,1,proximity)
                          * Mathf.InverseLerp(.45f,.8f,look);
            alpha = Mathf.Lerp(alpha,visible,Damp(7,dt));
            card.canvasGroup.alpha = alpha;
            card.SetInteractable(alpha>.47f);

            Vector3 at = home;
            at.y = Mathf.Clamp(eye.y+eyeOffset,1.04f,1.59f) + .016f*Mathf.Sin(age*1.7f);
            face.position = Vector3.Lerp(face.position,at,Damp(6,dt));
            Vector3 dir = face.position-eye;
            if (dir.sqrMagnitude > .03f)
                face.rotation = Quaternion.Slerp(face.rotation,Quaternion.LookRotation(dir),Damp(7,dt));
            bool nearL = Touch(l), nearR = Touch(r);
            bool aimed = Vector3.Angle(head.forward,dir)<15;
            bool hover = card.pointerOver || nearL || nearR || (aimed && (l.valid || r.valid));
            focus = Mathf.Lerp(focus,hover ? 1 : 0,Damp(9,dt));
            Width(Mathf.Clamp(distance*.345f,.205f,.456f)*(1+.038f*focus));
            if (!card.interactable) return;
            bool touch = nearL || nearR;
            bool selectL = left.pinchDown && aimed && !l.controller;
            bool selectR = right.pinchDown && aimed && !r.controller;
            if (press || (touch && !touched) || selectL || selectR)
            {
                leftOwner = nearL || selectL || (!r.valid && l.valid);
                card.SimulateClick();
            }
            touched = touch;
        }

        void Width(float metres) => face.localScale = Vector3.one*(metres/520f);

        void Hold(Sample l, Sample r, bool press, float dt)
        {
            if (!acquired)
            {
                if (card.LastPointer is TrackedDeviceEventData ev && ev.interactor is Component device)
                    leftOwner = origin.InverseTransformPoint(device.transform.position).x <
                                origin.InverseTransformPoint(head.position).x;
                else if (card.LastPointer != null || l.valid != r.valid) leftOwner = l.valid && !r.valid;
                acquired = true;
                hint.text = "Pinch or toss";
                title.text = "N O W   P L A Y I N G";
            }
            preview += dt;
            focus = Mathf.Lerp(focus,0,Damp(8,dt));
            card.canvasGroup.alpha = Mathf.Lerp(card.canvasGroup.alpha,1,Damp(12,dt));
            if (throwing)
            {
                toss += dt;
                face.position = throwStart + launch*toss + Vector3.down*(2.1f*toss*toss);
                face.rotation = throwRot*Quaternion.Euler(-78*toss,0,95*toss);
                if (toss >= .16f) Release();
                return;
            }

            Sample hand = leftOwner ? l : r;
            lost = hand.valid ? 0 : lost+dt;
            if (lost > .42f && (l.valid || r.valid))
            {
                leftOwner = l.valid;
                hand = leftOwner ? l : r;
                lost = 0;
            }
            var motion = leftOwner ? left : right;
            Vector3 eye = head.position;
            if (hand.valid)
            {
                grasp = origin.TransformPoint(hand.palm)+Vector3.up*.147f+head.forward*.055f;
                Vector3 ray = grasp-eye;
                if (ray.magnitude < .36f) grasp = eye + ray.normalized*.36f;
            }
            else if (preview <= dt || lost > .24f)
                grasp = eye + head.TransformDirection(new Vector3(leftOwner ? -.105f : .105f,-.062f,.56f));

            float k = Damp(preview < .42f ? 7.8f : 19,dt);
            face.position = Vector3.Lerp(face.position,grasp,k);
            Width(Mathf.Lerp(face.localScale.x*520,heldWidth,k));
            Vector3 dir = face.position-eye;
            if (dir.sqrMagnitude>.001f)
                face.rotation = Quaternion.Slerp(face.rotation,Quaternion.LookRotation(dir),k);
            if (preview < .48f || (!card.ShowingVideo && preview < 2)) return;
            if (motion.tossed)
            {
                throwing = true;
                toss = 0;
                throwStart = face.position;
                throwRot = face.rotation;
                launch = Vector3.ClampMagnitude(origin.TransformDirection(motion.velocity),2.6f)+Vector3.up*.38f;
            }
            else if (motion.pinchDown || press) Release();
        }

        void Release()
        {
            title.enabled = hint.enabled = false;
            seq.Trigger();
        }
    }
}
