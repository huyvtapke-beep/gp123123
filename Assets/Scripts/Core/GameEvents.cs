// -----------------------------------------------------------------------------
// GameEvents.cs
// -----------------------------------------------------------------------------
// All cross-system event payloads in one place. Keeping them centralised makes
// the dependency graph between systems visible at a glance.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Core
{
    public readonly struct DamageDealtEvent
    {
        public readonly GameObject Victim;
        public readonly GameObject Attacker;
        public readonly float Amount;
        public readonly Vector3 HitPoint;
        public readonly Vector3 HitNormal;
        public readonly bool Headshot;
        public readonly DamageType Type;
        public DamageDealtEvent(GameObject v, GameObject a, float amt, Vector3 hp, Vector3 hn, bool head, DamageType t)
        { Victim = v; Attacker = a; Amount = amt; HitPoint = hp; HitNormal = hn; Headshot = head; Type = t; }
    }

    public readonly struct DeathEvent
    {
        public readonly GameObject Victim;
        public readonly GameObject Killer;
        public readonly Vector3 LastHitDir;
        public readonly DamageType FinalBlow;
        public DeathEvent(GameObject v, GameObject k, Vector3 d, DamageType t)
        { Victim = v; Killer = k; LastHitDir = d; FinalBlow = t; }
    }

    public readonly struct VitalsChangedEvent
    {
        public readonly GameObject Owner;
        public readonly float Health;
        public readonly float Calories;
        public readonly float Hydration;
        public readonly float BleedRate;
        public readonly float TemperatureC;
        public readonly float Radiation;
        public VitalsChangedEvent(GameObject o, float h, float c, float hy, float br, float t, float r)
        { Owner = o; Health = h; Calories = c; Hydration = hy; BleedRate = br; TemperatureC = t; Radiation = r; }
    }

    public readonly struct WeaponFiredEvent
    {
        public readonly GameObject Shooter;
        public readonly Vector3 MuzzlePos;
        public readonly Vector3 Direction;
        public readonly float MuzzleVelocity;
        public WeaponFiredEvent(GameObject s, Vector3 p, Vector3 d, float v)
        { Shooter = s; MuzzlePos = p; Direction = d; MuzzleVelocity = v; }
    }

    public readonly struct PiecePlacedEvent
    {
        public readonly GameObject Piece;
        public readonly Vector3 Position;
        public readonly GameObject Builder;
        public PiecePlacedEvent(GameObject p, Vector3 pos, GameObject b)
        { Piece = p; Position = pos; Builder = b; }
    }

    public readonly struct PieceCollapsedEvent
    {
        public readonly GameObject Piece;
        public PieceCollapsedEvent(GameObject p) { Piece = p; }
    }

    public readonly struct CameraShakeEvent
    {
        public readonly float Amplitude;
        public readonly float Duration;
        public readonly float Frequency;
        public CameraShakeEvent(float a, float d, float f) { Amplitude = a; Duration = d; Frequency = f; }
    }

    public enum DamageType : byte
    {
        Generic = 0,
        Bullet,
        Melee,
        Fall,
        Explosion,
        Fire,
        Cold,
        Heat,
        Radiation,
        Bleed,
        Starve,
        Dehydrate,
        Drown,
    }
}
