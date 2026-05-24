// -----------------------------------------------------------------------------
// BallisticsSimulator.cs
// -----------------------------------------------------------------------------
// Sub-stepped projectile integrator. Each fired round becomes a lightweight
// Projectile struct stored in a flat array; we update them all in FixedUpdate.
//
// This is *NOT* a Unity Rigidbody. Rigidbodies are far too expensive for
// dozens of in-flight projectiles, and their CCD is non-deterministic across
// clients. Instead we do our own RK-light step (semi-implicit Euler with
// adaptive sub-stepping when the velocity is high).
//
// Forces applied:
//   * Gravity                  : F = m*g
//   * Quadratic drag           : F = -0.5 * rho * Cd * A * v^2 * v_hat
//   * Wind                     : F = -0.5 * rho * Cd * A * (v - wind)^2 * direction
//   * (Optional) Coriolis      : tiny lateral drift at long range
//
// Hit detection is per-substep linecast against the configured layer mask.
// On hit we publish a damage request — server-authoritative damage code can
// validate before applying.
//
// Drag formula reference:
//    F_drag = 0.5 * rho * Cd * A * |v|^2  (scalar)
//    a_drag = F_drag / m
// We compute k = 0.5 * rho * Cd * A / m once per shot and reuse.
//
// Lifecycles:
//   * Spawn  : Allocate slot, initialise.
//   * Step   : Integrate, raycast, possibly resolve hit and free slot.
//   * Expire : Free slot when t > MaxTravelSeconds or below world floor.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;
using Northfall.Core;
using Northfall.Vitals;

namespace Northfall.Weapons
{
    public class BallisticsSimulator : MonoBehaviour
    {
        public static BallisticsSimulator Instance { get; private set; }

        [Header("Capacity")]
        [SerializeField] private int maxProjectiles = 256;

        [Header("Environment")]
        public Vector3 WindMetersPerSec = Vector3.zero;
        [SerializeField] private bool useCoriolis = false;
        [SerializeField] private float worldFloorY = -250f;

        [Header("Debug")]
        [SerializeField] private bool drawTracers = false;
        [SerializeField] private Color tracerColor = new Color(1f, 0.6f, 0.2f, 1f);

        private struct Projectile
        {
            public bool Alive;
            public Vector3 Pos, PrevPos, Vel;
            public float TimeAlive, MaxTime;
            public float DragK;                 // pre-computed drag constant
            public BallisticProfile Profile;
            public GameObject Shooter;
            public LineRenderer Tracer;
        }

        private Projectile[] _projectiles;
        private readonly Stack<int> _freeSlots = new();
        private readonly RaycastHit[] _hitBuf = new RaycastHit[8];

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            _projectiles = new Projectile[maxProjectiles];
            for (int i = maxProjectiles - 1; i >= 0; i--) _freeSlots.Push(i);
        }

        // -----------------------------------------------------------------
        // PUBLIC API
        // -----------------------------------------------------------------

        public void Fire(BallisticProfile profile, Vector3 muzzlePos, Vector3 direction, GameObject shooter, float? muzzleVelOverride = null)
        {
            if (profile == null) return;
            if (_freeSlots.Count == 0) return; // out of slots; in production we'd grow or queue
            int idx = _freeSlots.Pop();
            ref var p = ref _projectiles[idx];
            p.Alive = true;
            p.Pos = muzzlePos;
            p.PrevPos = muzzlePos;
            p.Vel = direction.normalized * (muzzleVelOverride ?? profile.MuzzleVelocity);
            p.TimeAlive = 0f;
            p.MaxTime = profile.MaxTravelSeconds;
            p.Profile = profile;
            p.Shooter = shooter;
            // Drag constant: k = 0.5 * rho * Cd * A / m
            p.DragK = profile.UseFullDrag
                ? 0.5f * profile.AirDensity * profile.DragCoefficient * profile.CrossSection / Mathf.Max(profile.Mass, 1e-4f)
                : 0.5f * profile.DragCoefficient / Mathf.Max(profile.Mass, 1e-4f);

            if (drawTracers && profile.TracerPrefab != null)
            {
                var t = Instantiate(profile.TracerPrefab, muzzlePos, Quaternion.identity).GetComponent<LineRenderer>();
                if (t != null) { t.positionCount = 2; t.SetPosition(0, muzzlePos); t.SetPosition(1, muzzlePos); }
                p.Tracer = t;
            }

            EventBus.Publish(new WeaponFiredEvent(shooter, muzzlePos, p.Vel.normalized, p.Vel.magnitude));
        }

