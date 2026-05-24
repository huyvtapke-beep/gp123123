// -----------------------------------------------------------------------------
// BuildingTier.cs
// -----------------------------------------------------------------------------
// Data-driven definition for a single material tier (Twig → Wood → Stone →
// SheetMetal → Armored). Designers stamp out ScriptableObjects, balance them
// in tables, and the building pieces look them up at runtime.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Building
{
    public enum BuildingTierId : byte
    {
        Twig = 0,
        Wood,
        Stone,
        SheetMetal,
        Armored,
    }

    [CreateAssetMenu(menuName = "Northfall/Building/Tier", fileName = "Tier_")]
    public class BuildingTier : ScriptableObject
    {
        public BuildingTierId Id;
        public string DisplayName = "Twig";
        public Color Tint = Color.white;
        public Material[] Materials;   // applied to mesh renderers on upgrade
        public float MaxHp = 250f;
        public float DecayRatePerMinute = 0.4f;
        public float StabilityContribution = 0.3f; // how much stability flows through this tier
        public float UpgradeWoodCost = 0;
        public float UpgradeStoneCost = 0;
        public float UpgradeMetalCost = 0;
        public float UpgradeHQMCost = 0;
        public AudioClip UpgradeSound;
    }
}
