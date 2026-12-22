using UnityEngine;

namespace SplatFX
{
    public sealed partial class SpatialAlbum
    {
        [Header("Chroma hand passthrough (inside room)")]
        [Tooltip("Inside the 3DGS dorm, draw the tracked hands as a solid key-colour silhouette so PICO VST chroma key reveals the real hands only.")]
        public bool chromaHandsInRoom = true;
        [Tooltip("Millimetres shaved off the tracked hand silhouette so the keyed window stays inside the real hand, not the real room around it. ~2 mm covers the 3-4 px residual chroma bleed measured at ultra/HEVC 1296 per eye.")]
        [Range(0f, 8f)] public float chromaHandInsetMillimetres = 2f;

        ChromaHandMask chromaHands;

        void InitializeChromaHands()
        {
            chromaHands = ChromaHandMask.Ensure(gameObject, chromaKeyColor, chromaHandInsetMillimetres);
        }

        void UpdateChromaHands()
        {
            if (chromaHands == null) InitializeChromaHands();
            if (chromaHands == null) return;
            chromaHands.Configure(chromaKeyColor, chromaHandInsetMillimetres);
            bool on = chromaHandsInRoom && chromaKeyBackground && inside &&
                      Application.platform != RuntimePlatform.Android;
            chromaHands.SetActive(on);
        }
    }
}
