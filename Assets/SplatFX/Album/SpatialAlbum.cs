using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Video;
using UnityEngine.XR;
using GaussianSplatting4D.Runtime;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    [DefaultExecutionOrder(90)]
    public sealed partial class SpatialAlbum : MonoBehaviour
    {
        public VideoClip movie;
        public VideoClip[] movies;
        public Texture2D[] photos;
        public Shader glass, dot;
        public DormMemory memory;
        public GaussianSplatRenderer room;
        [Tooltip("Video that dissolves into the 4DGS actor when released from the album inside the room.")]
        public VideoClip releaseClip;
        [Tooltip("Length of the dorm preview. Set to zero for the full film.")]
        public float previewSeconds = 7.2f;
        [Range(0,1)] public float glassOpacity = .58f;
        [Tooltip("Scale of the album summoned inside the dorm room.")]
        [Range(.45f,1f)] public float roomScale = .55f;
        [Tooltip("Preferred distance from the eye for the in-room album.")]
        public float roomDistance = 1.62f;
        [Tooltip("How far left of the viewer the in-room album sits (metres).")]
        [Range(0f,1f)] public float roomSideOffset = .44f;
        [Tooltip("Distance from the viewer at activation to the open portal in metres.")]
        [Range(.25f,1.5f)] public float doorDistance=.42f;
        public bool passthrough = true;
        [Header("PICO VST chroma key (PC streaming)")]
        [Tooltip("On PC/Editor clear to a solid key colour so PICO Connect VST chroma key reveals the real room. Android keeps the transparent alpha path.")]
        public bool chromaKeyBackground = true;
        public Color chromaKeyColor = new Color(1f, 0f, 1f, 0f);
        public enum Stage { Watch, Collect, Release, LookAround, Room, Browse, Transforming, Revealed }
        public Stage stage;
        public bool scripted;
        public int Index { get; private set; }
        public int Count => cards.Count;
        public VideoPlayer Player => Focused?.player;
        public bool Ready => Focused != null && Focused.ready;
        public Transform Panel => Focused?.image.t;
        public Vector3 Focus => Panel ? Panel.position : anchor;
        public float StageTime => elapsed;
        public bool Grid => gridTarget;
        public bool Paused => Focused!=null && Focused.paused;
        public float DistanceToDoor => Vector3.Dot(eye.position-sill,forward);
        public bool InRoom => inside;
        public bool AlbumOpen => stage==Stage.Browse;
        public bool Transforming => stage==Stage.Transforming;
        public bool ActorLive => seq!=null && seq.phase==SplatFXMemoryCardSequence.Phase.Revealed;
        public bool ActorPaused => actorPaused;
        public bool TargetFocused => Focused!=null && Focused.release;

        SplatFXMemoryCardSequence seq;
        IthacaPlayerSafety safety;
        Transform eye, root;
        Camera cam;
        Color originalBackground;
        bool hasOriginalBackground;
        GameObject landing, roomCollision;
        Quaternion orientation;
        Vector3 anchor, sill, forward, previous, initial;
        int roomBit;
        float elapsed, travel, opening, grid, gridSpeed;
        float scroll, scrollVel, dragStart, swipeCool;
        int departing=-1, jumpDirection;
        float jump;
        bool dragging, mouseHeld, gridTarget, stickHeld, ownPass, roomInitiallyVisible;
        Vector2 mouseDown;
        readonly DormHandInput input = new DormHandInput();
        readonly DormHandInput.Motion left = new DormHandInput.Motion(), right = new DormHandInput.Motion();
        const float FloorY=-.0393f, Distance=2.04f, OpenSeconds=1.94f;
        // Both gestures start at the actual hit on the album. The steer offset
        // uses tracking-space displacement, so locomotion never pulls the stream.
        Vector2 contact, portalHit;
        Vector3 gripStart, steer, bendPoint;
        int gripSide, pageHand;
        Vector3 pageStart;
        bool inside, pageController;
        float previewPulse, dock, actorLiveAge;
        bool actorWasLive;
        Vector3 approach;
        Stage returnStage;
        const int Spatial=-10;
        bool Settled => !gridTarget && grid<.05f && !dragging && departing<0 &&
                        Mathf.Abs(scroll-Index)<.06f && opening>.65f && Ready;
        bool DormFilm => Player && movie && Player.clip==movie;
        bool CanGenerate => (!inside && DormFilm) || TargetFocused;

        // PICO streaming may expose joints without supplying an aim pose.
        // Project from a virtual shoulder through the palm so curling the
        // index finger to click does not move the target.
        sealed class HandPointer
        {
            public readonly Surface beam, cursor;
            public Ray ray;
            public bool active;
            public int hit;
            public float seek;
            public HandPointer(SpatialAlbum owner,string side)
            {
                beam=owner.Make(side+" hand ray",owner.dot,3060);
                cursor=owner.Make(side+" hand cursor",owner.dot,3061);
                Hide();
            }
            public void Hide()
            {
                active=false;
                hit=None;
                beam.t.gameObject.SetActive(false);
                cursor.t.gameObject.SetActive(false);
            }
        }
        HandPointer leftPointer,rightPointer;

        void Aim(HandPointer pointer,Sample hand,int side,bool down,float dt)
        {
            if(!hand.valid || hand.fist || mouseHeld)
            {
                pointer.Hide();
                return;
            }
            Vector3 flat=Vector3.ProjectOnPlane(eye.forward,Vector3.up).normalized;
            Vector3 pivot=eye.position-Vector3.up*.22f-flat*.08f+
                          Vector3.Cross(Vector3.up,flat)*(.14f*side);
            Vector3 palm=eye.parent.TransformPoint(hand.palm);
            if(Vector3.Dot(palm-eye.position,flat)<.10f || palm.y<eye.position.y-.57f)
            {
                pointer.Hide();
                return;
            }
            // Use the last displayed ray on pinch-down, not the closing motion.
            var direction=(palm-pivot).normalized;
            if(pointer.active)direction=Vector3.Slerp(pointer.ray.direction,direction,1-Mathf.Exp(-25*dt));
            var ray=new Ray(pivot,direction);
            if(down && pointer.active)ray=pointer.ray;
            var plane=new Plane(root.forward,root.position);
            if(!plane.Raycast(ray,out float distance) || distance>5f || distance<Vector3.Distance(pivot,palm))
            {
                pointer.Hide();
                return;
            }
            pointer.active=true;
            pointer.ray=ray;
            pointer.hit=Hit(ray);
            pointer.seek=seekPosition;
            var target=pointer.hit==Spatial?spatial.t:pointer.hit==Overview?overview.t:
                pointer.hit>=0?(gridTarget?cards[pointer.hit].image.t:cards[pointer.hit].tile.t):
                pointer.hit==Main?Panel:pointer.hit==None?root:tray.t;
            if(new Plane(target.forward,target.position).Raycast(ray,out float surface))distance=surface;
            Vector3 end=pointer.hit==Spatial ? spatial.t.position : ray.GetPoint(distance);
            end-=root.forward*.008f;
            Vector3 axis=end-palm;
            Vector3 normal=Vector3.Cross(axis,Vector3.Cross(eye.position-palm,axis));
            float scale=root.lossyScale.x;
            bool control=pointer.hit!=Main && pointer.hit!=None;
            if(normal.sqrMagnitude>.0000001f)
            {
                Decor(pointer.beam,9,root.InverseTransformPoint((palm+end)*.5f),
                    .005f/scale,axis.magnitude/scale,control?.80f:.48f,0);
                pointer.beam.t.rotation=Quaternion.LookRotation(normal,axis);
            }
            else pointer.beam.t.gameObject.SetActive(false);
            float size=Vector3.Distance(eye.position,end)*(control?.019f:.013f)/scale;
            Decor(pointer.cursor,10,root.InverseTransformPoint(end),size,size,
                hand.pinch?1:.88f,control?1:0);
        }

        // Both modes share one pinch capture. A drag stays with its original
        // hand even if the user looks elsewhere or tracking changes mid-drag.
        void BrowseHands(Sample l,Sample r,float dt,Ray? gaze)
        {
            bool canClick;
            Ray aim;
            if(EyeMode(gaze.HasValue,dt))
            {
                canClick=EyeTarget(gaze,dt,out aim);
            }
            else
            {
                Aim(leftPointer,l,-1,left.pinchDown,dt);
                Aim(rightPointer,r,1,right.pinchDown,dt);
                bool preferLeft=leftPointer.hit==Spatial || !rightPointer.active ||
                    (leftPointer.hit!=None && (rightPointer.hit==None || rightPointer.hit==Main));
                var pointer=left.pinchDown?leftPointer:right.pinchDown?rightPointer:
                    (preferLeft?leftPointer:rightPointer);
                if(l.valid || r.valid || XRSettings.isDeviceActive)
                {
                    hover=pointer.hit;
                    seekPosition=pointer.seek;
                }
                canClick=pointer.active && !gaze.HasValue;
                aim=pointer.ray;
            }
            if(pinchPending || pinchDragging)return;
            if(pageHand!=0)
            {
                var sample=pageHand<0?l:r;
                if(!sample.valid || !sample.pinch || sample.controller!=pageController)
                {
                    pageHand=0;
                    return;
                }
                var delta=eye.parent.TransformDirection(sample.palm-pageStart);
                float dx=Vector3.Dot(delta,root.right);
                if(delta.sqrMagnitude>.24f*.24f)pageHand=0;
                else if(Mathf.Abs(dx)>=.07f && Mathf.Abs(dx)>1.25f*Mathf.Abs(delta.y))
                {
                    pageHand=0;
                    Nudge(dx<0?1:-1);
                }
                return;
            }
            // Bottom bar: pinch-and-move drags/rotates the whole album; a quick
            // pinch still toggles the grid on release. Everything else (media pane,
            // transport, buttons) keeps its immediate pinch behaviour.
            if((left.pinchDown || right.pinchDown) && hover==Overview && !mouseHeld && swipeCool<=0)
            {
                int side=left.pinchDown?-1:1;
                BeginBottomBarGrab(side<0?l:r,side,aim,canClick);
                return;
            }
            if(!canClick || mouseHeld || swipeCool>0 || !(left.pinchDown || right.pinchDown))return;
            if(hover==Main && !gridTarget)
            {
                pageHand=left.pinchDown?-1:1;
                var sample=pageHand<0?l:r;
                pageStart=sample.palm;
                pageController=sample.controller;
            }
            else if(hover==None && inside)
            {
                if(gridTarget)ToggleGrid();else CloseInRoom();
            }
            else Pinch(hover,l,r,aim);
        }
        bool heldKey;
        bool Holding => gripSide!=0 || (!scripted && heldKey);

        void Contact(Ray ray)
        {
            contact=Vector2.zero;
            if(Panel && new Plane(Panel.forward,Panel.position).Raycast(ray,out float d))
            {
                Vector3 p=Panel.InverseTransformPoint(ray.GetPoint(d));
                contact=new Vector2(Mathf.Clamp(p.x,-.44f,.44f),Mathf.Clamp(p.y,-.44f,.44f));
            }
        }

        void Pinch(int hit,Sample l,Sample r,Ray ray)
        {
            Contact(ray);
            Activate(hit);
            if(stage==Stage.Transforming || stage==Stage.Collect)
            {
                gripSide=left.pinchDown?-1:1;
                gripStart=gripSide<0?l.palm:r.palm;
            }
            contact=Vector2.zero;
        }

        void Steer(Sample l,Sample r,float dt)
        {
            if(gripSide==0)return;
            var s=gripSide<0?l:r;
            // On release keep the last control point. Both the iris and the
            // figure naturally converge from here, with no snap to the centre.
            if(!s.valid || !s.pinch){gripSide=0;return;}
            var delta=eye.parent.TransformDirection(s.palm-gripStart);
            steer=Vector3.Lerp(steer,Vector3.ClampMagnitude(delta*1.28f,.32f),1-Mathf.Exp(-11*dt));
        }
        const int None=-1, Overview=-2, Playback=-4, Main=-5;
        const int Previous=-6, Next=-7, More=-8, Scrub=-9;
        int hover=None, pointerDown=None;
        float seekPosition, seekPreview=-1, browseHold;
        bool pinnedStrip, actorPaused;

        public bool FilmstripVisible=>stripMix>.55f && grid<.5f;

        bool IsReleaseClip(VideoClip v)
        {
            if(!v)return false;
            if(releaseClip)return v==releaseClip;
            return v.name=="4dgs_test_qyh";
        }

        public void ToggleFilmstrip()
        {
            if(!Player || gridTarget || (stage!=Stage.Watch && stage!=Stage.Browse))return;
            pinnedStrip=!FilmstripVisible;
            browseHold=0;
        }

        public void Seek(float ratio)
        {
            if(!Player || !Ready || !Player.canSetTime || (stage!=Stage.Watch && stage!=Stage.Browse))return;
            double duration=Player.clip.length;
            if(Index==0 && previewSeconds>.05f)duration=System.Math.Min(duration,previewSeconds);
            Player.time=System.Math.Max(.035,System.Math.Min(duration-.08,duration*Mathf.Clamp01(ratio)));
        }
        static readonly int Gate=Shader.PropertyToID("_DPGate");
        static readonly int WorldToGate=Shader.PropertyToID("_DPWorldToGate");

        void Start()
        {
            eye=memory.head;
            cam=eye.GetComponent<Camera>();
            if(cam){ originalBackground=cam.backgroundColor; hasOriginalBackground=true; }
            ApplyBackground();
            seq=memory.GetComponent<SplatFXMemoryCardSequence>();
            safety=eye.GetComponentInParent<IthacaPlayerSafety>();
            roomCollision=room.transform.parent.Find("CollisionRoot").gameObject;
            roomBit=1<<room.gameObject.layer;
            roomInitiallyVisible=(cam.cullingMask&roomBit)!=0;
            landing=new GameObject("Approach floor",typeof(BoxCollider));
            landing.transform.SetParent(transform,false);
            landing.layer=9;
            landing.GetComponent<BoxCollider>().size=new Vector3(40,.1f,40);
            root=new GameObject("Gallery").transform;
            root.SetParent(transform,false);
            BuildGallery();
            BuildTimeline();
            if(Count==0){Debug.LogError("Empty spatial album"); enabled=false;return;}
            memory.title.gameObject.SetActive(false);
            memory.hint.gameObject.SetActive(false);
            memory.cueGroup.gameObject.SetActive(false);
            if(seq.card.FaceMaterial)seq.card.FaceMaterial.SetFloat("_GalleryStyle",1);
            // The old floating memory card is retired in this scene. Its sequence
            // still owns the 4DGS actor and particles, now driven by the album pane.
            seq.useCardSource=false;
            seq.enableKeyboard=false;
            seq.card.gameObject.SetActive(false);
            Restart();
            InitializeChromaHands();
            UpdateChromaHands();
        }

        void ApplyBackground()
        {
            if(!cam)return;
            if(chromaKeyBackground && Application.platform!=RuntimePlatform.Android)
                cam.backgroundColor=chromaKeyColor;
            else if(hasOriginalBackground)
                cam.backgroundColor=originalBackground;
        }

        public void Restart()
        {
            ApplyBackground();
            ResetTimeline();
            ResetGaze();
            leftPointer.Hide();rightPointer.Hide();
            memory.enabled=false;
            seq.useCardSource=false;
            seq.ResetToIdle();
            seq.card.SetInteractable(false);
            seq.card.canvasGroup.alpha=0;
            seq.card.gameObject.SetActive(false);
            if(seq.particles){seq.particles.extractMode=false;seq.particles.characterColorMix=1f;}
            ShowRoom(false);
            if(seq.targetRenderer)seq.targetRenderer.enabled=false;
            gripSide=0;
            steer=Vector3.zero;
            contact=Vector2.zero;
            heldKey=false;
            inside=false;
            chromaHands?.SetActive(false);
            pageHand=0;
            dock=previewPulse=0;
            stage=Stage.Watch;
            Index=0;
            departing=-1;
            elapsed=travel=opening=scroll=scrollVel=swipeCool=grid=gridSpeed=0;
            hover=pointerDown=None;
            pinnedStrip=false;
            stripMix=stripVelocity=stripScroll=stripScrollVelocity=stripTarget=browseHold=0;
            seekPreview=-1;
            gridTarget=mouseHeld=dragging=stickHeld=actorPaused=false;
            actorLiveAge=0;actorWasLive=false;
            ResetAlbumDrag();
            root.gameObject.SetActive(true);
            root.localScale=Vector3.one;
            foreach(var c in cards)
            {
                c.paused=false;
                c.image.hot=c.tile.hot=0;
                if(!c.player)continue;
                c.player.Stop();
                c.ready=false;
                c.player.sendFrameReadyEvents=true;
                c.player.Play();
            }
            // Leave the physical tracking origin alone. Set the virtual rig back
            // from the doorway and enable the scanned furniture only after entry.
            orientation=Quaternion.Euler(0,safety.spawnYaw,0);
            forward=orientation*Vector3.forward;
            sill=safety.spawnPosition+forward*.94f;
            sill.y=FloorY;
            landing.transform.position=sill-Vector3.up*.05f;
            landing.SetActive(true);
            roomCollision.SetActive(false);
            var rig=safety.xrOrigin;
            float reach=Mathf.Clamp(doorDistance,.25f,1.5f);
            var pos=sill-forward*reach+Vector3.up*.02f;
            rig.SetPositionAndRotation(pos,orientation);
            rig.position+=Vector3.ProjectOnPlane(pos-eye.position,Vector3.up);
            Physics.SyncTransforms();
            previous=eye.position;
            anchor=sill+forward*(Distance-reach);
            Place();
            Shader.SetGlobalVector(Gate,Vector4.zero);
            if(passthrough && !ownPass && !SpatialPassthrough.Active && SpatialPassthrough.Available)
                ownPass=SpatialPassthrough.SetEnabled(true);
            Layout(.001f);
        }

        void Place()
        {
            anchor.y=Mathf.Clamp(eye.position.y+.115f,1.18f,1.72f);
            root.SetPositionAndRotation(anchor,orientation);
        }

        void PlaceInRoom()
        {
            // Open level in front of the viewer, shifted to the left so the dorm
            // and the particle cloud stay visible beside the album. A glance down
            // at the left side keeps the body heading; a real turn takes the gaze.
            Vector3 headFlat=Vector3.ProjectOnPlane(eye.forward,Vector3.up);
            if(headFlat.sqrMagnitude<1e-4f)headFlat=Vector3.forward;
            headFlat.Normalize();
            Vector3 bodyFlat=Quaternion.Euler(0,safety.xrOrigin.eulerAngles.y,0)*Vector3.forward;
            bodyFlat=Vector3.ProjectOnPlane(bodyFlat,Vector3.up).normalized;
            Vector3 flat=Vector3.Angle(headFlat,bodyFlat)<=48f?bodyFlat:headFlat;
            Quaternion face=Quaternion.LookRotation(flat,Vector3.up);
            Vector3 right=Vector3.Cross(Vector3.up,flat);
            root.localScale=Vector3.one*roomScale;
            Vector3 desired=flat*roomDistance-right*roomSideOffset;
            float reach=desired.magnitude;
            Vector3 dir=desired/reach;
            if(Physics.Raycast(eye.position,dir,out var hit,reach+.45f,1<<9,QueryTriggerInteraction.Ignore))
                reach=Mathf.Clamp(hit.distance-.32f,1.0f,reach);
            anchor=eye.position+dir*reach;
            anchor.y=Mathf.Clamp(eye.position.y+.115f*roomScale,1.06f,1.66f);
            root.SetPositionAndRotation(anchor,face);
        }

        void ShowRoom(bool show)
        {
            if(show && roomInitiallyVisible)cam.cullingMask|=roomBit;
            else cam.cullingMask&=~roomBit;
        }

        public void Nudge(int dir)
        {
            if(dir!=0 && Count>1) Select((Index+(dir>0?1:-1)+Count)%Count);
        }

        public void Select(int index)
        {
            if((stage!=Stage.Watch && stage!=Stage.Browse) || Count==0)return;
            ClearFocus();
            int next=Mathf.Clamp(index,0,Count-1);
            if(next!=Index)
            {
                previewPulse=0;
                pageHand=0;
                ClearPassthroughActor();
                float turn=next-stripTarget;
                float distance=turn-Count*Mathf.Round(turn/Count);
                jumpDirection=distance<0?-1:1;
                stripTarget+=distance;
                pinnedStrip=false;
                browseHold=1.34f;
            }
            else if(Player && !gridTarget){pinnedStrip=false;browseHold=0;}
            if(gridTarget || grid>.5f)
            {
                // Expand exactly the chosen tile from its cell.
                scroll=next;
                scrollVel=0;
                departing=-1;
            }
            else if(next!=Index && Mathf.Abs(next-scroll)>1.04f)
            {
                departing=Index;
                jump=0;
                scroll=next;
                scrollVel=0;
            }
            Index=next;
            if(gridTarget)ToggleGrid();
        }

        public void ToggleGrid()
        {
            if((stage!=Stage.Watch && stage!=Stage.Browse) || dragging)return;
            departing=-1;
            scroll=Index;
            scrollVel=0;
            pageHand=0;
            previewPulse=0;
            ClearFocus();
            gridTarget=!gridTarget;
        }

        public void TogglePlayback()
        {
            if((stage!=Stage.Watch && stage!=Stage.Browse) || !Player || !Ready)return;
            if(TimePaused){ResumeScene();return;}
            Focused.paused=!Focused.paused;
            if(Paused)Player.Pause();else Player.Play();
        }

        void ClearPassthroughActor()
        {
            if(!inside && ActorLive)
            {
                if(TimePaused)ResumeScene();
                seq.ResetToIdle();
                seq.targetRenderer.enabled=false;
                actorPaused=false;
            }
        }

        public void Open()
        {
            if(stage!=Stage.Watch || !DormFilm || !Settled || dock>.01f)return;
            ClearPassthroughActor();
            // While the room is hidden, align its fixed doorway with the
            // current viewer. Translate the gallery together with the rig so
            // the film remains stationary relative to the physical room.
            var offset=Vector3.ProjectOnPlane(sill-eye.position,Vector3.up)
                       -forward*Mathf.Clamp(doorDistance,.25f,1.5f);
            safety.xrOrigin.position+=offset;
            anchor+=offset;
            root.position=anchor;
            previous=eye.position;
            approach=Vector3.ProjectOnPlane(anchor-sill,Vector3.up);
            foreach(var c in cards)if(c.player)c.player.Pause();
            portalHit=contact;
            steer=Vector3.zero;
            gripSide=0;
            stage=Stage.Collect;
            elapsed=0;
            hover=None;
            scroll=Index;
            scrollVel=0;
        }

        void Activate(int hit)
        {
            if(hit==Overview)ToggleGrid();
            else if(hit==Playback)TogglePlayback();
            else if(hit==Previous)Nudge(-1);
            else if(hit==Next)Nudge(1);
            else if(hit==More)ToggleFilmstrip();
            else if(hit==Scrub)Seek(seekPosition);
            else if(hit==Spatial && Settled)
            {
                if(TargetFocused)BeginRelease();
                else if(!inside && DormFilm)Open();
                else previewPulse=1;
            }
            else if(hit>=0)Select(hit);
        }

        public void ToggleInRoomAlbum()
        {
            if(stage==Stage.Room || stage==Stage.Revealed)SummonInRoom();
            else if(stage==Stage.Browse)CloseInRoom();
        }

        public void SummonInRoom()
        {
            if((stage!=Stage.Room && stage!=Stage.Revealed) || Count==0)return;
            ClearFocus();
            PlaceInRoom();
            stage=Stage.Browse;
            elapsed=0;
            opening=0;
            departing=-1;
            hover=pointerDown=None;
            gridTarget=false;
            grid=gridSpeed=0;
            pinnedStrip=false;
            browseHold=0;
            stripMix=stripVelocity=0;
            swipeCool=0;
            scroll=Index;
            scrollVel=0;
            stripTarget=Index;
            stripScroll=Index;
            stripScrollVelocity=0;
            dragging=mouseHeld=stickHeld=false;
            seekPreview=-1;
            root.gameObject.SetActive(true);
            ShowRoom(true);
            Layout(.001f);
        }

        public void CloseInRoom()
        {
            if(stage!=Stage.Browse)return;
            foreach(var c in cards)if(c.player)c.player.Pause();
            root.gameObject.SetActive(false);
            stage=ActorLive ? Stage.Revealed : Stage.Room;
            elapsed=0;
            gridTarget=false;
            grid=gridSpeed=0;
            ResetBrowseInput();
            if(stage==Stage.Revealed)actorPaused=seq.actor!=null && !seq.actor.playing;
        }

        void ResetBrowseInput()
        {
            ResetAlbumDrag();
            pageHand=0;
            previewPulse=0;
            dragging=false;
            mouseHeld=false;
            pointerDown=None;
            hover=None;
            departing=-1;
            pinnedStrip=false;
            browseHold=0;
            seekPreview=-1;
        }

        void BeginRelease()
        {
            if(TimePaused)ResumeScene();
            var c=Focused;
            if(c==null || c.player==null)return;
            // The album stays exactly where it is. Only light is pulled off the
            // clean portrait aperture of the live video surface.
            float scale=root.lossyScale.x;
            const float pad=.003f;
            Vector3 localPlane=c.image.t.localScale;
            float sizeY=Mathf.Max(.01f,(localPlane.y-2f*pad)*scale);
            float cleanW=sizeY*c.aspect;
            Vector3 worldCenter=c.image.t.position;
            Quaternion worldRot=c.image.t.rotation;
            var local=Matrix4x4.TRS(new Vector3(-cleanW*.5f,-sizeY*.5f,0f),Quaternion.identity,
                new Vector3(cleanW,sizeY,1f));
            var face=Matrix4x4.TRS(worldCenter,worldRot,Vector3.one)*local;
            var crop=c.crop;
            var uv=new Vector4(crop.x,crop.y,crop.z-crop.x,crop.w-crop.y);

            // Keep the full-size actor anchored in the room.
            var fx=seq.particles;
            var actorCenter=fx.PortraitCenter;
            bendPoint=Vector3.Lerp(worldCenter,actorCenter,.51f)-root.forward*.30f;
            gripSide=0;
            steer=Vector3.zero;
            fx.extractOrigin=new Vector2(Mathf.Clamp(.5f+contact.x*localPlane.x*scale/cleanW,.09f,.91f),
                Mathf.Clamp(.5f+contact.y,.06f,.94f));
            fx.extractMode=true;
            fx.characterColorMix=1f;
            fx.extractGatherPoint=bendPoint;
            fx.extractStagger=.92f;
            fx.extractMove=.53f;
            fx.flyStart=.68f;
            fx.flyMove=.78f;
            fx.gatherRadius=.115f;
            fx.arcHeight=.235f;
            fx.swirl=.148f;
            seq.revealStartTime=fx.flyStart+fx.flyMove-.05f;
            seq.revealDuration=fx.extractStagger+.48f;
            c.paused=false;
            if(c.player.isPrepared && !c.player.isPlaying)c.player.Play();
            seq.TriggerFromVideo(c.texture,uv,face,worldCenter,-(worldRot*Vector3.forward));

            returnStage=stage;
            stage=Stage.Transforming;
            elapsed=0;
            gridTarget=false;
            grid=gridSpeed=0;
            departing=-1;
            dragging=mouseHeld=false;
            pointerDown=None;
            hover=None;
            swipeCool=.25f;
            opening=1;
        }

        bool FistInView(Sample s)
        {
            // Ignore a hand resting at the side/lap: a pause fist must be raised in front
            // of the viewer, so relaxing a lowered hand cannot stop the 4DGS loop.
            if(!s.valid)return false;
            Vector3 p=eye.parent.TransformPoint(s.palm);
            Vector3 flat=Vector3.ProjectOnPlane(eye.forward,Vector3.up).normalized;
            return p.y>eye.position.y-.50f && Vector3.Dot(p-eye.position,flat)>-.08f;
        }

        public void ToggleActorPause()
        {
            if(seq==null || seq.actor==null || seq.phase!=SplatFXMemoryCardSequence.Phase.Revealed)return;
            if(stage==Stage.Transforming)return;
            if(TimePaused)ResumeScene();else PauseScene();
            Debug.Log($"[SpatialAlbum] 4DGS {(seq.actor.playing?"resumed":"paused")} stage={stage} t={seq.actor.time:F3}");
        }

        void Update()
        {
            if(scripted)return;
            var kb=Keyboard.current;
            if(kb!=null && kb.homeKey.wasPressedThisFrame){Restart();return;}
            input.Poll(out var l,out var r);
            if(!HoldingTime && (stage==Stage.Watch || stage==Stage.Browse) && opening>.2f)ReadBrowse(kb);
            else if(!HoldingTime && (stage==Stage.Room || stage==Stage.Revealed))ReadRoom(kb);
            bool press=kb!=null && (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame);
            if(press && (stage==Stage.Browse || stage==Stage.Watch))heldKey=true;
            if(kb==null || (!kb.spaceKey.isPressed && !kb.enterKey.isPressed))heldKey=false;
            Step(l,r,press,Time.unscaledDeltaTime,ReadGaze());
            UpdateChromaHands();
        }

        void ReadRoom(Keyboard kb)
        {
            if(kb!=null && kb.tabKey.wasPressedThisFrame)ToggleInRoomAlbum();
        }

        void ReadBrowse(Keyboard kb)
        {
            if(kb!=null)
            {
                if(kb.leftArrowKey.wasPressedThisFrame)Nudge(-1);
                if(kb.rightArrowKey.wasPressedThisFrame)Nudge(1);
                if(kb.gKey.wasPressedThisFrame)ToggleGrid();
                if(kb.pKey.wasPressedThisFrame)TogglePlayback();
                if(kb.tabKey.wasPressedThisFrame)
                {
                    if(InRoom)ToggleInRoomAlbum();
                    else ToggleFilmstrip();
                }
            }
            var mouse=Mouse.current;
            if(mouse!=null)
            {
                float wheel=mouse.scroll.ReadValue().y;
                if(Mathf.Abs(wheel)>1 && swipeCool<=0)
                {
                    Nudge(wheel>0?-1:1);swipeCool=.21f;
                }
                var pointer=mouse.position.ReadValue();
                var ray=cam.ScreenPointToRay(pointer);
                int under=Hit(ray);
                hover=XRSettings.isDeviceActive?None:under;
                if(mouse.leftButton.wasPressedThisFrame && under!=None)
                {
                    mouseHeld=true;
                    pointerDown=under;
                    mouseDown=pointer;
                    dragStart=scroll;
                }
                if(mouseHeld)
                {
                    float dx=pointer.x-mouseDown.x;
                    if(pointerDown==Scrub)
                    {
                        seekPreview=seekPosition;
                        if(mouse.leftButton.wasReleasedThisFrame || !mouse.leftButton.isPressed)
                        {
                            mouseHeld=false;
                            Seek(seekPreview);
                            seekPreview=-1;
                            pointerDown=None;
                        }
                        return;
                    }
                    if(!gridTarget && (pointerDown>=0 || pointerDown==Main) && Mathf.Abs(dx)>12)dragging=true;
                    if(dragging)
                    {
                        departing=-1;
                        float pitch=pointerDown>=0?.060f:.34f;
                        float next=dragStart-dx/Mathf.Max(64,cam.pixelWidth*pitch);
                        if(Count>1)
                        {
                            if(next<-.5f){next+=Count;dragStart+=Count;scroll+=Count;}
                            if(next>Count-.5f){next-=Count;dragStart-=Count;scroll-=Count;}
                        }
                        else next=0;
                        scrollVel=Mathf.Lerp(scrollVel,(next-scroll)/Mathf.Max(.005f,Time.unscaledDeltaTime),.5f);
                        scroll=next;
                    }
                    if(mouse.leftButton.wasReleasedThisFrame || !mouse.leftButton.isPressed)
                    {
                        mouseHeld=false;
                        if(dragging)
                        {
                            dragging=false;
                            scrollVel=Mathf.Clamp(scrollVel,-5,5);
                            int index=Mathf.RoundToInt(scroll+scrollVel*.075f);
                            Select((index+Count)%Count);
                            // The drag already brought the target into view.
                            departing=-1;
                            scroll+=Count*Mathf.Round((Index-scroll)/Count);
                        }
                        else if(under==pointerDown && (pointer-mouseDown).magnitude<16)
                        {
                            Contact(ray);
                            Activate(under);
                            contact=Vector2.zero;
                        }
                        pointerDown=None;
                    }
                }
            }
            var device=InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if(!device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis,out var axis) || Mathf.Abs(axis.x)<.32f)stickHeld=false;
            else if(!stickHeld && Mathf.Abs(axis.x)>.73f){stickHeld=true;Nudge(axis.x>0?1:-1);}
        }

        public void Step(Sample l,Sample r,bool press,float dt)
            => Step(l,r,press,dt,null);

        public void Step(Sample l,Sample r,bool press,float dt,Ray? gaze)
        {
            var fwd=eye.parent.InverseTransformDirection(eye.forward);
            left.Step(l,fwd,dt);right.Step(r,fwd,dt);
            dt=Mathf.Clamp(dt,.0001f,.05f);
            elapsed+=dt;
            swipeCool=Mathf.Max(0,swipeCool-dt);
            bool albumDrag=StepAlbumDrag(l,r,dt);
            if(!albumDrag && (stage==Stage.Collect || stage==Stage.Transforming))Steer(l,r,dt);
            bool hands=l.valid || r.valid;
            bool live=ActorLive;
            if(live && !actorWasLive)actorLiveAge=0;
            if(live)actorLiveAge+=dt;
            actorWasLive=live;
            // Require the deliberate raised-fist gesture; ignore the transition itself.
            bool fromLeft=left.fistDown && FistInView(l);
            bool fist=(!live || actorLiveAge>=.45f) && (fromLeft || (right.fistDown && FistInView(r)));
            bool timelineReady=(inside || ActorLive) && stage!=Stage.Transforming;
            if(StepTime(l,r,timelineReady && fist,fromLeft,dt))
            {
                previous=eye.position;
                return;
            }
            if(stage==Stage.Watch)
            {
                browseHold=Mathf.Max(0,browseHold-dt);
                if(elapsed<.22f && !albumDrag)Place();
                if(Ready)opening=Mathf.Min(1,opening+dt*1.6f);
                if(!albumDrag)
                {
                    BrowseHands(l,r,dt,gaze);
                    if(press && !UsingEyeGaze && hover==Spatial)Activate(Spatial);
                }
                if(stage==Stage.Watch)Layout(dt);
            }
            else if(stage==Stage.Browse)
            {
                browseHold=Mathf.Max(0,browseHold-dt);
                opening=Mathf.Min(1,opening+dt*2.4f);
                if(!albumDrag)
                {
                    BrowseHands(l,r,dt,gaze);
                    if(stage==Stage.Browse)
                    {
                        if(press && !UsingEyeGaze && hover==Spatial)Activate(Spatial);
                    }
                }
                if(stage==Stage.Browse)Layout(dt);
            }
            else if(stage==Stage.Collect || stage==Stage.Release)
            {
                if(Holding && stage==Stage.Collect)
                    elapsed=Mathf.Min(elapsed,OpenSeconds*.47f);
                float u=stage==Stage.Collect?Mathf.Clamp01(elapsed/OpenSeconds):1;
                Portal(u);
                if(u>=1 && stage==Stage.Collect){stage=Stage.Release;elapsed=0;}
                float a=Vector3.Dot(previous-sill,forward),b=DistanceToDoor;
                if(a<0 && b>=0)
                {
                    var p=Quaternion.Inverse(orientation)*(Vector3.Lerp(previous,eye.position,-a/(b-a))-sill);
                    if(Mathf.Abs(p.x)<.585f && p.y>.05f && p.y<2.27f)
                    {
                        Shader.SetGlobalVector(Gate,Vector4.zero);
                        ShowRoom(true);
                        root.gameObject.SetActive(false);
                        // Stop would unprepare the decoder, leaving a stale RT
                        // when the same album is summoned in the dorm.
                        foreach(var c in cards)if(c.player && c.player.isPlaying)c.player.Pause();
                        landing.SetActive(false);
                        roomCollision.SetActive(true);
                        Physics.SyncTransforms();
                        if(ownPass){SpatialPassthrough.SetEnabled(false);ownPass=false;}
                        inside=true;
                        stage=Stage.LookAround;
                        initial=eye.forward;
                        elapsed=0;
                        travel=0;
                    }
                }
            }
            else if(stage==Stage.LookAround)
            {
                travel=Mathf.Max(travel,Vector3.Angle(initial,eye.forward));
                if(left.pinchDown || right.pinchDown)
                {
                    stage=Stage.Room;
                    SummonInRoom();
                }
                else if((elapsed>3.1f && travel>32) || elapsed>7 || press)
                {
                    stage=Stage.Room;
                    elapsed=0;
                }
            }
            else if(stage==Stage.Room)
            {
                if(hands && (left.pinchDown || right.pinchDown) && swipeCool<=0)
                {
                    swipeCool=.2f;
                    SummonInRoom();
                }
                else if(press)SummonInRoom();
            }
            else if(stage==Stage.Transforming)
            {
                // The album remains in place and keeps playing while light is
                // drawn off the video, gathered and sent into the room.
                if(seq.particles)
                {
                    var fx=seq.particles;
                    fx.holdPortrait=Holding;
                    // Bring a held portrait just clear of the glass on the
                    // viewer's right, without shifting the short-tap trajectory.
                    fx.extractGatherPoint=bendPoint+steer+
                        (root.right*.245f-root.forward*.17f)*Mathf.SmoothStep(0,1,fx.PortraitWeight);
                }
                if(seq.phase==SplatFXMemoryCardSequence.Phase.Failed)
                {
                    stage=returnStage;
                    elapsed=0;
                    opening=1;
                    Layout(.001f);
                }
                else
                {
                    Layout(dt);
                    if(seq.phase==SplatFXMemoryCardSequence.Phase.Revealed)
                    {
                        stage=returnStage;
                        elapsed=0;
                        opening=1;
                        hover=None;
                        actorPaused=seq.actor!=null && !seq.actor.playing;
                    }
                }
            }
            else if(stage==Stage.Revealed)
            {
                if(hands && (left.pinchDown || right.pinchDown) && swipeCool<=0)
                {
                    swipeCool=.2f;
                    SummonInRoom();
                }
                else
                {
                    if(press)ToggleActorPause();
                }
            }
            if(stage!=Stage.Watch && stage!=Stage.Browse && filtered)ClearFocus();
            if(stage!=Stage.Watch && stage!=Stage.Browse && (leftPointer.active || rightPointer.active))
            {
                leftPointer.Hide();
                rightPointer.Hide();
            }
            previous=eye.position;
        }

        void OnDisable()
        {
            chromaHands?.SetActive(false);
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering-=DrawTimeGrade;
            ResetTimeline();
            ResetGaze();
            leftPointer?.Hide();
            rightPointer?.Hide();
            if(seq && seq.particles)seq.particles.holdPortrait=false;
            Shader.SetGlobalVector(Gate,Vector4.zero);
        }
        void OnDestroy()
        {
            chromaHands?.SetActive(false);
            if(ownPass)SpatialPassthrough.SetEnabled(false);
            if(cam && hasOriginalBackground)cam.backgroundColor=originalBackground;
            if(cam)ShowRoom(true);
            if(roomCollision)roomCollision.SetActive(true);
            if(jambMesh)Destroy(jambMesh);
            foreach(var c in cards)
            {
                if(c.player)c.player.Stop();
                if(c.rt){c.rt.Release();Destroy(c.rt);}
            }
            foreach(var mat in materials)if(mat)Destroy(mat);
        }
    }
}
