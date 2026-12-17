// SplatFX Phase 4.3 — Video card for the Memory Card interaction.
//
// The card is a world-space uGUI canvas (layer XRInteractable) so the existing
// XR Rig Near-Far Interactor UI ray (trigger / pinch) can click it exactly like
// the Phase 4.2 lab panel. It plays the source video loop on a RenderTexture,
// keeps a poster for edit mode, exposes hover/click pointer handlers, a dissolve
// animation (custom UI shader + CanvasGroup fade) and CPU sampling used by the
// card -> particles transition.
//
// The raw video is 1920x1080 with a 608x1080 portrait clip centered between
// black bars. `sourceUvRect` crops to the real content (no re-encode, source
// file untouched). The poster is pre-cropped to the same portrait region.

using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.Video;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Video Card")]
    [DisallowMultipleComponent]
    public class SplatFXVideoCard : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        [Header("Video")]
        public VideoPlayer videoPlayer;
        public VideoClip videoClip;
        public RenderTexture targetTexture;
        [Tooltip("Repli si aucun VideoClip n'est assigné (lecture depuis le disque, éditeur uniquement).")]
        public string fallbackUrl = "Assets/Video/4dgs_test_qyh.mp4";
        public bool loop = true;
        public bool waitForTap;
        bool _requested;
        public Material FaceMaterial => _runtimeMat;
        public bool ShowingVideo => !_posterShown;
        public PointerEventData LastPointer { get; private set; }

        [Header("RawImages")]
        public RawImage videoImage;
        public RawImage posterImage;
        public CanvasGroup canvasGroup;
        [Tooltip("RectTransform de la surface vidéo (utilisée pour échantillonner les positions monde).")]
        public RectTransform faceRect;

        [Header("Source frame")]
        [Tooltip("Région normalisée du frame source montrée par la carte (x,y,w,h).")]
        public Rect sourceUvRect = new Rect(0.341667f, 0f, 0.316667f, 1f);

        [Header("Dissolve / hover")]
        public Material dissolveMaterial;
        public float hoverScale = 1.035f;
        public float hoverLerp = 14f;
        [Range(0.001f, 0.3f)] public float dissolveEdgeWidth = 0.07f;
        public Color dissolveEdgeColor = new Color(0.65f, 0.92f, 1f, 1f);
        [Range(0f, 4f)] public float dissolveEdgeIntensity = 1.4f;
        [Range(0f, 1f)] public float canvasFadeStart = 0.72f;

        [Header("State (read-only)")]
        public bool pointerOver;
        public bool interactable = true;
        [Range(0f, 1f)] public float dissolve;
        public bool videoReady;
        public bool videoPlaying;

        public event Action Clicked;

        Material _runtimeMat;
        Vector3 _baseScale;
        bool _eventsBound;
        bool _posterShown = true;
        Texture2D _frameTexture;
        static readonly int kDissolve = Shader.PropertyToID("_Dissolve");
        static readonly int kEdgeWidth = Shader.PropertyToID("_EdgeWidth");
        static readonly int kEdgeColor = Shader.PropertyToID("_EdgeColor");
        static readonly int kEdgeIntensity = Shader.PropertyToID("_EdgeIntensity");

        public bool VideoPrepared => videoPlayer != null && videoPlayer.isPrepared;
        public bool IsHidden => !gameObject.activeSelf;

        void Awake()
        {
            if (canvasGroup == null) canvasGroup = GetComponent<CanvasGroup>();
            _baseScale = transform.localScale;
            if (dissolveMaterial != null)
            {
                _runtimeMat = new Material(dissolveMaterial) { name = "CardDissolve_Runtime" };
                if (videoImage != null) videoImage.material = _runtimeMat;
                if (posterImage != null) posterImage.material = _runtimeMat;
            }
            if (videoImage != null)
            {
                videoImage.raycastTarget = false;
                videoImage.uvRect = sourceUvRect;
            }
            if (posterImage != null) posterImage.raycastTarget = false;
            if (faceRect == null && videoImage != null) faceRect = videoImage.rectTransform;
            ApplyState(showVideo: false);
        }

        void OnEnable()
        {
            BindVideoEvents();
        }

        void Start()
        {
            if (Application.isPlaying) SetupVideo();
        }

        void OnDisable()
        {
            UnbindVideoEvents();
            videoPlaying = false;
        }

        void OnDestroy()
        {
            UnbindVideoEvents();
            if (_runtimeMat != null) Destroy(_runtimeMat);
            if (_frameTexture != null) Destroy(_frameTexture);
        }

        void BindVideoEvents()
        {
            if (videoPlayer == null || _eventsBound) return;
            videoPlayer.prepareCompleted += OnPrepareCompleted;
            videoPlayer.frameReady += OnFrameReady;
            videoPlayer.errorReceived += OnVideoError;
            _eventsBound = true;
        }

        void UnbindVideoEvents()
        {
            if (videoPlayer == null || !_eventsBound) return;
            videoPlayer.prepareCompleted -= OnPrepareCompleted;
            videoPlayer.frameReady -= OnFrameReady;
            videoPlayer.errorReceived -= OnVideoError;
            _eventsBound = false;
        }

        void SetupVideo()
        {
            if (videoPlayer == null) return;
            BindVideoEvents();
            _requested = !waitForTap;
            videoReady = false;
            videoPlaying = false;
            _posterShown = true;

            videoPlayer.playOnAwake = false;
            videoPlayer.isLooping = loop;
            videoPlayer.waitForFirstFrame = true;
            videoPlayer.skipOnDrop = true;
            videoPlayer.audioOutputMode = VideoAudioOutputMode.None;
            videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            videoPlayer.targetTexture = targetTexture;
            videoPlayer.sendFrameReadyEvents = true;

            if (videoClip != null)
            {
                videoPlayer.source = VideoSource.VideoClip;
                videoPlayer.clip = videoClip;
                videoPlayer.Prepare();
            }
            else if (!string.IsNullOrEmpty(fallbackUrl))
            {
                videoPlayer.source = VideoSource.Url;
                videoPlayer.url = fallbackUrl;
                videoPlayer.Prepare();
            }
            else
            {
                Debug.LogWarning("[SplatFX] VideoCard: aucun VideoClip ni fallbackUrl.");
            }
            ApplyState(showVideo: false);
        }

        void OnPrepareCompleted(VideoPlayer source)
        {
            videoReady = true;
            if (videoPlayer != null && videoPlayer.targetTexture != null)
                videoPlayer.targetTexture = targetTexture != null ? targetTexture : videoPlayer.targetTexture;
            if (_requested) PlayPrepared();
            if (videoImage != null && targetTexture != null) videoImage.texture = targetTexture;
        }

        public void PlayInHand()
        {
            _requested = true;
            if (VideoPrepared) PlayPrepared();
        }

        void PlayPrepared()
        {
            videoPlayer.sendFrameReadyEvents = true;
            videoPlayer.Play();
            videoPlaying = true;
        }

        public void FreezeFrame()
        {
            _requested = false;
            if (videoPlayer != null && videoPlayer.isPlaying) videoPlayer.Pause();
        }

        void OnFrameReady(VideoPlayer source, long frameIdx)
        {
            if (videoPlayer == null) return;
            videoReady = true;
            if (source != null)
            {
                source.sendFrameReadyEvents = false;
                if (_requested && _posterShown) ApplyState(showVideo: true);
            }
        }

        void OnVideoError(VideoPlayer source, string message)
        {
            Debug.LogWarning("[SplatFX] VideoCard: erreur VideoPlayer — " + message);
        }

        void ApplyState(bool showVideo)
        {
            _posterShown = !showVideo;
            if (posterImage != null) posterImage.enabled = !showVideo;
            if (videoImage != null)
            {
                videoImage.enabled = showVideo;
                if (showVideo && targetTexture != null) videoImage.texture = targetTexture;
                videoImage.uvRect = sourceUvRect;
            }
        }

        /// <summary>Relance la vidéo depuis le début (ou la prépare si ce n'est pas encore fait).</summary>
        public void RestartVideo()
        {
            if (!Application.isPlaying || videoPlayer == null) return;
            _posterShown = true;
            if (videoImage != null && targetTexture != null) videoImage.texture = targetTexture;
            if (videoPlayer.isPrepared)
            {
                videoPlayer.Stop();
                videoPlayer.frame = 0;
                videoPlayer.time = 0.0;
                if (videoImage != null) videoImage.enabled = true;
                if (posterImage != null) posterImage.enabled = false;
                _posterShown = false;
                videoPlayer.Play();
                videoPlaying = true;
                videoReady = true;
            }
            else
            {
                videoPlayer.Prepare();
                ApplyState(showVideo: false);
            }
        }

        /// <summary>Affiche la carte dans son état initial (dissolve 0, cliquable).</summary>
        public void ShowCard()
        {
            gameObject.SetActive(true);
            pointerOver = false;
            dissolve = 0f;
            SetInteractable(true);
            SetDissolve(0f);
            if (waitForTap)
            {
                videoPlayer.Stop();
                SetupVideo();
            }
            else RestartVideo();
        }

        /// <summary>Masque complètement la carte (après dissolution).</summary>
        public void HideCard()
        {
            SetInteractable(false);
            pointerOver = false;
            gameObject.SetActive(false);
            transform.localScale = _baseScale;
            videoPlaying = false;
        }

        public void SetInteractable(bool value)
        {
            interactable = value;
            if (canvasGroup != null) canvasGroup.blocksRaycasts = value;
        }

        public void SetDissolve(float t)
        {
            dissolve = Mathf.Clamp01(t);
            if (_runtimeMat != null)
            {
                _runtimeMat.SetFloat(kDissolve, dissolve);
                _runtimeMat.SetFloat(kEdgeWidth, dissolveEdgeWidth);
                _runtimeMat.SetColor(kEdgeColor, dissolveEdgeColor);
                _runtimeMat.SetFloat(kEdgeIntensity, dissolveEdgeIntensity);
            }
            if (canvasGroup != null)
            {
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(canvasFadeStart, 1f, dissolve));
                canvasGroup.alpha = a;
            }
        }

        void Update()
        {
            if (!Application.isPlaying) return;
            if (waitForTap) { videoPlaying = videoPlayer.isPlaying; return; }
            float target = (pointerOver && interactable) ? hoverScale : 1f;
            float k = 1f - Mathf.Exp(-Mathf.Max(0.01f, hoverLerp) * Mathf.Min(Time.unscaledDeltaTime, 0.05f));
            float s = Mathf.Lerp(transform.localScale.x / Mathf.Max(_baseScale.x, 1e-9f), target, k);
            transform.localScale = _baseScale * s;
            if (videoPlayer != null) videoPlaying = videoPlayer.isPlaying;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (interactable) pointerOver = true;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            pointerOver = false;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (!interactable) return;
            LastPointer = eventData;
            Clicked?.Invoke();
        }

        /// <summary>Injection programmatique (tests / clavier) passant par le même chemin que le clic UI.</summary>
        public void SimulateClick()
        {
            LastPointer = null;
            if (interactable) Clicked?.Invoke();
        }

        /// <summary>
        /// Construit `count` échantillons monde répartis sur la surface visible de la carte.
        /// La couleur est lue dans l'image vidéo courante (RenderTexture) ou, à défaut,
        /// dans le poster (éditeur / vidéo pas encore prête). Un seul readback CPU au clic.
        /// </summary>
        public SplatFXParticleBridge.CardSample[] BuildParticleSamples(int count)
        {
            count = Mathf.Clamp(count, 1, 100000);
            RectTransform rect = faceRect != null ? faceRect : (videoImage != null ? videoImage.rectTransform : null);
            if (rect == null)
            {
                Debug.LogError("[SplatFX] VideoCard.BuildParticleSamples: faceRect manquant.");
                return Array.Empty<SplatFXParticleBridge.CardSample>();
            }

            Texture2D tex = null;
            int tw = 0, th = 0;
            Rect uvCrop;

            if (Application.isPlaying && videoReady && targetTexture != null && targetTexture.IsCreated())
            {
                tw = targetTexture.width;
                th = targetTexture.height;
                if (_frameTexture == null || _frameTexture.width != tw || _frameTexture.height != th)
                {
                    if (_frameTexture != null) Destroy(_frameTexture);
                    _frameTexture = new Texture2D(tw, th, TextureFormat.RGBA32, false, false) { name = "CardFrameReadback" };
                }
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = targetTexture;
                _frameTexture.ReadPixels(new Rect(0, 0, tw, th), 0, 0, false);
                _frameTexture.Apply(false, false);
                RenderTexture.active = prev;
                tex = _frameTexture;
                uvCrop = sourceUvRect;
            }
            else if (posterImage != null && posterImage.texture is Texture2D pt)
            {
                tex = pt;
                tw = pt.width;
                th = pt.height;
                uvCrop = new Rect(0f, 0f, 1f, 1f); // poster déjà recadré
            }
            else
            {
                Debug.LogError("[SplatFX] VideoCard.BuildParticleSamples: ni frame vidéo ni poster exploitable.");
                return Array.Empty<SplatFXParticleBridge.CardSample>();
            }

            float visibleW = Mathf.Max(1e-4f, uvCrop.width * tw);
            float visibleH = Mathf.Max(1e-4f, uvCrop.height * th);
            float aspect = visibleW / visibleH;
            int cols = Mathf.Max(1, Mathf.RoundToInt(Mathf.Sqrt(count * aspect)));
            int rows = Mathf.Max(1, Mathf.CeilToInt((float)count / cols));
            var samples = new SplatFXParticleBridge.CardSample[count];
            Rect r = rect.rect;
            Vector3 pivot = rect.pivot;
            // Le canvas monde est en unités UI (ex. 520 x 925) ; TransformPoint donne le monde.
            for (int i = 0; i < count; i++)
            {
                int cx = i % cols;
                int cy = i / cols;
                float jx = Hash01((uint)(i * 2 + 1));
                float jy = Hash01((uint)(i * 2 + 2));
                float u = Mathf.Clamp01((cx + 0.15f + 0.7f * jx) / cols);
                float v = Mathf.Clamp01((cy + 0.15f + 0.7f * jy) / rows);
                int px = Mathf.Clamp((int)((uvCrop.x + u * uvCrop.width) * tw), 0, tw - 1);
                int py = Mathf.Clamp((int)((uvCrop.y + v * uvCrop.height) * th), 0, th - 1);
                Color c = tex.GetPixel(px, py);
                // Le particle shader travaille en linéaire (comme les couleurs du snapshot 4DGS).
                // Les pixels lus dans la RenderTexture/poster sont sRGB : on les convertit pour
                // retrouver les couleurs de la carte au lieu d'un nuage délavé.
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) c = c.linear;
                c.a = 1f;
                // Coordonnées locales du RectTransform (pivot inclus) :
                // x = (u - pivot.x) * width ; y = (v - pivot.y) * height.
                Vector3 local = new Vector3((u - pivot.x) * r.width, (v - pivot.y) * r.height, 0f);
                samples[i] = new SplatFXParticleBridge.CardSample
                {
                    position = rect.TransformPoint(local),
                    color = c,
                };
            }
            return samples;
        }

        static float Hash01(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du;
            x ^= x >> 15; x *= 0x846ca68bu;
            x ^= x >> 16;
            return (x & 0xFFFFFFu) / 16777215f;
        }
    }
}
