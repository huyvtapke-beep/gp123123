// -----------------------------------------------------------------------------
// VitalsSystem.cs
// -----------------------------------------------------------------------------
// One component, five tightly coupled subsystems: Metabolism (calories +
// hydration), Health regen, Bleeding, Temperature, Radiation. Kept together
// because they share so much per-frame state that splitting them into separate
// MonoBehaviours would double the bookkeeping.
//
// The system is server-authoritative: clients receive deltas via the
// VitalsSnapshot replication struct. The client uses a local copy purely for
// UI prediction — any divergence is overwritten on the next snapshot.
//
// Design notes:
//   * Time-scaled rates use "per real-time minute" because survival sims tune
//     better that way. We convert internally to per-second.
//   * All damage flows through ApplyDamage() so we have one place to gate
//     god-mode / armour / event hooks.
//   * Wetness uses an exponential dry curve. Wind & temperature feed back.
//   * Radiation has both an instantaneous source rate and a stored body load
//     that decays slowly when out of zones.
//   * Body temperature has its own thermodynamics — the body resists with
//     metabolic heat, so cold doesn't kill you instantly even in a snow biome.
// -----------------------------------------------------------------------------

using System;
using UnityEngine;
using Northfall.Core;

namespace Northfall.Vitals
{
    public interface IArmorProvider
    {
        // Returns: damageAfterArmor, didArmorAbsorb
        (float damage, bool absorbed) FilterIncoming(float incoming, DamageType type, Vector3 hitPoint, Vector3 hitNormal, bool headshot);
    }

    [DisallowMultipleComponent]
    public class VitalsSystem : MonoBehaviour
    {
        // -----------------------------------------------------------------
        // CORE STATS (designer-facing maxima)
        // -----------------------------------------------------------------

        [Header("Health")]
        [SerializeField] private float healthMax = 100f;
        [SerializeField] private float regenPerMinute = 6f;
        [SerializeField] private float regenLockSeconds = 5f;
        [SerializeField] private float minCaloriesForRegen = 500f;
        [SerializeField] private float minHydrationForRegen = 30f;

        [Header("Metabolism")]
        [SerializeField] private float caloriesMax = 2000f;
        [SerializeField] private float caloriesStart = 1500f;
        [SerializeField] private float caloriesIdlePerMin = 1.2f;     // ~70 kcal/hr
        [SerializeField] private float caloriesActivePerMin = 4.0f;
        [SerializeField] private float caloriesSprintPerMin = 9.0f;
        [SerializeField] private float caloriesColdMultiplier = 1.4f; // shivering burns more
        [SerializeField] private float caloriesHeatMultiplier = 1.2f;

        [Header("Hydration")]
        [SerializeField] private float hydrationMax = 250f;
        [SerializeField] private float hydrationStart = 200f;
        [SerializeField] private float hydrationIdlePerMin = 0.4f;
        [SerializeField] private float hydrationActivePerMin = 1.4f;
        [SerializeField] private float hydrationSprintPerMin = 2.6f;
        [SerializeField] private float hydrationHeatMultiplier = 1.6f;

        [Header("Starvation / Dehydration")]
        [SerializeField] private float starvationDamagePerMin = 5f;
        [SerializeField] private float dehydrationDamagePerMin = 8f;

        [Header("Bleeding")]
        [SerializeField] private float bleedRateMax = 20f;       // hp/min
        [SerializeField] private float bleedDecayPerMin = 1.0f;  // natural clotting
        [SerializeField] private float bandageHeal = 6f;

        [Header("Temperature")]
        [SerializeField] private float bodyTempStart = 36.6f;
        [SerializeField] private float bodyTempMin = 25f;
        [SerializeField] private float bodyTempMax = 42f;
        [SerializeField] private float thermalInertia = 0.08f;   // higher = slower to change
        [SerializeField] private float wetEvapMultiplier = 1.8f;
        [SerializeField] private float wetnessDryPerMin = 6f;
        [SerializeField] private float hypoThresholdC = 34.5f;
        [SerializeField] private float hyperThresholdC = 38.5f;
        [SerializeField] private float hypoDamagePerMin = 4f;
        [SerializeField] private float hyperDamagePerMin = 4f;

        [Header("Radiation")]
        [SerializeField] private float radiationMax = 500f;
        [SerializeField] private float radiationDecayPerMin = 4f;
        [SerializeField] private float radiationVomitThreshold = 200f;
        [SerializeField] private float radiationDamageStart = 100f;
        [SerializeField] private float radiationDamagePerMin = 6f;

