// -----------------------------------------------------------------------------
// RecoilPattern.cs
// -----------------------------------------------------------------------------
// Designer-authored recoil shape per weapon. Three independent curves drive
// pitch (vertical kick), yaw (left/right drift), and roll (cant). They're
// indexed by *shot count* over a magazine — the same shape so memorising the
// pattern is a learnable skill, exactly like in competitive shooters.
//
// At runtime we apply:
//    finalPitch = curvePitch(shotIndex) + RNG * jitter * (1 - ergonomics)
//    finalYaw   = curveYaw  (shotIndex) + RNG * jitter * (1 - ergonomics)
//    finalRoll  = curveRoll (shotIndex)
//
// Hipfire scales the magnitude up; ADS scales it down. Crouch/prone trim
// further. Wounded players take a multiplier penalty so the gun jumps harder.
// -----------------------------------------------------------------------------

using UnityEngine;
using Northfall.Core;

namespace Northfall.Weapons
{
    [CreateAssetMenu(menuName = "Northfall/Weapons/Recoil Pattern", fileName = "Recoil_")]
    public class RecoilPattern : ScriptableObject
    {
        [Header("Curves (X = shot index 0..magSize-1, Y = degrees)")]
        public AnimationCurve PitchCurve = AnimationCurve.Linear(0, 1.5f, 30, 4f);
        public AnimationCurve YawCurve   = AnimationCurve.Linear(0, 0f,    30, 0f);
        public AnimationCurve RollCurve  = AnimationCurve.Linear(0, 0f,    30, 0f);

        [Header("Scaling")]
        public float HipMultiplier = 1.0f;
        public float AdsMultiplier = 0.55f;
        public float CrouchMultiplier = 0.85f;
        public float ProneMultiplier = 0.65f;

        [Header("Jitter")]
        [Range(0f, 1f)] public float JitterDegrees = 0.6f;
        [Tooltip("Weapon ergonomics 0..1 — 1 = no jitter applied.")]
        [Range(0f, 1f)] public float Ergonomics = 0.7f;

        [Header("Recovery")]
        public float ResetSecondsAfterStop = 0.35f;
        public float ResetEase = 8f;

        // Stateless evaluation. Caller manages shotIndex / aiming flags.
        public Vector3 Evaluate(int shotIndex, bool ads, bool crouch, bool prone, uint hashSeed)
        {
            float scale = HipMultiplier;
            if (ads) scale *= AdsMultiplier;
            if (prone) scale *= ProneMultiplier;
            else if (crouch) scale *= CrouchMultiplier;

            float p = PitchCurve.Evaluate(shotIndex) * scale;
            float y = YawCurve.Evaluate(shotIndex) * scale;
            float r = RollCurve.Evaluate(shotIndex) * scale;

            float jx = (MathUtil.Hash01(hashSeed) - 0.5f) * 2f * JitterDegrees * (1f - Ergonomics);
            float jy = (MathUtil.Hash01(hashSeed * 7919u + 3u) - 0.5f) * 2f * JitterDegrees * (1f - Ergonomics);

            return new Vector3(p + jx, y + jy, r);
        }
    }
}
