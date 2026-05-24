// -----------------------------------------------------------------------------
// ToolCupboard.cs
// -----------------------------------------------------------------------------
// The base authority. Anything within `radius` is considered "claimed" by this
// TC. The TC pays an upkeep cost per minute from its internal stash, summed
// across all owned pieces. If the stash is empty when upkeep ticks, owned
// pieces start to decay at their tier's natural rate.
//
// The TC is also the territory authority: it tracks which player(s) are on the
// authorisation list and other players cannot build, upgrade, or open doors
// inside its radius.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;

namespace Northfall.Building
{
    [DisallowMultipleComponent]
    public class ToolCupboard : MonoBehaviour
    {
        [Header("Authority")]
        [SerializeField] private float radius = 30f;
        [SerializeField] private float upkeepIntervalSeconds = 60f;

        [Header("Upkeep cost per minute (sum of owned pieces)")]
        [SerializeField] private float woodPerMinute = 5f;
        [SerializeField] private float stonePerMinute = 5f;
        [SerializeField] private float metalPerMinute = 2f;
        [SerializeField] private float hqmPerMinute = 0.2f;

        // Internal stash.
        public float Wood, Stone, Metal, HQM;

        [Header("Authorisation")]
        [SerializeField] private List<string> authorisedSteamIds = new();

        private float _accum;
        private readonly List<BuildingPiece> _owned = new(64);

        public bool IsAuthorised(string playerId) =>
            string.IsNullOrEmpty(playerId) || authorisedSteamIds.Contains(playerId);

        public void Authorise(string id) { if (!authorisedSteamIds.Contains(id)) authorisedSteamIds.Add(id); }
        public void Deauthorise(string id) { authorisedSteamIds.Remove(id); }
        public void ClearAuth() => authorisedSteamIds.Clear();

        public void DepositWood(float a) => Wood += a;
        public void DepositStone(float a) => Stone += a;
        public void DepositMetal(float a) => Metal += a;
        public void DepositHQM(float a) => HQM += a;

        private void Start()
        {
            RescanOwnedPieces();
        }

        private void Update()
        {
            _accum += Time.deltaTime;
            if (_accum < upkeepIntervalSeconds) return;
            _accum = 0f;
            TickUpkeep();
        }

        public bool Contains(Vector3 pos) => (pos - transform.position).sqrMagnitude <= radius * radius;

        public void RescanOwnedPieces()
        {
            _owned.Clear();
            // For prototype: scan all BuildingPieces. In production, the SocketRegistry
            // (or a dedicated TerritoryService) would index pieces by TC for O(1) lookup.
            var all = FindObjectsByType<BuildingPiece>(FindObjectsSortMode.None);
            foreach (var p in all)
            {
                if (p == null) continue;
                if (Contains(p.transform.position))
                {
                    p.OwningCupboard = this;
                    _owned.Add(p);
                }
            }
        }

        private void TickUpkeep()
        {
            float w = 0f, s = 0f, m = 0f, h = 0f;
            for (int i = 0; i < _owned.Count; i++)
            {
                var p = _owned[i];
                if (p == null) continue;
                switch (p.CurrentTierId)
                {
                    case BuildingTierId.Twig:       w += 0.5f; break;
                    case BuildingTierId.Wood:       w += 1f;   break;
                    case BuildingTierId.Stone:      s += 1.5f; break;
                    case BuildingTierId.SheetMetal: m += 0.8f; break;
                    case BuildingTierId.Armored:    h += 0.3f; break;
                }
            }

            // Scale by configured rates (treated as multipliers for per-minute totals).
            w *= woodPerMinute / 5f;
            s *= stonePerMinute / 5f;
            m *= metalPerMinute / 2f;
            h *= hqmPerMinute / 0.2f;

            bool hasUpkeep = Wood >= w && Stone >= s && Metal >= m && HQM >= h;
            if (hasUpkeep)
            {
                Wood -= w; Stone -= s; Metal -= m; HQM -= h;
            }

            // Apply decay tick to each owned piece, telling it whether it's currently paid.
            float dtPerOwned = upkeepIntervalSeconds;
            for (int i = 0; i < _owned.Count; i++)
                _owned[i]?.TickDecay(dtPerOwned, hasUpkeep);
        }
    }
}