        // -----------------------------------------------------------------
        // RUNTIME
        // -----------------------------------------------------------------

        public float Health { get; private set; }
        public float Calories { get; private set; }
        public float Hydration { get; private set; }
        public float BleedRate { get; private set; }
        public float BodyTemperatureC { get; private set; }
        public float Wetness { get; private set; }          // 0..1
        public float Radiation { get; private set; }
        public float AmbientTemperatureC { get; set; } = 22f; // set by biome system
        public float ClothingInsulation { get; set; } = 0.4f; // 0..1, set by inventory
        public float WindChillC { get; set; } = 0f;
        public float RadiationSourceRatePerSec { get; set; } = 0f; // set by rad zones
        public bool IsDead => Health <= 0f;
        public float MovementMultiplier { get; private set; } = 1f;
        public bool IsBleeding => BleedRate > 0.05f;
        public bool IsHypothermic => BodyTemperatureC < hypoThresholdC;
        public bool IsHyperthermic => BodyTemperatureC > hyperThresholdC;
        public bool IsStarving => Calories < 100f;
        public bool IsDehydrated => Hydration < 30f;

        private float _regenLockUntil;
        private GameObject _lastAttacker;
        private DamageType _lastBlow;
        private Vector3 _lastHitDir;

        [SerializeField] private MonoBehaviour armorProviderReference; // optional, implements IArmorProvider
        private IArmorProvider _armor;

        public event Action<DamageDealtEvent> OnDamaged;
        public event Action<DeathEvent> OnDied;
        public event Action<VitalsChangedEvent> OnChanged;

        // Rolling change accumulator so we don't fire OnChanged every micro-tick.
        private float _changeAccum;
        private const float CHANGE_BROADCAST_INTERVAL = 0.2f;

        // -----------------------------------------------------------------
        // UNITY
        // -----------------------------------------------------------------

        private void Awake()
        {
            Health = healthMax;
            Calories = caloriesStart;
            Hydration = hydrationStart;
            BodyTemperatureC = bodyTempStart;
            BleedRate = 0f;
            Wetness = 0f;
            Radiation = 0f;
            if (armorProviderReference is IArmorProvider ap) _armor = ap;
        }

        private void Update()
        {
            if (IsDead) return;
            float dt = Time.deltaTime;
            float perMinDt = dt / 60f;

            TickMetabolism(perMinDt);
            TickBleeding(perMinDt);
            TickTemperature(dt);
            TickRadiation(perMinDt);
            TickHealth(perMinDt);
            TickMovementModifier();

            _changeAccum += dt;
            if (_changeAccum >= CHANGE_BROADCAST_INTERVAL)
            {
                _changeAccum = 0f;
                Broadcast();
            }
        }

        // -----------------------------------------------------------------
        // METABOLISM
        // -----------------------------------------------------------------

        private void TickMetabolism(float perMinDt)
        {
            // Activity inferred from velocity at gameObject; the player controller
            // sets this hint each frame for performance.
            float caloriesRate = MovementActivity switch
            {
                ActivityLevel.Idle => caloriesIdlePerMin,
                ActivityLevel.Active => caloriesActivePerMin,
                ActivityLevel.Sprint => caloriesSprintPerMin,
                _ => caloriesIdlePerMin,
            };
            float hydrationRate = MovementActivity switch
            {
                ActivityLevel.Idle => hydrationIdlePerMin,
                ActivityLevel.Active => hydrationActivePerMin,
                ActivityLevel.Sprint => hydrationSprintPerMin,
                _ => hydrationIdlePerMin,
            };

            if (IsHypothermic) caloriesRate *= caloriesColdMultiplier;
            if (IsHyperthermic)
            {
                caloriesRate *= caloriesHeatMultiplier;
                hydrationRate *= hydrationHeatMultiplier;
            }

            Calories  = Mathf.Max(0f, Calories  - caloriesRate  * perMinDt);
            Hydration = Mathf.Max(0f, Hydration - hydrationRate * perMinDt);

            // Starvation / dehydration damage.
            if (IsStarving)
                ApplyDamageInternal(starvationDamagePerMin * perMinDt, DamageType.Starve, transform.position, Vector3.up, false, null, false);
            if (IsDehydrated)
                ApplyDamageInternal(dehydrationDamagePerMin * perMinDt, DamageType.Dehydrate, transform.position, Vector3.up, false, null, false);
        }

