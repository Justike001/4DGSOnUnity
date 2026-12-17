#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using Phase = SplatFX.SplatFXMemoryCardSequence.Phase;
using Sample = SplatFX.DormHandInput.Sample;

namespace SplatFX
{
    // Desktop Play Mode only. No headset or runtime input is required.
    public sealed class DormMemoryProbe : MonoBehaviour
    {
        const string Folder = "Captures_Phase44/";
        DormMemory director;
        SplatFXMemoryCardSequence seq;
        Sample hand;
        string report = "";
        int failures;

        public static void Begin()
        {
            if (!Application.isPlaying || !FindAnyObjectByType<DormMemory>()) return;
            new GameObject("Dorm probe").AddComponent<DormMemoryProbe>();
        }

        void Check(string label,bool ok)
        {
            report += (ok ? "PASS " : "FAIL ")+label+"\n";
            if (!ok) failures++;
        }

        void MoveHand(int frames,bool pinch=false,bool fist=false,float dz=0)
        {
            for (int i=0;i<frames;i++)
            {
                hand.fist = fist;
                hand.pinch = pinch;
                hand.palm.z += dz;
                hand.tip = hand.palm+Vector3.forward*.08f;
                director.Respond(default,hand,1/72f);
            }
        }

        IEnumerator Capture(string name)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Folder+name+".png",tex.EncodeToPNG());
            Destroy(tex);
        }

        IEnumerator Start()
        {
            director = FindAnyObjectByType<DormMemory>();
            seq = director.GetComponent<SplatFXMemoryCardSequence>();
            var card = seq.card;
            var rig = FindAnyObjectByType<IthacaPlayerSafety>();
            var cc = rig.controller;
            Directory.CreateDirectory(Folder);
            report = SystemInfo.graphicsDeviceType+" / Desktop, synthetic hands / "+Screen.width+"x"+Screen.height+"\n";
            rig.ResetSpawn();
            seq.ResetToIdle();
            yield return new WaitForSecondsRealtime(1.85f);
            yield return Capture("01_Entry");
            Check("Poster visible, playback gated",card.interactable && !card.videoPlayer.isPlaying && !card.ShowingVideo);
            Vector3 start = rig.transform.position;
            for (int i=0;i<32;i++) { cc.Move(rig.transform.forward*.026f); yield return null; }
            Check("Walk through doorway",Vector3.Dot(rig.transform.position-start,rig.transform.forward)>.78f);
            yield return new WaitForSecondsRealtime(.45f);
            yield return Capture("02_Approach");

            director.enabled = false;
            hand = new Sample{valid=true,palm=new Vector3(.18f,-.24f,.47f)};
            // Floor tracking rigs may have a different camera offset.
            hand.palm += director.head.localPosition;
            MoveHand(20);
            var ped = new PointerEventData(EventSystem.current)
                {position=Camera.main.WorldToScreenPoint(card.transform.position)};
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(ped,hits);
            bool hit = hits.Count>0 && hits[0].gameObject==card.gameObject;
            Check("UI ray hits card",hit);
            if (hit) ExecuteEvents.ExecuteHierarchy(hits[0].gameObject,ped,ExecuteEvents.pointerClickHandler);
            else card.SimulateClick();
            MoveHand(46,true);
            yield return new WaitForSecondsRealtime(.86f);
            MoveHand(20,true);
            Check("Held selection cannot release",seq.phase==Phase.Preview);
            Check("Moving video in hand",card.ShowingVideo && card.videoPlayer.isPlaying && card.videoPlayer.frame>0);
            Check("Follows palm",Vector3.Distance(card.transform.position,director.head.parent.TransformPoint(hand.palm))<.19f);
            yield return Capture("03_InHand");
            MoveHand(20);
            MoveHand(1,true);
            Check("New pinch starts release",seq.phase==Phase.CardDissolving);
            float timeout = Time.realtimeSinceStartup+9;
            int index=4;
            foreach (float t in new[]{.34f,.64f,.95f,1.25f,1.57f,1.9f})
            {
                while (seq.elapsed<t && Time.realtimeSinceStartup<timeout) yield return null;
                yield return Capture(index++.ToString("00")+"_"+seq.phase);
            }
            while (seq.phase!=Phase.Revealed && Time.realtimeSinceStartup<timeout) yield return null;
            Check("Particle count "+seq.lastSpawnCount,seq.lastSpawnOk && seq.lastSpawnCount==seq.particleCount);
            Check("Actor active and particles cleared",seq.actor.playing && seq.actor.opacityScale>.99f &&
                card.IsHidden && seq.particles.ActiveParticleCount==0);
            MoveHand(30);
            yield return new WaitForSecondsRealtime(.35f);
            yield return Capture("10_Live");
            MoveHand(22,false,true);
            float frozen = seq.actor.time;
            yield return new WaitForSecondsRealtime(.45f);
            MoveHand(50,false,true);
            Check("Fist held pauses once, timeline frozen",!seq.actor.playing && Mathf.Approximately(frozen,seq.actor.time));
            yield return Capture("11_Paused");
            MoveHand(22);
            MoveHand(26,false,true);
            yield return new WaitForSecondsRealtime(.26f);
            Check("Second fist resumes",seq.actor.playing && !Mathf.Approximately(frozen,seq.actor.time));

            seq.ResetToIdle();
            MoveHand(120);
            Check("Reset back to poster",!seq.actor.playing && !card.ShowingVideo && card.interactable);
            hand.tip = director.head.parent.InverseTransformPoint(card.transform.position);
            director.Respond(default,hand,1/72f);
            Check("Index touch plays card",seq.phase==Phase.Preview);
            yield return new WaitForSecondsRealtime(.75f);
            MoveHand(55);
            MoveHand(10,false,false,.025f);
            MoveHand(16);
            Check("Forward throw releases",seq.phase==Phase.CardDissolving);
            timeout = Time.realtimeSinceStartup+6;
            while (seq.phase!=Phase.Revealed && Time.realtimeSinceStartup<timeout) yield return null;
            Check("Second reveal after throw",seq.actor.playing && seq.lastSpawnOk);
            seq.ResetToIdle();
            director.enabled = true;
            rig.ResetSpawn();
            File.WriteAllText(Folder+"report.txt",report+"Failures "+failures+"\n");
            Debug.Log(report);
            Destroy(gameObject);
        }
    }
}
#endif
