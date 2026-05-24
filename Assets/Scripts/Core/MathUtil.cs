// -----------------------------------------------------------------------------
// MathUtil.cs
// -----------------------------------------------------------------------------
// Hot-path math helpers used across player, ballistics, stability.
// All methods are pure and aggressive-inlined where it matters.
// -----------------------------------------------------------------------------

using System.Runtime.CompilerServices;
using UnityEngine;

namespace Northfall.Core
{
    public static class MathUtil
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothDampAngle(float current, float target, ref float vel, float smoothTime, float dt)
        {
            // Critically damped spring. Match Unity's Mathf.SmoothDamp behaviour but
            // without the angle modulo cost when we know we're in -180..180.
            float omega = 2f / Mathf.Max(smoothTime, 0.0001f);
            float x = omega * dt;
            float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            float change = current - target;
            float temp = (vel + omega * change) * dt;
            vel = (vel - omega * temp) * exp;
            return target + (change + temp) * exp;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Remap(float v, float a, float b, float c, float d)
        {
            if (b - a == 0f) return c;
            return c + (v - a) * (d - c) / (b - a);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ExpDecay(float a, float b, float decay, float dt)
        {
            // Frame-rate independent lerp.
            return b + (a - b) * Mathf.Exp(-decay * dt);
        }

        // Deterministic seeded noise — used by recoil jitter so identical inputs
        // give identical patterns on client + server (necessary for prediction).
        public static float Hash01(uint seed)
        {
            seed = (seed ^ 61u) ^ (seed >> 16);
            seed *= 9u;
            seed ^= seed >> 4;
            seed *= 0x27d4eb2du;
            seed ^= seed >> 15;
            return (seed & 0xffffffu) / (float)0xffffff;
        }
    }
}
