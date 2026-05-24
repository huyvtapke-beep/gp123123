// -----------------------------------------------------------------------------
// BuildingPiece.cs
// -----------------------------------------------------------------------------
// One piece of placed structure (foundation, wall, floor, roof, doorway, etc.)
//
// Responsibilities:
//   * Track current tier, HP, decay, stability.
//   * Hold a list of sockets (cached at start).
//   * Expose damage / repair API.
//   * Trigger collapse when stability ≤ 0 or HP ≤ 0 (cascade-aware).
//   * Re-skin meshes on tier upgrade.
//   * Persist itself via SaveService (interface declared elsewhere).
//
// Piece kinds (Foundation, Wall, Floor, Roof, Pillar, Doorway) carry different
// "structural roles" that the StabilitySystem uses to flow stability.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;
using Northfall.Core;

namespace Northfall.Building
{
    public enum PieceKind : byte { Foundation, Wall, Floor, Roof, Pillar, Doorway, Stairs, Window }

    [DisallowMultipleComponent]
    public class BuildingPiece : MonoBehaviour
    {
        [Header("Identity")]
        public PieceKind Kind;
        [SerializeField] private MeshRenderer[] renderers;

        [Header("Tiers")]
        [Tooltip("Ordered Twig→Armored. Index by BuildingTierId.")]
        public BuildingTier[] Tiers;
        public BuildingTierId CurrentTierId { get; private set; }

        [Header("Runtime")]
        [SerializeField] private float currentHp;
        [SerializeField] private float stability = 0f;       // 0..1, 1 = bedrock-anchored
        [SerializeField] private float decayAccum;

        public BuildingTier CurrentTier => Tiers[(int)CurrentTierId];
        public float Hp => currentHp;
        public float HpNormalized => Tiers.Length == 0 ? 0f : currentHp / CurrentTier.MaxHp;
        public float Stability => stability;
        public BuildingSocket[] Sockets { get; private set; }
        public ToolCupboard OwningCupboard { get; set; }

        public bool IsFoundation => Kind == PieceKind.Foundation;
        public bool IsGhost { get; private set; }   // placement preview

        private void Awake()
        {
            Sockets = GetComponentsInChildren<BuildingSocket>(true);
            if (Tiers != null && Tiers.Length > 0)
            {
                ApplyTierVisuals(CurrentTierId);
                if (currentHp <= 0f) currentHp = CurrentTier.MaxHp;
            }
        }

        // -----------------------------------------------------------------
        // DAMAGE / REPAIR
        // -----------------------------------------------------------------

        public void ApplyDamage(float amount, GameObject attacker)
        {
            if (IsGhost || amount <= 0f) return;
            currentHp -= amount;
            EventBus.Publish(new CameraShakeEvent(0.04f, 0.06f, 40f));
            if (currentHp <= 0f) Collapse(true);
        }

        public bool RepairOnce(float maxHpDelta)
        {
            if (HpNormalized >= 1f) return false;
            currentHp = Mathf.Min(CurrentTier.MaxHp, currentHp + maxHpDelta);
            return true;
        }

        // -----------------------------------------------------------------
        // DECAY (driven by ToolCupboard or absence thereof)
        // -----------------------------------------------------------------

        public void TickDecay(float dt, bool hasUpkeep)
        {
            if (IsGhost) return;
            if (hasUpkeep) { decayAccum = 0f; return; }
            decayAccum += dt;
            float ratePerMin = CurrentTier.DecayRatePerMinute;
            if (decayAccum > 60f / Mathf.Max(ratePerMin, 0.001f))
            {
                decayAccum = 0f;
                currentHp -= 1f;
                if (currentHp <= 0f) Collapse(false);
            }
        }

        // -----------------------------------------------------------------
        // STABILITY
        // -----------------------------------------------------------------

