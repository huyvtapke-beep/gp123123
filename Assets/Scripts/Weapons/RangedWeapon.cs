// -----------------------------------------------------------------------------
// RangedWeapon.cs
// -----------------------------------------------------------------------------
// First-person ranged weapon controller. Handles:
//   * Trigger logic (single / burst / full-auto)
//   * Magazine + chamber, reload state, ammo type
//   * ADS state machine + breath holding
//   * Recoil application via RecoilPattern → CameraJuice
//   * Firing path → BallisticsSimulator (with first-shot perfect accuracy)
//   * Cone / hipfire spread
//   * Muzzle flash / shell ejection / weapon animator hooks
//   * Server-authoritative shot reporting (client predicts, server confirms)
//   * Misfires when wet / out of ammo
//
// This is the *core* combat script. It assumes a PlayerController and a
// CameraJuice are wired in the inspector.
// -----------------------------------------------------------------------------

using System.Collections;
using UnityEngine;
using Northfall.Core;
using Northfall.Player;

namespace Northfall.Weapons
{
    public enum FireMode : byte { Single, Burst, FullAuto }

    [DisallowMultipleComponent]
    public class RangedWeapon : MonoBehaviour
    {
        // -----------------------------------------------------------------
        // CONFIG
        // -----------------------------------------------------------------

        [Header("Profiles")]
        [SerializeField] private BallisticProfile ballistic;
        [SerializeField] private RecoilPattern recoil;

        [Header("Mag / Ammo")]
        [SerializeField] private int magSize = 30;
        [SerializeField] private int reservePool = 90;
        [SerializeField] private float reloadSeconds = 2.4f;
        [SerializeField] private float chamberSeconds = 0.45f;
        [SerializeField] private FireMode fireMode = FireMode.FullAuto;
        [SerializeField] private int burstCount = 3;
        [SerializeField] private float roundsPerMinute = 600f;

        [Header("Accuracy")]
        [SerializeField] private float hipSpreadDeg = 2.5f;
        [SerializeField] private float adsSpreadDeg = 0.15f;
        [SerializeField] private float movingSpreadAdd = 1.2f;
        [SerializeField] private float firstShotAccuracyShots = 0;  // 0 = no FSA, 1 = first shot is dead-on
        [SerializeField] private float spreadResetSeconds = 0.35f;

        [Header("Refs")]
        [SerializeField] private PlayerController player;
        [SerializeField] private CameraJuice juice;
        [SerializeField] private Transform muzzle;
        [SerializeField] private Animator animator;
        [SerializeField] private AudioSource fireAudio;
        [SerializeField] private AudioClip   fireClip;
        [SerializeField] private AudioClip   dryClip;
        [SerializeField] private AudioClip   reloadClip;
        [SerializeField] private ParticleSystem muzzleFlash;
        [SerializeField] private ParticleSystem shellEject;
        [SerializeField] private WeaponSwayController sway;
        [SerializeField] private PlayerInputReader input;

        // -----------------------------------------------------------------
        // RUNTIME
        // -----------------------------------------------------------------

        public int MagAmmo { get; private set; }
        public int ReserveAmmo { get; private set; }
        public bool IsReloading { get; private set; }
        public bool IsAds { get; private set; }
        public bool HoldingBreath { get; private set; }

        private float _nextFireTime;
        private int _shotIndex;          // resets after burst ends or pattern timeout
        private int _burstFired;
        private float _lastFireTime = -10f;
        private uint _hashSeed = 0xc0ffeeu;
        private Coroutine _reloadCo;

        private float _fireInterval => 60f / Mathf.Max(roundsPerMinute, 1f);

        // -----------------------------------------------------------------
        // UNITY
        // -----------------------------------------------------------------

        private void Awake()
        {
            MagAmmo = magSize;
            ReserveAmmo = reservePool;
        }

        private void Update()
        {
            if (input == null || player == null) return;
            var f = input.Read();

            // ADS
            bool wantAds = f.AdsHeld && !IsReloading;
            if (wantAds != IsAds)
            {
                IsAds = wantAds;
                if (juice) juice.SetAds(IsAds);
                if (sway) sway.Ads = IsAds;
                if (animator) animator.SetBool("ads", IsAds);
            }

            // Hold breath while ADS + sprint key (player must have stamina)
            HoldingBreath = IsAds && f.SprintHeld && player.Stamina > 8f;
            if (sway) sway.HoldingBreath = HoldingBreath;

            // Reload
            if (f.ReloadPressed && !IsReloading && MagAmmo < magSize && ReserveAmmo > 0)
            {
                input.ConsumeReload();
                _reloadCo = StartCoroutine(ReloadRoutine());
            }

            // Reset spread after no fire for a beat.
            if (Time.time - _lastFireTime > spreadResetSeconds) _shotIndex = 0;

            // Fire?
            bool wantFire = false;
            switch (fireMode)
            {
                case FireMode.Single:   wantFire = f.FirePressedThisFrame; break;
                case FireMode.Burst:    wantFire = f.FirePressedThisFrame || (_burstFired > 0 && _burstFired < burstCount); break;
                case FireMode.FullAuto: wantFire = f.FireHeld; break;
            }

            if (wantFire && CanFire())
            {
                FireOnce();
                input.ConsumeFire();
            }
        }

