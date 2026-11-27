// SplatFX - Diagnostics de buffer GPU (Gate A)
//
// A0 : aller-retour CPU pur (SetData / GetData sur uint[]).
// A1 : un kernel ecrit, dispatch immediat, lecture apres execution.
// A2 : deux kernels dans UN MEME CommandBuffer (reset + accumulation atomique).
// A4 : comparaison structurelle avec le chemin deja valide en Phase 1.5
//      (SplatFXCoverage : reset kernel + kernel a atomiques, meme buffer).
//
// Chaque methode renvoie une ligne de resultat avec les entiers REELS lus.
// Aucune conclusion du type "c'est un bug Unity" : on compare des nombres.

using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace SplatFX
{
    public static class SplatFXBufferProbe
    {
        const int kCount = 4;      // [0] scratch, [1] accumulateur, [2] n, [3] pad
        const int kStride = 4;

        static ComputeShader Load() => Resources.Load<ComputeShader>("SplatFXBufferProbe");

        static int Kernel(ComputeShader cs, string n) =>
            cs != null && cs.HasKernel(n) ? cs.FindKernel(n) : -1;

        static GraphicsBuffer NewBuffer() =>
            new GraphicsBuffer(GraphicsBuffer.Target.Structured, kCount, kStride) { name = "SplatFXProbeBuf" };

        static string Dump(GraphicsBuffer b, string label)
        {
            var d = new uint[kCount];
            b.GetData(d);
            return $"{label}: [{d[0]}, {d[1]}, {d[2]}, {d[3]}]";
        }

        // ---------------------------------------------------------------- A0
        public static string A0()
        {
            var sb = new StringBuilder();
            var b = NewBuffer();
            sb.AppendLine($"A0 buffer: count={b.count} stride={b.stride} target={b.target}");
            var w = new uint[] { 111u, 222u, 333u, 444u };
            b.SetData(w);
            sb.AppendLine(Dump(b, "A0 apres SetData"));
            var r = new uint[kCount];
            b.GetData(r);
            bool ok = r[0] == 111u && r[1] == 222u && r[2] == 333u && r[3] == 444u;
            sb.AppendLine("A0 => " + (ok ? "PASS" : "FAIL"));
            b.Dispose();
            return sb.ToString();
        }

        // ---------------------------------------------------------------- A1
        public static string A1()
        {
            var sb = new StringBuilder();
            var cs = Load();
            int k = Kernel(cs, "CSWriteValues");
            sb.AppendLine($"A1 shader={(cs != null)} kernel={k}");
            if (cs == null || k < 0) { sb.AppendLine("A1 => BLOCKED (shader/kernel)"); return sb.ToString(); }

            var b = NewBuffer();
            b.SetData(new uint[] { 0u, 0u, 0u, 0u });
            sb.AppendLine(Dump(b, "A1 avant"));

            cs.SetBuffer(k, "_Probe", b);
            cs.Dispatch(k, 1, 1, 1);          // dispatch immediat : soumis puis execute
            sb.AppendLine(Dump(b, "A1 apres Dispatch immediat"));

            var r = new uint[kCount];
            b.GetData(r);
            bool ok = r[0] == 42u && r[1] == 123456u;
            sb.AppendLine("A1 => " + (ok ? "PASS" : "FAIL"));
            b.Dispose();
            return sb.ToString();
        }

        // ---------------------------------------------------------------- A2
        public static string A2(uint n)
        {
            var sb = new StringBuilder();
            var cs = Load();
            int kReset = Kernel(cs, "CSReset");
            int kAdd = Kernel(cs, "CSAddN");
            sb.AppendLine($"A2 kernels reset={kReset} add={kAdd} n={n}");
            if (cs == null || kReset < 0 || kAdd < 0) { sb.AppendLine("A2 => BLOCKED (shader/kernel)"); return sb.ToString(); }

            var b = NewBuffer();
            b.SetData(new uint[] { 7u, 0u, n, 0u });
            sb.AppendLine(Dump(b, "A2 avant"));

            var cb = new CommandBuffer { name = "SplatFXProbeA2" };
            cb.SetComputeBufferParam(cs, kReset, "_Probe", b);
            cb.DispatchCompute(cs, kReset, 1, 1, 1);
            cb.SetComputeBufferParam(cs, kAdd, "_Probe", b);
            cb.DispatchCompute(cs, kAdd, 1, 1, 1);
            Graphics.ExecuteCommandBuffer(cb);      // soumission explicite
            cb.Release();
            sb.AppendLine(Dump(b, "A2 apres CommandBuffer"));

            var r = new uint[kCount];
            b.GetData(r);
            bool ok = r[0] == 0u && r[1] == n;
            sb.AppendLine($"A2 attendu: [0, {n}, {n}, 0]");
            sb.AppendLine("A2 => " + (ok ? "PASS" : "FAIL"));
            b.Dispose();
            return sb.ToString();
        }

        // ---------------------------------------------------------------- A2b
        // Meme chose mais avec UN SEUL kernel qui reset ET accumule, pour isoler
        // l'effet "deux kernels -> meme buffer".
        public static string A2b(uint n)
        {
            var sb = new StringBuilder();
            var cs = Load();
            int kAdd = Kernel(cs, "CSAddN");
            if (cs == null || kAdd < 0) { sb.AppendLine("A2b => BLOCKED"); return sb.ToString(); }

            var b = NewBuffer();
            b.SetData(new uint[] { 0u, 0u, n, 0u });

            var cb = new CommandBuffer { name = "SplatFXProbeA2b" };
            cb.SetComputeBufferParam(cs, kAdd, "_Probe", b);
            cb.DispatchCompute(cs, kAdd, 1, 1, 1);
            Graphics.ExecuteCommandBuffer(cb);
            cb.Release();

            var r = new uint[kCount];
            b.GetData(r);
            sb.AppendLine(Dump(b, "A2b apres 1 seul kernel"));
            sb.AppendLine("A2b attendu: [0, " + n + ", " + n + ", 0]  => " + (r[1] == n ? "PASS" : "FAIL"));
            b.Dispose();
            return sb.ToString();
        }

        // ---------------------------------------------------------------- A4
        // Le chemin SplatFXCoverage (Phase 1.5) fonctionne : reset kernel + kernel a
        // atomiques, MEME buffer, MEME CommandBuffer, relu ensuite avec des valeurs
        // sensees. On refait exactement cette forme ici, a l'identique, pour voir si
        // elle passe ou non dans le contexte actuel.
        public static string A4()
        {
            var sb = new StringBuilder();
            var cs = Load();
            int kReset = Kernel(cs, "CSReset");
            int kAdd = Kernel(cs, "CSAddN");
            if (cs == null || kReset < 0 || kAdd < 0) { sb.AppendLine("A4 => BLOCKED"); return sb.ToString(); }

            var b = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint)) { name = "SplatFXProbeCoverageLike" };
            b.SetData(new uint[] { 0u, 0u, 0u });

            // reproduit la forme exacte de CSResetCoverage -> CSMeasureCoverage
            var cb = new CommandBuffer { name = "SplatFXProbeA4" };
            cb.SetComputeBufferParam(cs, kReset, "_Probe", b);
            cb.DispatchCompute(cs, kReset, 1, 1, 1);
            cb.SetComputeBufferParam(cs, kAdd, "_Probe", b);
            cb.DispatchCompute(cs, kAdd, 1, 1, 1);
            Graphics.ExecuteCommandBuffer(cb);
            cb.Release();

            var d = new uint[3];
            b.GetData(d);
            sb.AppendLine($"A4 (forme coverage, 3 uints): [{d[0]}, {d[1]}, {d[2]}]  attendu [0, 0, 0] (n=0)");
            b.Dispose();

            // et la version avec n = 1000 pour avoir une valeur non nulle
            sb.AppendLine(A2(1000u));
            return sb.ToString();
        }
    }
}
