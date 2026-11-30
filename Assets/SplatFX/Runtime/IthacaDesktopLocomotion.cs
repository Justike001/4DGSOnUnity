// ITHACA Phase 4.2 — desktop keyboard/mouse driver for the PCVR lab scene.
//
// IMPORTANT: this driver is *mutually exclusive* with XR head tracking. It disables itself
// the moment an XR display subsystem reports an active device, and re-enables only when the
// HMD is gone. It moves the XR Origin through its CharacterController (never by raw
// Transform writes) so the same physics constraints apply as in headset locomotion.

using UnityEngine;
using UnityEngine.XR;

namespace SplatFX
{
    [DefaultExecutionOrder(-50)]
    public class IthacaDesktopLocomotion : MonoBehaviour
    {
        [Header("Rig")]
        public Transform rig;                       // XR Origin root
        public CharacterController characterController;
        public Transform head;                      // camera transform used for walking direction

        [Header("Movement")]
        public float moveSpeed = 1.8f;
        public float sprintSpeed = 3.6f;
        public float snapTurnDegrees = 30f;
        public float gravity = -9.81f;
        public float mouseSensitivity = 2.0f;

        [Header("State (read-only)")]
        public bool xrActive;
        public bool enabledForDesktop = true;
        public Vector3 lastVelocity;

        float _yaw;
        float _pitch;
        float _verticalSpeed;
        bool _lookWhileHeld;

        void Start()
        {
            if (rig == null) rig = transform;
            if (characterController == null) characterController = rig.GetComponent<CharacterController>();
            if (head == null && Camera.main != null) head = Camera.main.transform;
            if (head != null)
            {
                _yaw = head.eulerAngles.y;
                _pitch = 0f;
            }
            RefreshXrState();
            ApplyEnableState();
            Debug.Log($"[ITHACA 4.2] DesktopLocomotion: xrActive={xrActive} cc={(characterController != null)}");
        }

        void RefreshXrState()
        {
            xrActive = XRSettings.isDeviceActive;
            var displays = new System.Collections.Generic.List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
                if (d != null && d.running) xrActive = true;
        }

        void ApplyEnableState()
        {
            enabledForDesktop = !xrActive;
            if (characterController != null)
                _verticalSpeed = characterController.isGrounded ? 0f : _verticalSpeed;
        }

        void Update()
        {
            bool nowActive = XRSettings.isDeviceActive;
            if (nowActive != xrActive)
            {
                RefreshXrState();
                ApplyEnableState();
                Debug.Log($"[ITHACA 4.2] DesktopLocomotion: XR state changed -> xrActive={xrActive}, desktop input {(enabledForDesktop ? "enabled" : "disabled (HMD present)")}");
            }
            if (!enabledForDesktop) return;

            // Mouse look: hold right button so the cursor stays usable for the debug UI.
            // Input System only (legacy UnityEngine.Input throws when the package-only handler is active).
            var mouse = UnityEngine.InputSystem.Mouse.current;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (mouse != null)
            {
                if (mouse.rightButton.wasPressedThisFrame) _lookWhileHeld = true;
                if (mouse.rightButton.wasReleasedThisFrame) _lookWhileHeld = false;
                if (_lookWhileHeld && head != null)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    _yaw += delta.x * mouseSensitivity * 0.1f;
                    _pitch = Mathf.Clamp(_pitch - delta.y * mouseSensitivity * 0.1f, -80f, 80f);
                    head.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
                    rig.localRotation = Quaternion.Euler(0f, _yaw, 0f);
                }
            }

            if (kb != null)
            {
                if (kb.qKey.wasPressedThisFrame || kb.zKey.wasPressedThisFrame)
                {
                    _yaw -= snapTurnDegrees;
                    rig.localRotation = Quaternion.Euler(0f, _yaw, 0f);
                }
                if (kb.eKey.wasPressedThisFrame || kb.cKey.wasPressedThisFrame)
                {
                    _yaw += snapTurnDegrees;
                    rig.localRotation = Quaternion.Euler(0f, _yaw, 0f);
                }
            }

            float h = kb == null ? 0f : ((kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f));
            float v = kb == null ? 0f : ((kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f));
            float speed = (kb != null && kb.leftShiftKey.isPressed) ? sprintSpeed : moveSpeed;

            Vector3 forward = Vector3.forward;
            Vector3 right = Vector3.right;
            if (head != null)
            {
                forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;
            }
            Vector3 wish = (forward * v + right * h);
            if (wish.sqrMagnitude > 1f) wish.Normalize();
            Vector3 move = wish * speed;

            if (characterController != null)
            {
                if (characterController.isGrounded && _verticalSpeed < 0f) _verticalSpeed = -1f;
                _verticalSpeed += gravity * Time.deltaTime;
                lastVelocity = move + Vector3.up * _verticalSpeed;
                characterController.Move(lastVelocity * Time.deltaTime);
            }
            else
            {
                rig.position += move * Time.deltaTime;
                lastVelocity = move;
            }
        }
    }
}
