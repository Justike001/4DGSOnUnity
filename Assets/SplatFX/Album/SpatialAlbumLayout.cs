using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Video;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        sealed class Surface
        {
            public Transform t;
            public Material mat;
            public float hot;
            public bool Hits(Ray ray,out Vector3 local,float padY=0)
            {
                local=default;
                if(!t.gameObject.activeInHierarchy)return false;
                var plane=new Plane(t.forward,t.position);
                if(!plane.Raycast(ray,out float distance))return false;
                local=t.InverseTransformPoint(ray.GetPoint(distance));
                return Mathf.Abs(local.x)<.50f && Mathf.Abs(local.y)<.50f+padY;
            }
        }
        sealed class Card
        {
            public Surface image,tile;
            public RenderTexture rt;
            public Texture texture;
            public VideoPlayer player;
            public Vector4 crop=new Vector4(0,0,1,1);
            public float aspect;
            public bool ready,paused,release,pendingSeek;
            public double timeAtGrip,requestTime;
            public float seekCooldown;
            public Vector2 size;
        }
        readonly List<Card> cards=new List<Card>();
        readonly List<Material> materials=new List<Material>();
        Card Focused=>Count>0?cards[Index]:null;
        Surface spatial,tray,overview,backing,sillLight,jamb;
        Mesh jambMesh;
        float stripMix,stripVelocity,stripScroll,stripScrollVelocity,stripTarget;
        static float Ease(float a,float b,float t)=>Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,t));

        Surface Make(string name,Shader shader,int order)
        {
            return MakeUnder(root,name,shader,order);
        }

        Surface MakeUnder(Transform parent,string name,Shader shader,int order)
        {
            var o=GameObject.CreatePrimitive(PrimitiveType.Quad);
            o.name=name;
            o.transform.SetParent(parent,false);
            var col=o.GetComponent<Collider>();
            col.enabled=false;
            Destroy(col);
            var m=new Material(shader){name=name,renderQueue=order};
            m.SetFloat("_GlassAlpha",glassOpacity);
            var renderer=o.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            renderer.sharedMaterial=m;
            materials.Add(m);
            return new Surface{t=o.transform,mat=m};
        }

        void BuildGallery()
        {
            if(movie)AddCard(movie,null);
            if(movies!=null)
                foreach(var clip in movies)
                    if(clip && !cards.Exists(c=>c.player && c.player.clip==clip))AddCard(clip,null);
            if(photos!=null)
                foreach(var photo in photos)if(photo)AddCard(null,photo);
            backing=Make("Collection glass",dot,3004);
            leftPointer=new HandPointer(this,"Left");
            rightPointer=new HandPointer(this,"Right");
            spatial=Make("Spatial action",dot,3042);
            spatial.t.gameObject.SetActive(false);
            tray=Make("Transport",dot,3040);
            overview=Make("Overview",dot,3041);
            sillLight=Make("Threshold",dot,3003);
            jamb=Make("Doorway reveal",dot,3006);
            jambMesh=BuildReveal();
            jamb.t.GetComponent<MeshFilter>().sharedMesh=jambMesh;
            jamb.t.localPosition=Vector3.zero;
            jamb.t.gameObject.SetActive(false);
        }

        // Two rounded rectangular walls, with a narrow return around the back.
        // The front film surface draws the face and its moving bevel.
        static Mesh BuildReveal()
        {
            const int segments=18, count=4*(segments+1);
            var vertices=new List<Vector3>();
            var uv=new List<Vector2>();
            var triangles=new List<int>();
            for(int j=0;j<4;j++)
            {
                float r=.124f+(j>=2?.041f:0);
                float z=j==1||j==2?.070f:0;
                for(int k=0;k<count;k++)
                {
                    int quadrant=k/(segments+1);
                    float angle=(quadrant+(k%(segments+1))/(float)segments)*Mathf.PI*.5f;
                    float x=(quadrant==0||quadrant==3?1:-1)*(.61f-.124f);
                    float y=(quadrant<2?1:-1)*(1.135f-.124f);
                    vertices.Add(new Vector3(x+Mathf.Cos(angle)*r,y+Mathf.Sin(angle)*r,z));
                    uv.Add(new Vector2(k/(float)count,z/.07f));
                    if(j==0)continue;
                    int a=(j-1)*count+k,b=(j-1)*count+(k+1)%count;
                    triangles.AddRange(new[]{a,b,b+count,a,b+count,a+count});
                }
            }
            var mesh=new Mesh{name="Spatial album • bevel"};
            mesh.SetVertices(vertices);
            mesh.SetUVs(0,uv);
            mesh.SetTriangles(triangles,0);
            mesh.RecalculateBounds();
            return mesh;
        }

        void AddCard(VideoClip video,Texture2D photo)
        {
            string label=video?video.name:photo.name;
            var c=new Card{image=Make(label,glass,3010),tile=Make("Preview "+label,glass,3050)};
            cards.Add(c);
            if(video)
            {
                c.aspect=(float)video.width/Mathf.Max(1,video.height);
                // The actor is a vertical 608x1080 exposure inside a 1920-wide source.
                // Use its known clean aperture instead of scanning decoded frames on the CPU.
                if(video.name=="4dgs_test_qyh")
                {
                    c.crop=new Vector4(656f/1920,0,1264f/1920,1);
                    c.aspect=608f/1080;
                }
                c.rt=new RenderTexture(1280,720,0,RenderTextureFormat.ARGB32)
                    {name=label,useMipMap=true,autoGenerateMips=true,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear};
                c.rt.Create();
                c.texture=c.rt;
                // Keep the decoders independent of the visibility of the large panes.
                var host=new GameObject(label+" decoder");
                host.transform.SetParent(transform,false);
                var vp=c.player=host.AddComponent<VideoPlayer>();
                vp.playOnAwake=false;
                vp.isLooping=true;
                vp.clip=video;
                // Play the clip's original soundtrack through a 2D AudioSource so
                // it pauses/seeks together with the VideoPlayer.
                var audio=host.AddComponent<AudioSource>();
                audio.playOnAwake=false;
                audio.spatialBlend=0f;
                audio.volume=.8f;
                vp.audioOutputMode=VideoAudioOutputMode.AudioSource;
                vp.controlledAudioTrackCount=1;
                vp.EnableAudioTrack(0,true);
                vp.SetTargetAudioSource(0,audio);
                vp.renderMode=VideoRenderMode.RenderTexture;
                vp.targetTexture=c.rt;
                vp.frameReady+=(s,n)=>{ c.ready=true;s.sendFrameReadyEvents=false; };
                vp.errorReceived+=(_,msg)=>Debug.LogError(label+" album playback: "+msg);
            }
            else
            {
                c.texture=photo;
                c.ready=true;
                c.aspect=(float)photo.width/photo.height;
            }
            // Keep portraits at their native height with a soft extension at either side.
            float height=Mathf.Min(1.36f,2.42f/c.aspect);
            c.size=new Vector2(Mathf.Max(1.12f,c.aspect)*height,height);
            c.release=video && IsReleaseClip(video);
            c.tile.mat.mainTexture=c.image.mat.mainTexture=c.texture;
            c.tile.mat.SetVector("_Crop",c.crop);
            c.image.mat.SetVector("_Crop",c.crop);
        }

        int Hit(Ray ray,bool gaze=false)
        {
            if(Settled && spatial.Hits(ray,out var button) && button.sqrMagnitude<.25f)return Spatial;
            if(overview.Hits(ray,out _,gaze?.20f:0))return Overview;
            if(tray.Hits(ray,out var v,gaze?.065f:0))
            {
                float x=v.x*tray.t.localScale.x;
                if(x<-.495f)return Previous;
                if(x<-.38f)return Playback;
                if(x<-.266f)return Next;
                if(x>.48f)return More;
                seekPosition=Mathf.InverseLerp(-.226f,.426f,x);
                return Scrub;
            }
            for(int i=0;i<Count;i++)if(cards[i].tile.Hits(ray,out _) && Mathf.Abs(FilmX(i))<.72f)return i;
            if(gridTarget)
            {
                for(int i=0;i<Count;i++)if(cards[i].image.Hits(ray,out _))return i;
            }
            else if(Focused.image.Hits(ray,out _))return Main;
            return None;
        }

        void Decor(Surface s,int kind,Vector3 pos,float w,float h,float alpha,float hot)
        {
            if(alpha<.001f){s.t.gameObject.SetActive(false);return;}
            s.t.gameObject.SetActive(true);
            s.t.localPosition=pos;
            s.t.localScale=new Vector3(w,h,1);
            s.mat.mainTexture=Focused.texture;
            s.mat.SetVector("_Size",new Vector4(w,h,w*.5f-.004f,h*.5f-.004f));
            s.mat.SetVector("_State",new Vector4(alpha,kind,hot,grid));
        }

        void Picture(Surface s,Card card,Vector3 pos,Vector2 size,float opacity,float focus,float mini,
                     float controls,float morph=0,float aperture=0,float radius=.055f)
        {
            if(opacity<.001f){s.t.gameObject.SetActive(false);return;}
            s.t.gameObject.SetActive(true);
            float pad=mini>.5f?.0015f:Mathf.Lerp(.003f,.054f,morph);
            var plane=size+Vector2.one*(2*pad);
            s.t.localPosition=pos;
            s.t.localScale=new Vector3(plane.x,plane.y,1);
            float length=card.player?(float)card.player.clip.length:1;
            if(card==cards[0] && previewSeconds>.05f)length=Mathf.Min(length,previewSeconds);
            float playhead=card.player?Mathf.Clamp01((float)card.player.time/Mathf.Max(length,.01f)):0;
            s.mat.SetVector("_Size",new Vector4(plane.x,plane.y,size.x*.5f,size.y*.5f));
            s.mat.SetVector("_State",new Vector4(opacity,focus,s.hot,mini));
            s.mat.SetVector("_Film",new Vector4(card.aspect,playhead,card.paused?1:0,controls));
            s.mat.SetVector("_Gate",new Vector4(morph,aperture,Time.time,radius));
            // A local touch ripple never affects the thumbnails or changes
            // the pose/opacity of the album during the extraction.
            Vector4 ripple=Vector4.zero;
            if(Transforming && card==Focused && s==card.image)
            {
                var fx=seq.particles;
                var uv=fx.extractOrigin;
                ripple=new Vector4(fx.transitionTime/Mathf.Max(.05f,fx.extractStagger),1,uv.x,uv.y);
            }
            s.mat.SetVector("_Release",ripple);
            s.mat.SetVector("_Iris",Vector4.zero);
            s.mat.SetVector("_Lens",Vector4.zero);
        }

        float FilmX(float index)
        {
            float delta=index-stripScroll;
            delta-=Count*Mathf.Floor(delta/Count+.5f);
            float pitch=.161f;
            // The selected image opens out like a loupe, pushing its immediate
            // neighbours aside. The rest of the strip stays tightly spaced.
            return delta*pitch+Mathf.Sign(delta)*.123f*Ease(0,.93f,Mathf.Abs(delta));
        }

        void Controls(float dt,float alpha,float depart)
        {
            float k=1-Mathf.Exp(-18*dt);
            bool browse=!Player || pinnedStrip || dragging || browseHold>0 || hover>=0;
            stripMix=Mathf.SmoothDamp(stripMix,browse?1:0,ref stripVelocity,.132f,12,dt);
            if(dragging)
            {
                stripScroll=scroll+Count*Mathf.Round((stripTarget-scroll)/Count);
                stripScrollVelocity=0;
            }
            else stripScroll=Mathf.SmoothDamp(stripScroll,stripTarget,ref stripScrollVelocity,.154f,22,dt);
            float show=Ease(.05f,.94f,stripMix);
            float filmAlpha=(1-Ease(.0f,.6f,stripMix))*(1-grid);
            float rail=alpha*show*(1-grid);
            // A shallow arc in real space. The outer photos recede and fade
            // continuously across their width, without borders or a tray.
            for(int i=0;i<Count;i++)
            {
                var c=cards[i];
                var s=c.tile;
                s.hot=Mathf.Lerp(s.hot,hover==i?1:0,k);
                float x=FilmX(i);
                float selected=1-Ease(.02f,.238f,Mathf.Abs(x));
                float width=Mathf.Lerp(.148f,.302f,selected)+.007f*s.hot;
                float height=.217f+.015f*selected+.012f*s.hot;
                float y=-.818f-.052f*depart-.051f*(1-show)+.014f*s.hot;
                float z=-.072f-.035f*selected-.028f*s.hot+.073f*x*x;
                float opacity=rail*Ease(.07f,.49f,opening)*(c.ready?1:0);
                opacity*=1-Ease(.729f,.826f,Mathf.Abs(x));
                s.t.localRotation=Quaternion.Euler(0,-x*7,0);
                Picture(s,c,new Vector3(x,y,z),new Vector2(width,height),opacity,selected,1,x,0,0,.014f);
            }

            float filmY=-.676f-.057f*show-.046f*depart;
            float over=hover==Previous?-.552f:hover==Playback?-.437f:hover==Next?-.322f:hover==More?.544f:2;
            tray.hot=Mathf.Lerp(tray.hot,over<1?1:0,k);
            Decor(tray,0,new Vector3(0,filmY,-.081f),1.244f,.14f,filmAlpha*alpha,tray.hot);
            if(Player && filmAlpha>.001f)
            {
                double duration=Player.clip.length;
                if(Index==0 && previewSeconds>.05f)duration=System.Math.Min(duration,previewSeconds);
                float playhead=seekPreview>=0?seekPreview:Mathf.Clamp01((float)(Player.time/System.Math.Max(.01,duration)));
                tray.mat.SetVector("_Film",new Vector4(playhead,Paused || TimePaused?1:0,hover==Scrub?1:0,over));
            }
            overview.hot=Mathf.Lerp(overview.hot,hover==Overview?1:0,k);
            float gripY=Mathf.Lerp(Mathf.Lerp(-.808f,-1.001f,show),-.65f,grid);
            Decor(overview,1,new Vector3(0,gripY-.044f*depart,-.090f),.42f,.082f,alpha,overview.hot);
        }

        void Layout(float dt)
        {
            if(!dragging)
            {
                scroll=Mathf.SmoothDamp(scroll,Index,ref scrollVel,.147f,11,dt);
                if(Mathf.Abs(scroll-Index)<.0004f){scroll=Index;scrollVel=0;}
            }
            grid=Mathf.SmoothDamp(grid,gridTarget?1:0,ref gridSpeed,.172f,10,dt);
            if(departing>=0)
            {
                jump=Mathf.Min(1,jump+dt/.42f);
                if(jump>=1)departing=-1;
            }
            float alpha=Ease(0,1,opening);
            previewPulse=Mathf.Max(0,previewPulse-dt*1.6f);
            float pulse=Mathf.Sin(Mathf.PI*previewPulse);
            // In passthrough the large centre pane would hide the actor.
            // Move it aside once particles have left the source plane.
            if(!inside)
            {
                float goal=TargetFocused && (ActorLive || (Transforming && seq.elapsed>1.45f))?1:0;
                if(!Transforming || goal>0)dock=Mathf.Lerp(dock,goal,1-Mathf.Exp(-6*dt));
                root.position=anchor-root.right*(1.02f*dock);
                root.localScale=Vector3.one*(1-.46f*dock);
            }
            int columns=Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(Count*2)),1,4);
            int rows=(Count+columns-1)/columns;
            float pitch=Mathf.Min(2.36f/columns,1.16f/rows);
            Decor(backing,3,Vector3.forward*.037f,columns*pitch+.012f,rows*pitch+.012f,Ease(.38f,1,grid)*alpha,0);
            sillLight.t.gameObject.SetActive(false);
            jamb.t.gameObject.SetActive(false);
            for(int i=0;i<Count;i++)
            {
                var c=cards[i];
                bool current=i==Index;
                if(c.player && c.ready)
                {
                    bool play=current && !TimePaused && !c.paused && grid<.5f;
                    if(!play && c.player.isPlaying)c.player.Pause();
                    else if(play && !c.player.isPlaying && c.player.isPrepared)c.player.Play();
                    if(play && i==0 && previewSeconds>.05f && c.player.isPlaying && c.player.time>=previewSeconds)
                    {
                        // Windows Media Foundation may report an old timestamp on seek.
                        c.player.Stop();c.player.Play();
                    }
                }
                float delta=i-scroll;
                delta-=Count*Mathf.Round(delta/Count);
                int adjacent=(i+(delta<0?1:-1)+Count)%Count;
                if(departing>=0)
                {
                    float step=Ease(0,1,jump);
                    delta=current?jumpDirection*(1-step):i==departing?-jumpDirection*step:2;
                    adjacent=current?departing:Index;
                }
                float ad=Mathf.Abs(delta);
                var s=c.image;
                bool highlighted=gridTarget ? hover==i : current && !UsingEyeGaze && (hover==Main || hover==Playback);
                s.hot=Mathf.Lerp(s.hot,highlighted?1:0,1-Mathf.Exp(-14*dt));
                float focus=1-Ease(0,1,ad);
                float opacity=(1-Ease(.30f,1,ad))*alpha;
                float scale=(.92f+.08f*alpha)*(.845f+.155f*focus)+s.hot*.009f;
                float neighbour=cards[Mathf.Clamp(adjacent,0,Count-1)].size.x;
                float stride=(c.size.x+neighbour)*.475f+.025f;
                float x=Mathf.Clamp(delta,-1,1)*stride;
                Vector3 pos=new Vector3(x,-.042f*(1-alpha),.19f*(1-focus)+.12f*(1-alpha)-.014f*s.hot);
                if(current)pos.z-=.048f*pulse;
                Vector3 slot=new Vector3((i%columns-(columns-1)*.5f)*pitch,((rows-1)*.5f-i/columns)*pitch,-s.hot*.038f);
                float tile=gridTarget?Ease(.06f,.96f,grid):Ease(.21f,1,grid);
                if(!current && !dragging && ad>=1)
                {
                    pos=new Vector3(slot.x*.71f,slot.y*.72f,.10f);
                    scale=.18f;
                }
                var rot=Quaternion.Euler(0,-Mathf.Clamp(delta,-1,1)*12*(1-grid),0);
                s.t.localRotation=rot;
                var size=Vector2.Lerp(c.size*scale,Vector2.one*(pitch-.016f+.009f*s.hot),grid);
                var finalPos=Vector3.Lerp(pos,slot,grid);
                float controls=0;
                Picture(s,c,finalPos,size,c.ready?Mathf.Lerp(opacity,alpha,tile):0,
                    Mathf.Lerp(focus,current?1:.93f,grid),grid*.90f,controls,0,0,Mathf.Lerp(.092f,.018f,grid));
            }
            float quiet=Transforming?Ease(0,.33f,seq.elapsed)*(1-Ease(.78f,1,seq.elapsed/seq.TotalDuration)):0;
            Controls(dt,Ease(.2f,1,opening)*(1-quiet),quiet);
            var pane=Focused.image.t;
            spatial.hot=Mathf.Lerp(spatial.hot,hover==Spatial?1:0,1-Mathf.Exp(-18*dt));
            float diameter=.29f; // generous fixed hit disc, smaller visible glyph
            // Keep the complete target outside both media and transport, even
            // for vertical media and when the filmstrip expands.
            var corner=new Vector3(Mathf.Max(.98f,pane.localScale.x*.5f-.11f),
                Mathf.Min(-.84f,-pane.localScale.y*.5f-.16f),-.08f);
            float visible=Settled && !Transforming && (dock<.01f || TargetFocused) ? 1:0;
            Decor(spatial,8,corner,diameter,diameter,visible*alpha,spatial.hot);
            spatial.mat.SetVector("_Film",new Vector4(CanGenerate?1:0,pulse,0,0));
        }

        void Portal(float u)
        {
            // Contact -> optical ripple -> live aperture -> threshold. The
            // clipped 3DGS and the refracting media use one opening in metres.
            spatial.t.gameObject.SetActive(false);
            root.localScale=Vector3.one;
            root.position=anchor-approach*Ease(.38f,1,u);
            float depart=Ease(0,.19f,u);
            float grow=Ease(.22f,.85f,u);
            float open=Ease(.12f,.90f,u);
            float press=Mathf.Sin(Mathf.PI*Ease(0,.27f,u));
            float rebound=Mathf.Sin(Mathf.PI*Ease(.28f,.94f,u));
            var c=Focused;
            grid=0;
            Controls(.04f,1-depart,depart);
            backing.t.gameObject.SetActive(false);
            foreach(var other in cards)if(other!=c)other.image.t.gameObject.SetActive(false);
            var t=c.image.t;
            c.image.hot=0;
            t.localRotation=Quaternion.identity;
            const float h=2.27f;
            float width=Mathf.Lerp(c.size.x,1.22f,Ease(.27f,.81f,u));
            float height=Mathf.Lerp(c.size.y,h,grow);
            var size=new Vector2(width,height)*(1-.026f*press+.034f*rebound);
            float radius=Mathf.Lerp(.092f,.124f,grow);
            var pos=new Vector3(0,Mathf.Lerp(0,FloorY+h*.5f-anchor.y,grow),.08f*press-.14f*rebound);
            Picture(c.image,c,pos,size,1,1,0,0,grow,open,radius);

            Vector2 drag=new Vector2(Vector3.Dot(steer,root.right),steer.y);
            Vector2 hit=Vector2.Scale(portalHit,size)+drag;
            Vector2 bounds=size*.5f;
            hit.x=Mathf.Clamp(hit.x,-bounds.x*.78f,bounds.x*.78f);
            hit.y=Mathf.Clamp(hit.y,-bounds.y*.78f,bounds.y*.78f);
            Vector2 centre=hit*(1-open)*(1-open);
            float minExtent=Mathf.Min(bounds.x,bounds.y);
            // Start circular. First gain height, then open at the sides.
            float round=1-Ease(.08f,.81f,open);
            Vector2 aperture=Vector2.Lerp(bounds,Vector2.one*minExtent,round)*open;
            float bevel=Mathf.Lerp(radius,minExtent,round)*open;
            if(open>=1){aperture=bounds;bevel=radius;centre=Vector2.zero;}
            c.image.mat.SetVector("_Iris",new Vector4(centre.x,centre.y,aperture.x,aperture.y));
            c.image.mat.SetVector("_Lens",new Vector4(bevel,u,hit.x,hit.y));
            var origin=t.position+orientation*new Vector3(centre.x,centre.y,0);
            Shader.SetGlobalMatrix(WorldToGate,Matrix4x4.TRS(origin,orientation,Vector3.one).inverse);
            // Render a margin of the actual room beneath the moving film, so
            // the feathered edge can transmit parallax without leaking at the rim.
            float margin=Mathf.Min(.158f*Mathf.Sin(open*Mathf.PI),
                Mathf.Min(bounds.x-Mathf.Abs(centre.x)-aperture.x,bounds.y-Mathf.Abs(centre.y)-aperture.y));
            margin=Mathf.Max(0,margin);
            Shader.SetGlobalVector(Gate,new Vector4(aperture.x+margin,aperture.y+margin,bevel+margin,2));
            if(open>.0001f)ShowRoom(true);
            Decor(sillLight,4,new Vector3(0,FloorY-anchor.y+.004f,0),2.2f,2,Ease(.61f,.93f,u),0);
            sillLight.t.localRotation=Quaternion.Euler(90,0,0);
            float depth=Ease(.73f,.97f,u);
            jamb.t.gameObject.SetActive(depth>0);
            jamb.t.localPosition=pos;
            jamb.t.localScale=new Vector3(size.x/1.22f,size.y/h,.1f+.9f*depth);
            jamb.mat.SetVector("_State",new Vector4(depth,5,0,0));
        }
    }
}
