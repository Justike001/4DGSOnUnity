// SplatFX - Pilote de mesure du laboratoire temporel (Phase 4.1, §7)
//
// En Play Mode uniquement (FrameTimingManager ne renvoie rien hors frame reelle).
// Enchaine des configurations, laisse la sonde remplir sa fenetre, puis consigne
// une ligne par configuration dans un CSV.
//
// Les configurations repondent exactement aux questions posees :
//   - 1 / 2 / 3 / 5 tranches (A seul, A+B, A+2 echos, A+4 echos)
//   - sans decor puis avec le decor 3DGS statique
//   - tranches separees dans l'espace puis superposees (meme position)
//
// Rien n'est extrapole : chaque ligne est une moyenne sur measureFrames frames
// reelles, apres une periode de chauffe.

using System.Collections;
using System.Text;
using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Temporal Perf Driver")]
    [DisallowMultipleComponent]
    public class SplatTemporalPerfDriver : MonoBehaviour
    {
        public SplatTemporalLabPanel panel;
        public SplatTemporalPerfProbe probe;

        [Min(10)] public int warmupFrames = 45;
        [Min(10)] public int measureFrames = 150;
        public string csvPath = "Captures_Phase41/perf_phase41.csv";
        public bool runOnStart = false;

        [Header("Etat (lecture seule)")]
        public bool running;
        public int completed;
        public string log = "";

        StringBuilder _sb;

        void Start()
        {
            if (runOnStart) Begin();
        }

        public void Begin()
        {
            if (running) return;
            StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            running = true;
            _sb = new StringBuilder();
            _sb.AppendLine("=== Phase 4.1 - mesures ===");
            completed = 0;

            if (panel == null) panel = FindFirstObjectByType<SplatTemporalLabPanel>();
            if (probe == null) probe = FindFirstObjectByType<SplatTemporalPerfProbe>();
            if (panel == null || probe == null) { log = "REFERENCES MANQUANTES"; running = false; yield break; }

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(csvPath));
            if (System.IO.File.Exists(csvPath)) System.IO.File.Delete(csvPath);

            // La fenetre est pilotee explicitement (ResetWindow / PublishNow) : on desactive la
            // publication automatique pour qu'elle ne tombe jamais au milieu d'une mesure.
            probe.windowFrames = Mathf.Max(10000, measureFrames * 4);

            // Temps fige : chaque frame fait exactement le meme travail (comparaison honnete).
            panel.SetPlayingA(false);
            panel.SetPlayingB(false);
            panel.actorA.SetTime(0.5f);
            panel.SetEchoCount(0);
            panel.SetRoomVisible(false);
            yield return Warmup();

            // ---- 1 / 2 / 3 / 5 tranches, sans decor, tranches separees puis superposees ----
            yield return Config("1_instance_room_off", 0, false, new Vector3(0.55f, 0, 0));
            yield return Config("2_instances_room_off", 1, false, new Vector3(0.55f, 0, 0));
            yield return Config("3_instances_room_off", 2, false, new Vector3(0.55f, 0, 0));
            yield return Config("5_instances_room_off", 4, false, new Vector3(0.55f, 0, 0));
            yield return Config("5_instances_overlap_room_off", 4, false, Vector3.zero);

            // ---- avec decor 3DGS statique ----
            yield return Config("1_instance_room_on", 0, true, new Vector3(0.55f, 0, 0));
            yield return Config("2_instances_room_on", 1, true, new Vector3(0.55f, 0, 0));
            yield return Config("3_instances_room_on", 2, true, new Vector3(0.55f, 0, 0));
            yield return Config("5_instances_room_on", 4, true, new Vector3(0.55f, 0, 0));
            yield return Config("5_instances_overlap_room_on", 4, true, Vector3.zero);

            // remise a l'etat de repos
            panel.SetRoomVisible(false);
            panel.SetEchoCount(0);
            panel.SetMode(SplatTemporalLabPanel.LabMode.SingleActor);
            panel.SetPlayingA(true);

            log = _sb.ToString();
            Debug.Log("[SplatTemporalPerfDriver]\n" + log);
            running = false;
        }

        IEnumerator Config(string label, int echoCount, bool room, Vector3 offset)
        {
            panel.SetMode(echoCount > 0
                ? (offset.sqrMagnitude > 1e-6f ? SplatTemporalLabPanel.LabMode.SpatialTimeline : SplatTemporalLabPanel.LabMode.TemporalEcho)
                : SplatTemporalLabPanel.LabMode.SingleActor);
            panel.SetRoomVisible(room);
            panel.SetEchoCount(echoCount);
            panel.SetSpatialOffset(offset);
            panel.actorA.SetTime(0.5f);
            panel.SetPlayingA(false);
            if (echoCount > 0) panel.echo.paused = false;

            yield return Warmup();

            // Fenetre propre : aucune frame de la configuration precedente ne doit entrer dans la moyenne.
            probe.ResetWindow();
            for (int i = 0; i < measureFrames; ++i) yield return null;
            probe.PublishNow();

            string row = probe.ToCsvRow(label);
            SplatTemporalPerfProbe.AppendCsv(csvPath, row);
            _sb.AppendLine(row);
            ++completed;
        }

        IEnumerator Warmup()
        {
            for (int i = 0; i < warmupFrames; ++i) yield return null;
        }
    }
}
