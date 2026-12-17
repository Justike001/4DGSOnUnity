using System;
using System.Reflection;
using UnityEngine;

namespace SplatFX
{
    /// <summary>
    /// Colour passthrough bridge. The PICO OpenXR SDK is optional: when its
    /// PassthroughFeature type is loaded (Android build with the PICO OpenXR plugin and
    /// the OpenXR Passthrough feature enabled) we switch video see-through on. On a PC,
    /// in the Editor, or in a build without the PICO plugin this is a silent no-op, so
    /// the same scene keeps rendering over a transparent background everywhere.
    /// </summary>
    public static class SpatialPassthrough
    {
        const string kPicoFeatureType = "Unity.XR.OpenXR.Features.PICOSupport.PassthroughFeature";
        static bool s_Resolved;
        static Type s_Type;
        static PropertyInfo s_Enabled;
        static MethodInfo s_Supported;

        /// <summary>True when passthrough was switched on by this helper.</summary>
        public static bool Active { get; private set; }
        /// <summary>True when the PICO OpenXR passthrough feature type is present.</summary>
        public static bool Available => Resolve();

        public static bool SetEnabled(bool on)
        {
            if (!Resolve())
            {
                Active = false;
                return false;
            }
            try
            {
                if (on)
                {
                    bool supported = true;
                    if (s_Supported != null)
                    {
                        try { supported = (bool)s_Supported.Invoke(null, null); }
                        catch { supported = true; }
                    }
                    if (!supported)
                    {
                        Debug.Log("[SplatFX] PICO OpenXR passthrough is not supported on this device/runtime.");
                        Active = false;
                        return false;
                    }
                    s_Enabled.SetValue(null, true, null);
                    Active = s_Enabled.GetValue(null, null) is bool b && b;
                    Debug.Log("[SplatFX] Colour passthrough requested: " + Active);
                    return Active;
                }
                s_Enabled.SetValue(null, false, null);
                Active = s_Enabled.GetValue(null, null) is bool still && still;
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SplatFX] PICO passthrough unavailable: " + e.Message);
                Active = false;
                return false;
            }
        }

        static bool Resolve()
        {
            if (s_Resolved) return s_Type != null;
            s_Resolved = true;
            s_Type = Type.GetType(kPicoFeatureType, false);
            if (s_Type == null)
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    s_Type = assembly.GetType(kPicoFeatureType, false);
                    if (s_Type != null) break;
                }
            }
            if (s_Type == null) return false;
            s_Enabled = s_Type.GetProperty("EnableVideoSeeThrough",
                BindingFlags.Public | BindingFlags.Static);
            s_Supported = s_Type.GetMethod("IsPassthroughSupported",
                BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (s_Enabled == null || !s_Enabled.CanWrite)
            {
                s_Type = null;
                return false;
            }
            return true;
        }
    }
}