        public enum ActivityLevel : byte { Idle, Active, Sprint }
        public ActivityLevel MovementActivity { get; set; } = ActivityLevel.Idle;

        // -----------------------------------------------------------------
        // BLEEDING
        // -----------------------------------------------------------------

        private void TickBleeding(float perMinDt)
        {
            if (BleedRate <= 0f) return;
            // Bleeding does damage proportional to rate.
            float dmg = BleedRate * perMinDt;
            ApplyDamageInternal(dmg, DamageType.Bleed, transform.position, Vector3.up, false, null, false);
            // Slow natural decay.
            BleedRate = Mathf.Max(0f, BleedRate - bleedDecayPerMin * perMinDt);
        }

        public void AddBleed(float ratePerMin)
        {
            BleedRate = Mathf.Min(bleedRateMax, BleedRate + ratePerMin);
        }

        public void ApplyBandage()
        {
            BleedRate = Mathf.Max(0f, BleedRate - bandageHeal);
            Health = Mathf.Min(healthMax, Health + 5f);
        }

        public void ApplyTourniquet()
        {
            BleedRate = 0f;
        }

        // -----------------------------------------------------------------
        // TEMPERATURE
        // -----------------------------------------------------------------

        private void TickTemperature(float dt)
        {
            // Effective external temp: ambient + radiation heat - windChill * (1 - clothing)
            float exposed = 1f - Mathf.Clamp01(ClothingInsulation);
            float effExt = AmbientTemperatureC + WindChillC * exposed;
            // Wetness amplifies cooling toward ambient.
            float wetAmp = 1f + Wetness * (wetEvapMultiplier - 1f);
            // Body resists at metabolic baseline of 36.6.
            float delta = (effExt - BodyTemperatureC) * wetAmp;
            // Apply with thermal inertia. dt-stable via exp decay.
            float k = 1f - Mathf.Exp(-thermalInertia * dt);
            BodyTemperatureC = Mathf.Clamp(BodyTemperatureC + delta * k, bodyTempMin, bodyTempMax);

            // Wetness dries out over time (faster in heat, slower in cold/rain).
            float dryRate = wetnessDryPerMin / 60f;
            if (AmbientTemperatureC > 25f) dryRate *= 1.6f;
            if (AmbientTemperatureC < 5f) dryRate *= 0.4f;
            Wetness = Mathf.Max(0f, Wetness - dryRate * dt);

            // Damage from extremes.
            float perMinDt = dt / 60f;
            if (IsHypothermic)
            {
                float severity = Mathf.InverseLerp(hypoThresholdC, bodyTempMin, BodyTemperatureC);
                ApplyDamageInternal(hypoDamagePerMin * severity * perMinDt, DamageType.Cold, transform.position, Vector3.up, false, null, false);
            }
            if (IsHyperthermic)
            {
                float severity = Mathf.InverseLerp(hyperThresholdC, bodyTempMax, BodyTemperatureC);
                ApplyDamageInternal(hyperDamagePerMin * severity * perMinDt, DamageType.Heat, transform.position, Vector3.up, false, null, false);
            }
        }

        public void ApplyWetness(float amount01)
        {
            Wetness = Mathf.Clamp01(Wetness + amount01);
        }

        // -----------------------------------------------------------------
        // RADIATION
        // -----------------------------------------------------------------

        private void TickRadiation(float perMinDt)
        {
            // Source rate is rads/sec from current zones; integrate into body load.
            Radiation += RadiationSourceRatePerSec * (perMinDt * 60f);
            // Decay when not in a rad zone (or even slightly while in one).
            Radiation = Mathf.Max(0f, Radiation - radiationDecayPerMin * perMinDt);
            Radiation = Mathf.Min(radiationMax, Radiation);

            if (Radiation > radiationDamageStart)
            {
                float severity = Mathf.InverseLerp(radiationDamageStart, radiationMax, Radiation);
                ApplyDamageInternal(radiationDamagePerMin * severity * perMinDt, DamageType.Radiation, transform.position, Vector3.up, false, null, false);
            }
        }

        public void ApplyAntiRad(float amount) => Radiation = Mathf.Max(0f, Radiation - amount);

        // -----------------------------------------------------------------
        // HEALTH REGEN
        // -----------------------------------------------------------------

        private void TickHealth(float perMinDt)
        {
            if (Time.time < _regenLockUntil) return;
            if (Calories < minCaloriesForRegen || Hydration < minHydrationForRegen) return;
            if (BleedRate > 0.1f) return;
            Health = Mathf.Min(healthMax, Health + regenPerMinute * perMinDt);
        }

