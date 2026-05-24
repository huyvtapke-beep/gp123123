// -----------------------------------------------------------------------------
// BallisticProfile.cs
// -----------------------------------------------------------------------------
// ScriptableObject describing a projectile's physical & damage parameters.
// Two pistols can share gun anim but have totally different ballistics by
// pointing at different profiles.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Weapons
{
    [CreateAssetMenu(menuName = "Northfall/Weapons/Ballistic Profile", fileName = "Ballistic_")]
    public class BallisticProfile : ScriptableObject
    {
        [Header("Physics")]
        public float MuzzleVelocity = 380f;     // m/s
        public float Mass = 0.008f;             // kg (5.56mm ≈ 4g, 7.62 ≈ 9.7g)
        public float DragCoefficient = 0.295f;  // typical for spitzer rounds
        public float CrossSection = 2.5e-5f;    // m^2 for 5.56mm
        public float AirDensity = 1.225f;       // kg/m^3 at sea level
        public float Gravity = -9.81f;
        public bool  UseFullDrag = true;        // false = quadratic drag with simplified k

        [Header("Damage")]
        public float BaseDamage = 35f;
        public AnimationCurve DamageFalloffByRange = AnimationCurve.Linear(0f, 1f, 200f, 0.6f);
        public float HeadshotMultiplier = 2.2f;
        public float PenetrationPower = 10f;       // material energy threshold
        public LayerMask HitMask = ~0;

        [Header("Visual")]
        public GameObject TracerPrefab;            // tracer line/effect
        public GameObject ImpactPrefab;            // sparks/blood prefab variants chosen by tag
        public AudioClip  CrackSupersonicClip;     // played near target if v > 343 m/s

        [Header("Sim")]
        public float MaxTravelSeconds = 4f;
        public int   MaxSubsteps = 16;             // per FixedUpdate
        public float MaxSubstepDistance = 1.5f;    // m
    }
}