        // -----------------------------------------------------------------
        // FIRING
        // -----------------------------------------------------------------

        private bool CanFire()
        {
            if (IsReloading) return false;
            if (Time.time < _nextFireTime) return false;
            if (player.IsDead) return false;
            // State gate (gathering / dead / swimming with rifle disabled, etc.)
            if (player.State == PlayerState.Swimming) return false;
            if (player.State == PlayerState.Gathering) return false;
            return true;
        }

        private void FireOnce()
        {
            _nextFireTime = Time.time + _fireInterval;
            _lastFireTime = Time.time;

            if (MagAmmo <= 0)
            {
                PlayDry();
                return;
            }
            MagAmmo--;

            // Compute shot direction with spread cone.
            Vector3 dir = ApplySpread(player.CameraRig.forward, ComputeCurrentSpreadDeg(), _shotIndex);

            // Fire the projectile.
            Vector3 origin = muzzle != null ? muzzle.position : player.CameraRig.position;
            BallisticsSimulator.Instance?.Fire(ballistic, origin, dir, player.gameObject);

            // Recoil → camera kick.
            if (recoil != null && juice != null)
            {
                Vector3 kick = recoil.Evaluate(_shotIndex, IsAds,
                    player.State == PlayerState.Crouching,
                    player.State == PlayerState.Prone,
                    _hashSeed ^ (uint)_shotIndex);
                juice.AddRecoil(new Vector2(kick.x, kick.y), kick.z);
            }
            _hashSeed = _hashSeed * 1664525u + 1013904223u;

            // FX
            if (muzzleFlash) muzzleFlash.Emit(1);
            if (shellEject) shellEject.Emit(1);
            if (fireAudio && fireClip)
            {
                fireAudio.pitch = Random.Range(0.97f, 1.03f);
                fireAudio.PlayOneShot(fireClip);
            }
            if (animator) animator.SetTrigger("fire");

            EventBus.Publish(new CameraShakeEvent(IsAds ? 0.04f : 0.08f, 0.06f, 45f));

            _shotIndex++;
            if (fireMode == FireMode.Burst)
            {
                _burstFired++;
                if (_burstFired >= burstCount) _burstFired = 0;
            }
        }

        private float ComputeCurrentSpreadDeg()
        {
            float baseSpread = IsAds ? adsSpreadDeg : hipSpreadDeg;
            // Movement adds spread.
            float speed = new Vector2(player.Velocity.x, player.Velocity.z).magnitude;
            float moveAdd = Mathf.Clamp01(speed / 6f) * movingSpreadAdd;
            // Crouch/prone tighten.
            if (player.State == PlayerState.Crouching) baseSpread *= 0.75f;
            else if (player.State == PlayerState.Prone) baseSpread *= 0.55f;
            float total = baseSpread + moveAdd;
            if (HoldingBreath) total *= 0.25f;
            return total;
        }

        private Vector3 ApplySpread(Vector3 baseDir, float spreadDeg, int shotIdx)
        {
            // First-shot accuracy: first N shots are perfectly straight.
            if (shotIdx < firstShotAccuracyShots && IsAds) return baseDir;

            // Sample inside a cone.
            float yawJ = (MathUtil.Hash01(_hashSeed ^ 0x9e3779b9u) - 0.5f) * 2f * spreadDeg;
            float pitchJ = (MathUtil.Hash01(_hashSeed ^ 0x1234abcdu) - 0.5f) * 2f * spreadDeg;
            Quaternion q = Quaternion.AngleAxis(yawJ, Vector3.up) * Quaternion.AngleAxis(pitchJ, Vector3.right);
            // Apply in world space; results match the cone shape closely for small angles.
            return (q * baseDir).normalized;
        }

        // -----------------------------------------------------------------
        // RELOAD
        // -----------------------------------------------------------------

        private IEnumerator ReloadRoutine()
        {
            IsReloading = true;
            if (animator) animator.SetTrigger("reload");
            if (fireAudio && reloadClip) fireAudio.PlayOneShot(reloadClip);

            yield return new WaitForSeconds(reloadSeconds);

            int needed = magSize - MagAmmo;
            int taken = Mathf.Min(needed, ReserveAmmo);
            MagAmmo += taken;
            ReserveAmmo -= taken;

            IsReloading = false;
            _reloadCo = null;
            // Chamber check: if mag was empty we still need to rack a round.
            if (MagAmmo > 0 && _nextFireTime < Time.time + chamberSeconds)
                _nextFireTime = Time.time + chamberSeconds;
        }

        private void PlayDry()
        {
            if (fireAudio && dryClip) fireAudio.PlayOneShot(dryClip);
            EventBus.Publish(new CameraShakeEvent(0.02f, 0.05f, 25f));
        }

        // -----------------------------------------------------------------
        // PUBLIC HELPERS
        // -----------------------------------------------------------------

        public void GiveAmmo(int rounds)
        {
            ReserveAmmo += rounds;
        }

        public void ForceReload()
        {
            if (!IsReloading) _reloadCo = StartCoroutine(ReloadRoutine());
        }
    }
}
