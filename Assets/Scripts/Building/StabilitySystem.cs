// -----------------------------------------------------------------------------
// StabilitySystem.cs
// -----------------------------------------------------------------------------
// Graph-based stability solver. Reproduces the Rust "structures collapse when
// their support is destroyed" feel.
//
// Model:
//   * Foundations have stability = 1.0 (anchored to terrain).
//   * Every other piece inherits stability from neighbouring pieces bound via
//     sockets, minus a per-edge decay term (1 - tier.StabilityContribution).
//   * Stability is computed by BFS from all foundations through the socket
//     graph. Pieces unreachable from any foundation get stability 0 and
//     collapse.
//
// Performance:
//   * We never re-solve the whole base. The solver maintains a set of "dirty"
//     pieces; when a piece is damaged, placed, or its neighbour collapses, it
//     is marked dirty. A small batched pass processes the dirty set + their
//     dependents every fixed interval.
//   * Visited set is a HashSet<int> by instance id; allocation is amortised
//     across ticks by reusing buffers.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;
using Northfall.Core;

namespace Northfall.Building
{
    public class StabilitySystem : MonoBehaviour
    {
        public static StabilitySystem Instance { get; private set; }

        [SerializeField] private float solveInterval = 0.2f;
        [SerializeField] private int   maxPiecesPerTick = 128;
        [SerializeField] private float minStabilityCollapse = 0.005f;

        private float _accum;
        private readonly HashSet<BuildingPiece> _dirty = new();
        private readonly Queue<BuildingPiece> _work = new();
        private readonly List<BuildingSocket> _scratchNeighbours = new(8);

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            EventBus.Subscribe<PiecePlacedEvent>(OnPlaced);
            EventBus.Subscribe<PieceCollapsedEvent>(OnCollapsed);
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            EventBus.Unsubscribe<PiecePlacedEvent>(OnPlaced);
            EventBus.Unsubscribe<PieceCollapsedEvent>(OnCollapsed);
        }

        public void MarkDirty(BuildingPiece p)
        {
            if (p != null) _dirty.Add(p);
        }

        private void Update()
        {
            _accum += Time.deltaTime;
            if (_accum < solveInterval) return;
            _accum = 0f;
            Solve();
        }

        // Solve the dirty subgraph. Conservative: we re-evaluate the dirty set
        // plus any piece reachable from it via the socket graph (up to maxPiecesPerTick).
        private void Solve()
        {
            if (_dirty.Count == 0) return;

            // Seed the work queue with the dirty set's connected component(s).
            var visited = new HashSet<BuildingPiece>();
            _work.Clear();
            foreach (var d in _dirty)
            {
                if (d == null) continue;
                if (visited.Add(d)) _work.Enqueue(d);
            }
            _dirty.Clear();

            // Expand to neighbours so propagation captures cascades.
            // (Bounded by maxPiecesPerTick to avoid pathological hitches.)
            var component = new List<BuildingPiece>(64);
            while (_work.Count > 0 && component.Count < maxPiecesPerTick)
            {
                var p = _work.Dequeue();
                if (p == null) continue;
                component.Add(p);
                foreach (var s in p.Sockets)
                {
                    if (s == null || s.BoundTo == null) continue;
                    var n = s.BoundTo.Owner;
                    if (n != null && visited.Add(n)) _work.Enqueue(n);
                }
            }

            // Two-pass: reset all to 0 (foundations to 1), then iterate to
            // fixed point with BFS expansion. We bound iterations because the
            // worst-case graph diameter is small (typical base ≤ 50 deep).
            const int MAX_ITER = 24;
            for (int i = 0; i < component.Count; i++)
            {
                var p = component[i];
                p.SetStability(p.IsFoundation ? 1f : 0f);
            }

            for (int iter = 0; iter < MAX_ITER; iter++)
            {
                bool changed = false;
                for (int i = 0; i < component.Count; i++)
                {
                    var p = component[i];
                    if (p == null) continue;
                    if (p.IsFoundation) continue;

                    float best = 0f;
                    foreach (var s in p.Sockets)
                    {
                        if (s == null || s.BoundTo == null) continue;
                        var n = s.BoundTo.Owner;
                        if (n == null) continue;
                        // Stability flow: take neighbour's stability * its contribution.
                        // Cap so it can never increase: pieces are weaker than what supports them.
                        float flow = n.Stability * Mathf.Clamp01(n.StabilityContribution + 0.4f);
                        // Walls flow more easily from below than from sides; bias by kind.
                        flow *= EdgeBias(n.Kind, p.Kind, n.transform.position, p.transform.position);
                        if (flow > best) best = flow;
                    }

                    if (best + 1e-4f < p.Stability) { p.SetStability(best); changed = true; }
                    else if (best > p.Stability + 1e-4f) { p.SetStability(best); changed = true; }
                }
                if (!changed) break;
            }

            // After settling, any piece below the threshold collapses.
            for (int i = 0; i < component.Count; i++)
            {
                var p = component[i];
                if (p == null) continue;
                if (!p.IsFoundation && p.Stability <= minStabilityCollapse)
                {
                    p.Collapse(true);
                }
            }
        }

        // Roughly model "support flows up better than down/sideways".
        private static float EdgeBias(PieceKind from, PieceKind to, Vector3 fromPos, Vector3 toPos)
        {
            // Walls supported by floor/foundation below → strong.
            // Roof supported by wall below → strong.
            // Wall supported by another wall at the same level → medium.
            // Floor supported by adjacent floor → weak (cantilever).
            float verticalDelta = toPos.y - fromPos.y;
            if (verticalDelta > 0.5f) return 1.0f;     // we are above support
            if (Mathf.Abs(verticalDelta) < 0.5f) return 0.7f;
            return 0.45f;
        }

        private void OnPlaced(PiecePlacedEvent e)
        {
            var p = e.Piece ? e.Piece.GetComponent<BuildingPiece>() : null;
            if (p != null) MarkDirty(p);
        }

        private void OnCollapsed(PieceCollapsedEvent e)
        {
            // Propagation already handled by the piece itself (it marks bound neighbours dirty).
        }
    }
}