        // -----------------------------------------------------------------
        // MOVEMENT MODIFIER (consumed by PlayerController)
        // -----------------------------------------------------------------

        private void TickMovementModifier()
        {
            float m = 1f;
            // Wounded penalty
            if (Health < 30f) m *= 0.8f;
            // Hypo/hyperthermic stiffness
            if (IsHypothermic) m *= 0.85f;
            if (IsHyperthermic) m *= 0.9f;
            // Starvation
            if (IsStarving) m *= 0.8f;
            if (IsDehydrated) m *= 0.85f;
            // Heavy bleeding makes you slower
            if (BleedRate > 8f) m *= 0.9f;
            MovementMultiplier = m;
        }

        // -----------------------------------------------------------------
        // DAMAGE / HEALING API
        // -----------------------------------------------------------------

        public void ApplyDamage(float amount, DamageType type, Vector3 hitPoint, Vector3 hitNormal, bool headshot, GameObject attacker)
        {
            ApplyDamageInternal(amount, type, hitPoint, hitNormal, headshot, attacker, true);
        }

        private void ApplyDamageInternal(float amount, DamageType type, Vector3 hitPoint, Vector3 hitNormal, bool headshot, GameObject attacker, bool external)
        {
            if (IsDead || amount <= 0f) return;

            float final = amount;
            if (external)
            {
                if (headshot) final *= 2.2f;
                if (_armor != null)
                {
                    var f = _armor.FilterIncoming(final, type, hitPoint, hitNormal, headshot);
                    final = f.damage;
                }
                // Bullet/melee adds bleed.
                if (type == DamageType.Bullet) AddBleed(Mathf.Clamp(final * 0.35f, 0f, 6f));
                else if (type == DamageType.Melee) AddBleed(Mathf.Clamp(final * 0.18f, 0f, 3f));
            }

            Health = Mathf.Max(0f, Health - final);
            _regenLockUntil = Time.time + regenLockSeconds;

            if (external)
            {
                _lastAttacker = attacker;
                _lastBlow = type;
                _lastHitDir = (hitPoint - transform.position).normalized;
                var evt = new DamageDealtEvent(gameObject, attacker, final, hitPoint, hitNormal, headshot, type);
                OnDamaged?.Invoke(evt);
                EventBus.Publish(evt);

                // Big hits shake the camera.
                if (final > 5f) EventBus.Publish(new CameraShakeEvent(Mathf.Clamp(final / 40f, 0.05f, 0.25f), 0.18f, 32f));
            }

            if (Health <= 0f) Die();
        }

        public void Heal(float amount)
        {
            if (IsDead || amount <= 0f) return;
            Health = Mathf.Min(healthMax, Health + amount);
        }

        public void Eat(float calories) { Calories  = Mathf.Min(caloriesMax,  Calories  + calories); }
        public void Drink(float ml)     { Hydration = Mathf.Min(hydrationMax, Hydration + ml); }

        // -----------------------------------------------------------------
        // DEATH
        // -----------------------------------------------------------------

        private void Die()
        {
            var evt = new DeathEvent(gameObject, _lastAttacker, _lastHitDir, _lastBlow);
            OnDied?.Invoke(evt);
            EventBus.Publish(evt);
        }

        // -----------------------------------------------------------------
        // BROADCAST
        // -----------------------------------------------------------------

        private void Broadcast()
        {
            var evt = new VitalsChangedEvent(gameObject, Health, Calories, Hydration, BleedRate, BodyTemperatureC, Radiation);
            OnChanged?.Invoke(evt);
            EventBus.Publish(evt);
        }

        // -----------------------------------------------------------------
        // REPLICATION SNAPSHOT
        // -----------------------------------------------------------------

        public struct VitalsSnapshot
        {
            public float H, C, Hy, B, T, R, W;
        }
        public VitalsSnapshot CaptureSnapshot() => new VitalsSnapshot {
            H = Health, C = Calories, Hy = Hydration, B = BleedRate, T = BodyTemperatureC, R = Radiation, W = Wetness
        };
        public void ApplySnapshot(in VitalsSnapshot s)
        {
            Health = s.H; Calories = s.C; Hydration = s.Hy; BleedRate = s.B;
            BodyTemperatureC = s.T; Radiation = s.R; Wetness = s.W;
        }
    }
}