        // -----------------------------------------------------------------
        // SIMULATION
        // -----------------------------------------------------------------

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            for (int i = 0; i < _projectiles.Length; i++)
            {
                if (!_projectiles[i].Alive) continue;
                StepProjectile(ref _projectiles[i], i, dt);
            }
        }

        private void StepProjectile(ref Projectile p, int idx, float dt)
        {
            // Adaptive substepping: more substeps for fast rounds + lower drag products.
            float vMag = p.Vel.magnitude;
            int substeps = Mathf.Clamp(
                Mathf.CeilToInt(vMag * dt / Mathf.Max(p.Profile.MaxSubstepDistance, 0.1f)),
                1, p.Profile.MaxSubsteps);
            float sdt = dt / substeps;

            for (int s = 0; s < substeps; s++)
            {
                Vector3 vRel = p.Vel - WindMetersPerSec;
                float vRelMag = vRel.magnitude;

                // Drag accel (opposing relative velocity).
                Vector3 dragAcc = Vector3.zero;
                if (vRelMag > 0.01f)
                {
                    float mag = p.DragK * vRelMag * vRelMag;
                    dragAcc = -vRel.normalized * mag;
                }

                // Gravity.
                Vector3 gravAcc = new Vector3(0f, p.Profile.Gravity, 0f);

                // Optional Coriolis (rotate velocity slightly around Y per second).
                Vector3 coriolisAcc = Vector3.zero;
                if (useCoriolis)
                {
                    // 7.27e-5 rad/s earth rate, times sin(latitude). Default latitude 45° → ~5e-5.
                    const float omega = 5e-5f;
                    coriolisAcc = 2f * omega * Vector3.Cross(Vector3.up, p.Vel);
                }

                Vector3 acc = dragAcc + gravAcc + coriolisAcc;

                // Semi-implicit Euler.
                Vector3 newVel = p.Vel + acc * sdt;
                Vector3 newPos = p.Pos + newVel * sdt;

                // Sweep test from prevSub to newPos.
                Vector3 segDelta = newPos - p.Pos;
                float segLen = segDelta.magnitude;
                if (segLen > 1e-5f)
                {
                    int hits = Physics.RaycastNonAlloc(p.Pos, segDelta / segLen, _hitBuf, segLen, p.Profile.HitMask, QueryTriggerInteraction.Ignore);
                    if (hits > 0)
                    {
                        // Sort by distance ascending; we only handle nearest.
                        int nearest = 0;
                        float bestDist = _hitBuf[0].distance;
                        for (int j = 1; j < hits; j++)
                            if (_hitBuf[j].distance < bestDist) { bestDist = _hitBuf[j].distance; nearest = j; }

                        var hit = _hitBuf[nearest];
                        // Filter: don't kill ourselves on the muzzle of our own shooter.
                        if (hit.collider != null && hit.collider.attachedRigidbody != null &&
                            hit.collider.attachedRigidbody.gameObject == p.Shooter)
                        {
                            p.Pos = newPos; p.Vel = newVel;
                            continue;
                        }

                        ResolveHit(ref p, hit);
                        // Update tracer end and release.
                        if (p.Tracer != null) { p.Tracer.SetPosition(1, hit.point); }
                        FreeSlot(idx);
                        return;
                    }
                }

                p.PrevPos = p.Pos;
                p.Pos = newPos;
                p.Vel = newVel;
            }

            // Tracer follow.
            if (p.Tracer != null) { p.Tracer.SetPosition(0, p.PrevPos); p.Tracer.SetPosition(1, p.Pos); }

            p.TimeAlive += dt;
            if (p.TimeAlive > p.MaxTime || p.Pos.y < worldFloorY)
            {
                FreeSlot(idx);
            }
        }

        private void ResolveHit(ref Projectile p, RaycastHit hit)
        {
            // Compute distance for damage falloff.
            float dist = Vector3.Distance(hit.point, p.PrevPos) + Vector3.Distance(p.PrevPos, p.Pos) * 0f; // placeholder; we'll use travelled
            // For simplicity, compute travelled by speed integration approximation:
            float travelled = Vector3.Distance(hit.point, p.Pos - p.Vel * p.TimeAlive); // approximate

            float falloff = p.Profile.DamageFalloffByRange.Evaluate(Mathf.Max(0f, travelled));
            float damage = p.Profile.BaseDamage * Mathf.Clamp(falloff, 0.1f, 1f);

            bool headshot = hit.collider != null && hit.collider.CompareTag("Head");
            if (headshot) damage *= p.Profile.HeadshotMultiplier;

            // Try to apply damage via VitalsSystem on the hit collider's root.
            var vitals = hit.collider.GetComponentInParent<VitalsSystem>();
            if (vitals != null)
            {
                vitals.ApplyDamage(damage, DamageType.Bullet, hit.point, hit.normal, headshot, p.Shooter);
            }
            else
            {
                // Building piece?
                var piece = hit.collider.GetComponentInParent<Northfall.Building.BuildingPiece>();
                if (piece != null) piece.ApplyDamage(damage * 0.7f, p.Shooter);
            }

            // Impact FX.
            if (p.Profile.ImpactPrefab != null)
                Instantiate(p.Profile.ImpactPrefab, hit.point, Quaternion.LookRotation(hit.normal));

            // Hitmarker shake + audio handled by event subscribers.
            EventBus.Publish(new DamageDealtEvent(
                hit.collider.gameObject, p.Shooter, damage, hit.point, hit.normal, headshot, DamageType.Bullet));
        }

        private void FreeSlot(int idx)
        {
            if (_projectiles[idx].Tracer != null)
            {
                Destroy(_projectiles[idx].Tracer.gameObject, 0.4f);
                _projectiles[idx].Tracer = null;
            }
            _projectiles[idx].Alive = false;
            _projectiles[idx].Shooter = null;
            _freeSlots.Push(idx);
        }
    }
}
