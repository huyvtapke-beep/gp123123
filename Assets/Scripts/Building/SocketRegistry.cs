// -----------------------------------------------------------------------------
// SocketRegistry.cs
// -----------------------------------------------------------------------------
// Spatial grid for sockets, so finding "the nearest compatible socket within R"
// is O(1)-ish instead of O(n).
//
// We use a uniform sparse hash grid keyed by (x, y, z) cell coordinates.
// Cell size = SnapCellSize meters. Queries gather candidates from up to 27
// neighbouring cells (3x3x3) and filter by distance.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;

namespace Northfall.Building
{
    public class SocketRegistry : MonoBehaviour
    {
        public static SocketRegistry Instance { get; private set; }

        [SerializeField] private float cellSize = 1.5f;

        private readonly Dictionary<int, List<BuildingSocket>> _cells = new();

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private static int Hash(int x, int y, int z)
        {
            // FNV-ish.
            unchecked
            {
                int h = (int)2166136261u;
                h = (h ^ x) * 16777619;
                h = (h ^ y) * 16777619;
                h = (h ^ z) * 16777619;
                return h;
            }
        }

        private void CellCoord(Vector3 p, out int cx, out int cy, out int cz)
        {
            cx = Mathf.FloorToInt(p.x / cellSize);
            cy = Mathf.FloorToInt(p.y / cellSize);
            cz = Mathf.FloorToInt(p.z / cellSize);
        }

        public void Register(BuildingSocket s)
        {
            CellCoord(s.transform.position, out int cx, out int cy, out int cz);
            int key = Hash(cx, cy, cz);
            if (!_cells.TryGetValue(key, out var list))
                _cells[key] = list = new List<BuildingSocket>(4);
            list.Add(s);
        }

        public void Unregister(BuildingSocket s)
        {
            CellCoord(s.transform.position, out int cx, out int cy, out int cz);
            int key = Hash(cx, cy, cz);
            if (_cells.TryGetValue(key, out var list)) list.Remove(s);
        }

        // Find nearest compatible socket within maxDist of pos that the requester
        // can bind to. Returns null if none.
        public BuildingSocket FindBest(Vector3 pos, BuildingSocket requester, float maxDist)
        {
            CellCoord(pos, out int cx, out int cy, out int cz);
            BuildingSocket best = null;
            float bestSq = maxDist * maxDist;

            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                int key = Hash(cx + dx, cy + dy, cz + dz);
                if (!_cells.TryGetValue(key, out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var s = list[i];
                    if (s == null) continue;
                    if (!requester.CanBindTo(s)) continue;
                    float d2 = (s.transform.position - pos).sqrMagnitude;
                    if (d2 < bestSq) { bestSq = d2; best = s; }
                }
            }
            return best;
        }

        // Used by stability solver to find structural neighbours.
        public int CollectNeighbours(Vector3 pos, float radius, List<BuildingSocket> outBuf)
        {
            outBuf.Clear();
            CellCoord(pos, out int cx, out int cy, out int cz);
            int r = Mathf.CeilToInt(radius / cellSize);
            float r2 = radius * radius;
            for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            for (int dz = -r; dz <= r; dz++)
            {
                int key = Hash(cx + dx, cy + dy, cz + dz);
                if (!_cells.TryGetValue(key, out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var s = list[i];
                    if (s == null) continue;
                    if ((s.transform.position - pos).sqrMagnitude <= r2) outBuf.Add(s);
                }
            }
            return outBuf.Count;
        }
    }
}
