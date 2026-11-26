// SplatFX - Camera orbitale pour le playground
//
//   clic droit + glisser  -> orbite autour du point de focus
//   clic milieu + glisser -> panoramique
//   molette               -> zoom (distance au focus)
//
// ENTREE : evenements de OnGUI (Event.current), comme SplatFXHand, pour ne dependre
// d'aucun backend d'entree (le projet est sur le nouveau systeme, ou UnityEngine.Input
// leve une exception) et fonctionner en edition comme en Play.
//
// Se desactive proprement (OnDisable restaure la pose d'entree) pour ne pas
// perturber une capture automatique : mettre interactive = false.

using UnityEngine;

namespace SplatFX
{
    [AddComponentMenu("SplatFX/SplatFX Orbit Camera")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class SplatFXOrbitCamera : MonoBehaviour
    {
        [Tooltip("Point vise. Vide : Focus Point.")]
        public Transform focus;

        [Tooltip("Position du point de focus en monde (si Focus est vide).")]
        public Vector3 focusPoint = new Vector3(3.35f, 1.0f, 3.2f);

        [Tooltip("Distance initiale a la cible.")]
        [Min(0.1f)] public float distance = 2.2f;

        [Min(0.1f)] public float minDistance = 0.4f;
        public float maxDistance = 12f;

        [Tooltip("Sensibilite de l'orbite (degres par pixel de souris).")]
        public float orbitSpeed = 0.35f;

        [Tooltip("Sensibilite du panoramique (metres par pixel, par metre de distance).")]
        public float panSpeed = 0.0016f;

        [Tooltip("Sensibilite du zoom (fraction par cran de molette).")]
        public float zoomSpeed = 0.12f;

        [Tooltip("Desactiver pour figer la camera (captures automatiques).")]
        public bool interactive = true;

        public float yaw = 35f;
        public float pitch = 8f;

        Vector3 _focusPos;
        Vector3 _panOffset;

        int _dragButton = -1;

        Vector3 SavedPosition;
        Quaternion SavedRotation;

        void OnEnable()
        {
            SavedPosition = transform.position;
            SavedRotation = transform.rotation;
            // Reprendre la pose courante au lieu de la reinitialiser.
            SyncAnglesFromTransform();
        }

        void OnDisable() => transform.SetPositionAndRotation(SavedPosition, SavedRotation);

        public void SetFocus(Vector3 worldPoint)
        {
            _panOffset = Vector3.zero;
            _focusPos = worldPoint;
            ApplyNow();
        }

        /// <summary>Recadre sur une cible en conservant la pose courante.</summary>
        public void ResetView(Transform target)
        {
            focus = target;
            _panOffset = Vector3.zero;
            SyncAnglesFromTransform();
        }

        void SyncAnglesFromTransform()
        {
            _focusPos = FocusPosition();
            Vector3 dir = transform.position - _focusPos;
            float d = dir.magnitude;
            if (d > 1e-3f)
            {
                distance = Mathf.Clamp(d, minDistance, maxDistance);
                Vector3 fwd = dir / d;
                // La camera REGARDE vers le focus : son axe de visee vaut -dir.
                // ApplyNow reconstruit la position par -forward * distance, d'ou le
                // signe ; sans lui, le premier glisser ferait pivoter la camera de
                // 180 degres autour de la cible.
                pitch = Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
                yaw = Mathf.Atan2(-fwd.x, -fwd.z) * Mathf.Rad2Deg;
            }
            ApplyNow();
        }

        Vector3 FocusPosition() => focus != null ? focus.position : focusPoint;

        void OnGUI()
        {
            if (!interactive) return;
            var e = Event.current;
            if (e == null) return;
            if (SplatFXHand.PointerOverUI) return;

            switch (e.type)
            {
                case EventType.MouseDown:
                    if (e.button == 1 || e.button == 2)
                    {
                        _dragButton = e.button;
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (e.button != _dragButton) return;
                    if (e.button == 1)
                    {
                        yaw += e.delta.x * orbitSpeed;
                        pitch -= e.delta.y * orbitSpeed;
                        pitch = Mathf.Clamp(pitch, -80f, 80f);
                    }
                    else if (e.button == 2)
                    {
                        float s = panSpeed * distance;
                        _panOffset -= (transform.right * e.delta.x + transform.up * e.delta.y) * s;
                    }
                    ApplyNow();
                    e.Use();
                    break;

                case EventType.MouseUp:
                    if (e.button == _dragButton) { _dragButton = -1; e.Use(); }
                    break;

                case EventType.ScrollWheel:
                    distance = Mathf.Clamp(distance * (1f + e.delta.y * zoomSpeed), minDistance, maxDistance);
                    ApplyNow();
                    e.Use();
                    break;
            }
        }

        /// <summary>Applique immediatement yaw/pitch/distance au Transform (cadrage scripte).</summary>
        public void ApplyNow()
        {
            _focusPos = FocusPosition() + _panOffset;
            Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 offset = rot * Vector3.back * distance;
            transform.SetPositionAndRotation(_focusPos + offset, rot);
        }
    }
}