        // Set by the StabilitySystem solver. Pieces with stability ≤ 0 collapse.
        public void SetStability(float s)
        {
            stability = s;
            if (!IsGhost && stability <= 0.001f && !IsFoundation) Collapse(true);
        }

        public float StabilityContribution => CurrentTier != null ? CurrentTier.StabilityContribution : 0.2f;

        // -----------------------------------------------------------------
        // COLLAPSE
        // -----------------------------------------------------------------

        public void Collapse(bool propagate)
        {
            // Detach all bound sockets.
            for (int i = 0; i < Sockets.Length; i++)
            {
                var s = Sockets[i];
                if (s == null) continue;
                if (s.BoundTo != null)
                {
                    var neighbour = s.BoundTo.Owner;
                    s.Unbind();
                    if (propagate && neighbour != null)
                        StabilitySystem.Instance?.MarkDirty(neighbour);
                }
            }
            EventBus.Publish(new PieceCollapsedEvent(gameObject));
            // Optional: convert to rigidbody chunks for impact. Left for prefab variant.
            Destroy(gameObject);
        }

        // -----------------------------------------------------------------
        // TIER / UPGRADE
        // -----------------------------------------------------------------

        public bool TryUpgrade(BuildingTierId toTier, IInventory inv)
        {
            if ((int)toTier <= (int)CurrentTierId) return false;
            if (toTier == CurrentTierId) return false;
            if ((int)toTier >= Tiers.Length || Tiers[(int)toTier] == null) return false;
            var def = Tiers[(int)toTier];
            // Check resources.
            if (!inv.HasResources(def.UpgradeWoodCost, def.UpgradeStoneCost, def.UpgradeMetalCost, def.UpgradeHQMCost))
                return false;
            inv.ConsumeResources(def.UpgradeWoodCost, def.UpgradeStoneCost, def.UpgradeMetalCost, def.UpgradeHQMCost);

            CurrentTierId = toTier;
            currentHp = def.MaxHp;
            ApplyTierVisuals(toTier);
            if (def.UpgradeSound) AudioSource.PlayClipAtPoint(def.UpgradeSound, transform.position);
            EventBus.Publish(new CameraShakeEvent(0.03f, 0.08f, 30f));
            return true;
        }

        private void ApplyTierVisuals(BuildingTierId tier)
        {
            if (renderers == null || renderers.Length == 0) return;
            var t = Tiers[(int)tier];
            if (t.Materials != null && t.Materials.Length > 0)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    int m = Mathf.Min(i, t.Materials.Length - 1);
                    if (renderers[i] != null && t.Materials[m] != null)
                        renderers[i].sharedMaterial = t.Materials[m];
                }
            }
        }

        // -----------------------------------------------------------------
        // GHOST MODE (used by placement preview)
        // -----------------------------------------------------------------

        public void SetGhost(bool ghost, bool valid)
        {
            IsGhost = ghost;
            if (renderers != null)
            {
                foreach (var r in renderers)
                {
                    if (r == null) continue;
                    if (ghost)
                    {
                        var mat = new Material(r.sharedMaterial) { color = valid ? new Color(0.4f, 1f, 0.4f, 0.6f) : new Color(1f, 0.3f, 0.3f, 0.5f) };
                        r.material = mat;
                    }
                }
            }
            // Disable colliders on ghost so it doesn't push the player around.
            foreach (var c in GetComponentsInChildren<Collider>(true))
                c.isTrigger = ghost;
        }

        public BuildingSocket[] GetCompatibleSocketsFor(BuildingSocket world)
        {
            // Sockets that could bind to a world-side socket.
            var list = new List<BuildingSocket>();
            foreach (var s in Sockets) if (s != null && s.CanBindTo(world)) list.Add(s);
            return list.ToArray();
        }
    }

    public interface IInventory
    {
        bool HasResources(float wood, float stone, float metal, float hqm);
        void ConsumeResources(float wood, float stone, float metal, float hqm);
    }
}
