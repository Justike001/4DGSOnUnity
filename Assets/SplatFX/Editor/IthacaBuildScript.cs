// ITHACA Phase 4.2 — Windows x64 development build.
//
// Produces Build/ITHACA_PCVRLab/ITHACA_PCVRLab.exe (Development + script debugging off by default,
// so the FPS/GPU readouts and the physics validation harness are available without the overhead
// of a profiler-attached player).
//
// The PICO Unity Integration SDK is intentionally NOT used here: it is an Android/APK toolkit and
// has no Windows PCVR plugin. The build targets the standard Unity OpenXR runtime, which is what
// PICO Connect / SteamVR stream through (see HANDOFF_PHASE42.md §1).

using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SplatFX.Editor
{
    public static class IthacaBuildScript
    {
        public const string ScenePath = "Assets/SplatFX/Scenes/ITHACA_PCVRLab.unity";
        public const string OutputDir = "Build/ITHACA_PCVRLab";
        public const string ExeName = "ITHACA_PCVRLab.exe";

        [MenuItem("SplatFX/Phase 4.2/6. Add scene to build settings", priority = 425)]
        public static void RegisterScene()
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.All(s => s.path != ScenePath))
            {
                scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
                EditorBuildSettings.scenes = scenes.ToArray();
                Debug.Log("[ITHACA 4.2] scene added to build settings: " + ScenePath);
            }
        }

        [MenuItem("SplatFX/Phase 4.2/7. Build Windows x64 (Development)", priority = 426)]
        public static void BuildWindows64() => BuildWindows64To(OutputDir);

        [MenuItem("SplatFX/Phase 4.2.1/6. Build Windows x64 (Development, v4.2.1)", priority = 436)]
        public static void BuildWindows64P421() => BuildWindows64To("Build/ITHACA_PCVRLab_P421");

        public static void BuildWindows64To(string outDir)
        {
            RegisterScene();
            Directory.CreateDirectory(outDir);
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(outDir, ExeName).Replace('\\', '/'),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var sum = report.summary;
            Debug.Log($"[ITHACA] Build {sum.result}: {sum.totalSize / (1024f * 1024f):F1} MB, " +
                      $"errors={sum.totalErrors} warnings={sum.totalWarnings} -> {sum.outputPath}");
            if (sum.result != BuildResult.Succeeded)
                throw new Exception("Build failed: " + sum.result);
        }

        /// <summary>Headless entry point for the CLI build wrapper.</summary>
        public static void BuildHeadless() => BuildWindows64();
    }
}
