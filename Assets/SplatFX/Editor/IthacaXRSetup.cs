// ITHACA Phase 4.2 — XR Plugin Management / OpenXR setup for Windows Standalone PCVR.
//
// Design notes (see HANDOFF_PHASE42.md §1):
//  * The PICO Unity Integration SDK is an Android/APK toolkit (declared support stops at Unity 6.3)
//    and provides no Windows PCVR plugin. For PCVR streaming (PICO Connect) the supported path is
//    the standard Unity OpenXR plugin against whatever conformant runtime is active on the PC
//    (SteamVR in this machine's registry), so that is what this configures.
//  * Only the Standalone build target group is touched. Android loaders (PICO/OpenXR Android)
//    are deliberately left alone.
//  * Stereo rendering stays on Multi Pass, which is the fallback Unity documents and the mode
//    this round asks to provide for testing; single-pass instanced can be switched in the UI.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace SplatFX.Editor
{
    public static class IthacaXRSetup
    {
        const string OpenXRLoaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";

        // Interaction profiles worth enabling on a PC: the runtime only offers what it supports,
        // and PICO 4 controllers typically surface through SteamVR as Oculus Touch / Khronos Simple.
        static readonly string[] PreferredProfiles =
        {
            "OculusTouchControllerProfile",
            "MetaQuestTouchPlusControllerProfile",
            "MetaQuestTouchProControllerProfile",
            "KHRSimpleControllerProfile",
            "ValveIndexControllerProfile",
            "HTCViveControllerProfile",
            "MicrosoftMotionControllerProfile",
            "HPReverbG2ControllerProfile",
            "PalmPoseInteraction",
        };

        [MenuItem("SplatFX/Phase 4.2/0. Configure XR (OpenXR, Standalone)", priority = 419)]
        public static void ConfigureMenu()
        {
            Debug.Log(Configure());
        }

        public static string Configure()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[ITHACA 4.2] XR configuration");

            var settings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);
            if (settings == null)
            {
                // Creating the per-target settings asset is what the XR Management window does on first open.
                XRGeneralSettingsPerBuildTarget buildTargetSettings = null;
                EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out buildTargetSettings);
                if (buildTargetSettings == null)
                {
                    buildTargetSettings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    const string dir = "Assets/XR";
                    if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder("Assets", "XR");
                    AssetDatabase.CreateAsset(buildTargetSettings, $"{dir}/XRGeneralSettingsPerBuildTarget.asset");
                    EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, buildTargetSettings, true);
                }
                buildTargetSettings.SetSettingsForBuildTarget(BuildTargetGroup.Standalone,
                    ScriptableObject.CreateInstance<XRGeneralSettings>());
                settings = buildTargetSettings.SettingsForBuildTarget(BuildTargetGroup.Standalone);
                var manager = ScriptableObject.CreateInstance<XRManagerSettings>();
                manager.name = "Standalone Settings";
                AssetDatabase.AddObjectToAsset(manager, buildTargetSettings);
                settings.Manager = manager;
                EditorUtility.SetDirty(buildTargetSettings);
            }

            var mgr = settings.Manager;
            if (mgr == null)
            {
                mgr = ScriptableObject.CreateInstance<XRManagerSettings>();
                mgr.name = "Standalone Settings";
                AssetDatabase.AddObjectToAsset(mgr, settings);
                settings.Manager = mgr;
            }
            settings.InitManagerOnStart = true;

            bool assigned = XRPackageMetadataStore.AssignLoader(mgr, OpenXRLoaderType, BuildTargetGroup.Standalone);
            sb.AppendLine($"  OpenXR loader assigned to Standalone: {assigned}");
            if (!assigned)
            {
                sb.AppendLine("  ! AssignLoader failed — is the OpenXR package installed for this target?");
                sb.AppendLine("  loaders now: " + string.Join(", ", mgr.activeLoaders.Select(l => l?.GetType().Name ?? "null")));
            }
            else
            {
                sb.AppendLine("  loaders: " + string.Join(", ", mgr.activeLoaders.Select(l => l?.GetType().Name ?? "null")));
            }

            // Interaction profiles + HMD feature.
            var xrSettings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Standalone);
            if (xrSettings == null)
            {
                sb.AppendLine("  ! OpenXRSettings for Standalone not found");
            }
            else
            {
                xrSettings.renderMode = OpenXRSettings.RenderMode.MultiPass;
                int enabled = 0;
                foreach (var f in xrSettings.GetFeatures<OpenXRFeature>())
                {
                    if (f == null) continue;
                    string name = f.GetType().Name;
                    bool want = name == "OpenXRHmd" || PreferredProfiles.Contains(name);
                    if (want && !f.enabled)
                    {
                        f.enabled = true;
                        EditorUtility.SetDirty(f);
                        enabled++;
                    }
                }
                EditorUtility.SetDirty(xrSettings);
                sb.AppendLine($"  OpenXR render mode: {xrSettings.renderMode} (MultiPass = per-eye submit, documented fallback)");
                sb.AppendLine($"  features enabled this run: {enabled}");
                foreach (var f in xrSettings.GetFeatures<OpenXRFeature>())
                    if (f != null && f.enabled) sb.AppendLine("    + " + f.GetType().Name);
            }

            // Stereo rendering path for the Standalone player (MultiPass = per-eye submit).
            // Unity has no public setter for this, so the serialized ProjectSettings field is used.
            var psAssets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (psAssets != null && psAssets.Length > 0)
            {
                var pso = new SerializedObject(psAssets[0]);
                var stereo = pso.FindProperty("m_StereoRenderingPath");
                sb.AppendLine("  PlayerSettings.m_StereoRenderingPath = " + (stereo != null ? stereo.intValue : -1) + " (0 = Multi Pass)");
            }

            // XR must be allowed to initialise at runtime: XRSettings.asset holds a "VR Device Disabled" flag.
            var xrSettingsAsset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/XRSettings.asset");
            if (xrSettingsAsset != null && xrSettingsAsset.Length > 0)
            {
                var so = new SerializedObject(xrSettingsAsset[0]);
                sb.AppendLine("  XRSettings asset: " + xrSettingsAsset[0].name);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return sb.ToString();
        }

        [MenuItem("SplatFX/Phase 4.2/5. Report XR state", priority = 424)]
        public static void Report()
        {
            var sb = new System.Text.StringBuilder("[ITHACA 4.2] XR state\n");
            foreach (BuildTargetGroup g in new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android })
            {
                var s = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(g);
                sb.AppendLine($"{g}: settings={(s != null)} manager={(s?.Manager != null)} " +
                              $"loaders={(s?.Manager != null ? string.Join(",", s.Manager.activeLoaders.Select(l => l?.GetType().Name)) : "-")} " +
                              $"initOnStart={s?.InitManagerOnStart}");
            }
            var xs = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Standalone);
            if (xs != null)
            {
                sb.AppendLine("OpenXR(Standalone) renderMode=" + xs.renderMode + " depthSubmission=" + xs.depthSubmissionMode);
                sb.AppendLine("enabled features: " + string.Join(", ",
                    xs.GetFeatures<OpenXRFeature>().Where(f => f != null && f.enabled).Select(f => f.GetType().Name)));
            }
            sb.AppendLine("stereoPathField=" + PlayerSettings.stereoRenderingPath);
            Debug.Log(sb.ToString());
        }
    }
}
