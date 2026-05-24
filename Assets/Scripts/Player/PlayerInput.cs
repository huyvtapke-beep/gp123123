// -----------------------------------------------------------------------------
// PlayerInput.cs
// -----------------------------------------------------------------------------
// Thin wrapper around Unity's Input system. The rest of the player code reads
// from this struct so we can swap to the new Input System or a replay file
// without touching the controller.
//
// The buffered jump / interact / reload is essential for game-feel: if the
// player presses "jump" 80ms before landing, we still want to trigger the
// jump on the very next frame they're grounded. Buffer length is per-action.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Player
{
    public struct InputFrame
    {
        public Vector2 Move;          // -1..1 each axis, raw
        public Vector2 Look;          // mouse delta (degrees/sec)
        public bool JumpPressed;      // raised this frame
        public bool JumpHeld;
        public bool SprintHeld;
        public bool CrouchToggled;
        public bool ProneToggled;
        public bool InteractPressed;
        public bool ReloadPressed;
        public bool FirePressedThisFrame;
        public bool FireHeld;
        public bool AdsHeld;
        public bool DropPressed;
        public int  HotbarSlot;       // 1..10, 0 = no change
        public float MouseScroll;
    }

    [DisallowMultipleComponent]
    public class PlayerInputReader : MonoBehaviour
    {
        [Header("Sensitivity")]
        [SerializeField] private float lookSensitivity = 2.0f;
        [SerializeField] private float adsSensitivityMultiplier = 0.65f;

        [Header("Buffering")]
        [SerializeField] private float jumpBuffer = 0.12f;
        [SerializeField] private float fireBuffer = 0.08f;
        [SerializeField] private float reloadBuffer = 0.15f;

        private float _jumpBufferedUntil = -1f;
        private float _fireBufferedUntil = -1f;
        private float _reloadBufferedUntil = -1f;

        public bool AdsActive { get; private set; }

        public InputFrame Read()
        {
            float t = Time.unscaledTime;
            var f = new InputFrame();

            f.Move.x = Input.GetAxisRaw("Horizontal");
            f.Move.y = Input.GetAxisRaw("Vertical");
            if (f.Move.sqrMagnitude > 1f) f.Move.Normalize();

            f.Look.x = Input.GetAxisRaw("Mouse X");
            f.Look.y = Input.GetAxisRaw("Mouse Y");
            float sens = lookSensitivity * (AdsActive ? adsSensitivityMultiplier : 1f);
            f.Look *= sens;

            if (Input.GetButtonDown("Jump")) _jumpBufferedUntil = t + jumpBuffer;
            f.JumpPressed = t <= _jumpBufferedUntil;
            f.JumpHeld = Input.GetButton("Jump");

            f.SprintHeld = Input.GetKey(KeyCode.LeftShift);
            f.CrouchToggled = Input.GetKeyDown(KeyCode.LeftControl);
            f.ProneToggled = Input.GetKeyDown(KeyCode.Z);

            f.InteractPressed = Input.GetKeyDown(KeyCode.E);
            f.DropPressed = Input.GetKeyDown(KeyCode.G);

            if (Input.GetButtonDown("Fire1")) _fireBufferedUntil = t + fireBuffer;
            f.FirePressedThisFrame = t <= _fireBufferedUntil;
            f.FireHeld = Input.GetButton("Fire1");

            f.AdsHeld = Input.GetButton("Fire2");
            AdsActive = f.AdsHeld;

            if (Input.GetKeyDown(KeyCode.R)) _reloadBufferedUntil = t + reloadBuffer;
            f.ReloadPressed = t <= _reloadBufferedUntil;

            f.MouseScroll = Input.mouseScrollDelta.y;

            for (int i = 1; i <= 9; i++)
                if (Input.GetKeyDown(KeyCode.Alpha0 + i)) { f.HotbarSlot = i; break; }
            if (Input.GetKeyDown(KeyCode.Alpha0)) f.HotbarSlot = 10;

            return f;
        }

        public void ConsumeJump()    { _jumpBufferedUntil = -1f; }
        public void ConsumeFire()    { _fireBufferedUntil = -1f; }
        public void ConsumeReload()  { _reloadBufferedUntil = -1f; }
    }
}
