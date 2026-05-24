// -----------------------------------------------------------------------------
// WeaponSwayController.cs
// -----------------------------------------------------------------------------
// Procedural FPS weapon sway. Three layers, blended additively into a local
// offset on the weapon root (a child of the camera).
//
//   1. Breath sway  : low-amplitude Perlin, always present.
//   2. Movement sway: lateral kick proportional to controller velocity.
//   3. Look sway    : lag the weapon behind mouse delta for that "weighty" feel.
//
// When ADS, all amplitudes are damped; when holding breath (Shift while ADS),
// sway approaches zero for a short stamina-burning window.
// -----------------------------------------------------------------------------

using UnityEngine;
using Northfall.Player;

namespace Northfall.Weapons
{
    public class WeaponSwayController : MonoBehaviour
    {
        [SerializeField] private Transform weaponRoot;
        [SerializeField] private PlayerController player;

        [Header("Breath")]
        [SerializeField] private float breathAmp = 0.008f;
        [SerializeField] private float breathFreq = 0.6f;

        [Header("Movement")]
        [SerializeField] private float moveAmpX = 0.04f;
        [SerializeField] private float moveAmpY = 0.025f;
        [SerializeField] private float moveFollow = 14f;

        [Header("Look Lag")]
        [SerializeField] private float lookLagAmp = 0.015f;
        [SerializeField] private float lookLagRecover = 12f;

        [Header("ADS")]
        [SerializeField] private Vector3 adsLocalPos = new Vector3(0f, -0.06f, 0.12f);
        [SerializeField] private Vector3 hipLocalPos = new Vector3(0.12f, -0.10f, 0.22f);
        [SerializeField] private float adsLerp = 12f;
        [SerializeField] private float adsAmpScale = 0.25f;

        private Vector3 _curPos;
        private Vector3 _moveOffset;
        private Vector3 _lookOffset;
        private float _adsT;
        private Vector3 _lastForward;

        private void Awake()
        {
            if (weaponRoot == null) weaponRoot = transform;
            _curPos = hipLocalPos;
            _lastForward = player ? player.CameraRig.forward : Vector3.forward;
        }

        public bool Ads { get; set; }
        public bool HoldingBreath { get; set; }

        private void LateUpdate()
        {
            if (player == null) return;
            float dt = Time.deltaTime;

            // Target ADS lerp.
            _adsT = Mathf.Lerp(_adsT, Ads ? 1f : 0f, 1f - Mathf.Exp(-adsLerp * dt));
            Vector3 targetBase = Vector3.Lerp(hipLocalPos, adsLocalPos, _adsT);

            float ampMul = Mathf.Lerp(1f, adsAmpScale, _adsT);
            if (HoldingBreath) ampMul *= 0.15f;

            // Breath
            float t = Time.time * breathFreq;
            Vector3 breath = new Vector3(
                (Mathf.PerlinNoise(t, 0f) - 0.5f) * breathAmp,
                (Mathf.PerlinNoise(0f, t) - 0.5f) * breathAmp,
                0f) * ampMul;

            // Movement: lateral kick proportional to camera-local velocity.
            Vector3 v = player.Velocity;
            Vector3 camLocalV = player.CameraRig != null
                ? Quaternion.Inverse(player.CameraRig.rotation) * v
                : v;
            Vector3 desiredMove = new Vector3(
                -camLocalV.x * moveAmpX / 6f,
                -Mathf.Abs(camLocalV.z) * moveAmpY / 6f,
                0f) * ampMul;
            _moveOffset = Vector3.Lerp(_moveOffset, desiredMove, 1f - Mathf.Exp(-moveFollow * dt));

            // Look lag: the weapon trails behind sudden camera turns.
            Vector3 fwd = player.CameraRig.forward;
            Vector3 dFwd = fwd - _lastForward;
            _lastForward = fwd;
            Vector3 lookKick = new Vector3(-dFwd.x, -dFwd.y, 0f) * lookLagAmp / Mathf.Max(dt, 1e-4f);
            _lookOffset = Vector3.Lerp(_lookOffset + lookKick, Vector3.zero, 1f - Mathf.Exp(-lookLagRecover * dt));
            _lookOffset *= ampMul;

            _curPos = targetBase + breath + _moveOffset + _lookOffset;
            weaponRoot.localPosition = _curPos;
        }
    }
}
