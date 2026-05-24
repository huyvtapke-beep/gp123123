// -----------------------------------------------------------------------------
// CameraJuice.cs
// -----------------------------------------------------------------------------
// All the "game feel" the camera should do that isn't strict look input.
//
// Layers (applied as additive transforms on a child of the camera rig):
//   1. Head bob — vertical + horizontal sinusoid scaled by speed
//   2. Breath sway — slow Perlin sway always present, amplitude up when tired
//   3. Landing kick — quick downward dip + return spring after fall
//   4. Recoil kick — pitch/yaw offset that decays
//   5. Hit shake — short high-frequency rumble from CameraShakeEvent
//   6. ADS lerp — FOV pull-in + reduced sway when scoped
//   7. Vitals tunnel — radial vignette intensifying with low health / cold
//   8. Death — slow tilt + grayscale handoff
//
// All layers compose into a single local position + euler at the end of Tick,
// avoiding the "fighting transform" problem of multiple writers.
// -----------------------------------------------------------------------------

using System;
using UnityEngine;
using Northfall.Core;

namespace Northfall.Player
{
    public class CameraJuice : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Camera cam;
        [SerializeField] private Transform additive;       // child transform that we move

        [Header("Bob")]
        [SerializeField] private float bobFreqWalk = 7.5f;
        [SerializeField] private float bobFreqSprint = 11.0f;
        [SerializeField] private float bobAmpWalk = 0.04f;
        [SerializeField] private float bobAmpSprint = 0.07f;
        [SerializeField] private float bobAmpCrouch = 0.02f;

        [Header("Breath Sway")]
        [SerializeField] private float swayAmp = 0.012f;
        [SerializeField] private float swayFreq = 0.65f;

        [Header("Recoil")]
        [SerializeField] private float recoilRecoverSpeed = 14f;

        [Header("Landing Kick")]
        [SerializeField] private float landKickMax = 0.22f;
        [SerializeField] private float landKickRecover = 8f;

        [Header("FOV")]
        [SerializeField] private float baseFov = 80f;
        [SerializeField] private float adsFov = 50f;
        [SerializeField] private float sprintFovBoost = 4f;
        [SerializeField] private float fovLerp = 12f;

        [Header("Shake (driven by CameraShakeEvent)")]
        [SerializeField] private AnimationCurve shakeFalloff = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);

        // Runtime state
        private float _bobPhase;
        private Vector3 _bobOffset;
        private Vector3 _swayOffset;
        private float _landKick;             // current y dip
        private Vector3 _recoilEuler;        // pitch=x, yaw=y, roll=z
        private float _adsT;                 // 0..1
        private float _currentFov;
        private float _shakeAmp, _shakeFreq, _shakeTime, _shakeTimeLeft;
        private float _deathTilt;
        private bool _dead;

        private void Awake()
        {
            if (cam == null) cam = GetComponentInChildren<Camera>();
            if (additive == null && cam != null) additive = cam.transform;
            _currentFov = baseFov;
            if (cam) cam.fieldOfView = baseFov;
            EventBus.Subscribe<CameraShakeEvent>(OnShake);
        }

        private void OnDestroy()
        {
            EventBus.Unsubscribe<CameraShakeEvent>(OnShake);
        }

        // -------------------------------------------------------------
        // Public hooks
        // -------------------------------------------------------------

        public void AddRecoil(Vector2 pitchYaw, float roll = 0f)
        {
            _recoilEuler.x -= pitchYaw.x;   // pitch up (negative x in unity euler)
            _recoilEuler.y += pitchYaw.y;
            _recoilEuler.z += roll;
        }

        public void OnJump()
        {
            _landKick = -landKickMax * 0.35f; // tiny upward "lift" feel
        }

        public void OnLand(float intensity01)
        {
            _landKick = landKickMax * Mathf.Clamp01(intensity01);
            if (intensity01 > 0.5f) EventBus.Publish(new CameraShakeEvent(0.12f * intensity01, 0.18f, 28f));
        }

        public void OnDeath()
        {
            _dead = true;
        }

        public void OnStateChanged(PlayerState from, PlayerState to)
        {
            // Brief shake when sprinting starts/ends — adds physicality.
            if (to == PlayerState.Sprinting) EventBus.Publish(new CameraShakeEvent(0.02f, 0.08f, 35f));
        }

        // -------------------------------------------------------------
        // Per-frame composition
        // -------------------------------------------------------------

        public void Tick(float dt, PlayerController c)
        {
            if (additive == null) return;
            UpdateBob(dt, c);
            UpdateSway(dt, c);
            UpdateLandKick(dt);
            UpdateRecoil(dt);
            UpdateFov(dt, c);
            UpdateShake(dt);
            UpdateDeath(dt);

            // Composite final transform
            Vector3 pos = _bobOffset + _swayOffset + new Vector3(0f, -_landKick, 0f);
            // Add shake noise.
            if (_shakeTimeLeft > 0f)
            {
                float n = Mathf.Sin(Time.unscaledTime * _shakeFreq) * _shakeAmp;
                pos.x += n * 0.6f;
                pos.y += (n * 0.4f);
            }
            additive.localPosition = pos;
            additive.localRotation = Quaternion.Euler(_recoilEuler + new Vector3(0f, 0f, _deathTilt));
        }

        private void UpdateBob(float dt, PlayerController c)
        {
            float speed = new Vector2(c.Velocity.x, c.Velocity.z).magnitude;
            bool moving = speed > 0.2f && c.Grounded;
            float targetAmp, freq;
            switch (c.State)
            {
                case PlayerState.Sprinting: targetAmp = bobAmpSprint; freq = bobFreqSprint; break;
                case PlayerState.Crouching: targetAmp = bobAmpCrouch; freq = bobFreqWalk * 0.7f; break;
                case PlayerState.Prone:     targetAmp = bobAmpCrouch * 0.4f; freq = bobFreqWalk * 0.5f; break;
                default:                    targetAmp = bobAmpWalk; freq = bobFreqWalk; break;
            }
            if (!moving) targetAmp = 0f;

            _bobPhase += freq * dt;
            float y = Mathf.Sin(_bobPhase) * targetAmp;
            float x = Mathf.Cos(_bobPhase * 0.5f) * targetAmp * 0.5f;
            Vector3 desired = new Vector3(x, y, 0f);
            _bobOffset = Vector3.Lerp(_bobOffset, desired, 1f - Mathf.Exp(-12f * dt));
        }

        private void UpdateSway(float dt, PlayerController c)
        {
            float t = Time.time * swayFreq;
            float amp = swayAmp * (1f + (1f - c.StaminaNormalized) * 1.4f);
            _swayOffset.x = (Mathf.PerlinNoise(t, 0f) - 0.5f) * amp;
            _swayOffset.y = (Mathf.PerlinNoise(0f, t) - 0.5f) * amp;
        }

        private void UpdateLandKick(float dt)
        {
            _landKick = Mathf.Lerp(_landKick, 0f, 1f - Mathf.Exp(-landKickRecover * dt));
        }

        private void UpdateRecoil(float dt)
        {
            float k = 1f - Mathf.Exp(-recoilRecoverSpeed * dt);
            _recoilEuler = Vector3.Lerp(_recoilEuler, Vector3.zero, k);
        }

        private void UpdateFov(float dt, PlayerController c)
        {
            if (!cam) return;
            float target = baseFov;
            if (c.State == PlayerState.Sprinting) target += sprintFovBoost;
            target = Mathf.Lerp(target, adsFov, _adsT);
            _currentFov = Mathf.Lerp(_currentFov, target, 1f - Mathf.Exp(-fovLerp * dt));
            cam.fieldOfView = _currentFov;
        }

        public void SetAds(bool ads) { _adsT = ads ? 1f : 0f; }

        private void UpdateShake(float dt)
        {
            if (_shakeTimeLeft <= 0f) return;
            _shakeTimeLeft -= dt;
            float p = 1f - Mathf.Clamp01(_shakeTimeLeft / Mathf.Max(_shakeTime, 1e-4f));
            _shakeAmp *= shakeFalloff.Evaluate(p);
            if (_shakeTimeLeft <= 0f) _shakeAmp = 0f;
        }

        private void UpdateDeath(float dt)
        {
            if (!_dead) return;
            _deathTilt = Mathf.Lerp(_deathTilt, 25f, 1f - Mathf.Exp(-1.6f * dt));
        }

        private void OnShake(CameraShakeEvent e)
        {
            // Take the louder of overlapping shakes.
            if (e.Amplitude * e.Duration > _shakeAmp * Mathf.Max(_shakeTimeLeft, 0.0001f))
            {
                _shakeAmp = e.Amplitude;
                _shakeFreq = e.Frequency;
                _shakeTime = e.Duration;
                _shakeTimeLeft = e.Duration;
            }
        }
    }
}
