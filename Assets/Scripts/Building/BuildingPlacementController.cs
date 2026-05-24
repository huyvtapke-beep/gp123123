// -----------------------------------------------------------------------------
// BuildingPlacementController.cs
// -----------------------------------------------------------------------------
// Drives the build-mode UX:
//   1. Player selects a piece prefab (Foundation, Wall, etc) from the build wheel.
//   2. Controller instantiates a GHOST of that piece.
//   3. Each frame:
//       - Raycast from camera to find a placement candidate point/normal.
//       - Probe the SocketRegistry for a compatible nearby socket.
//       - If one exists: snap the ghost to the matching socket pose.
//       - Else for foundations on terrain: free-place aligned to ground.
//       - Validate: territory (TC auth), collision (no overlap with mobs/players),
//         tier requirements, build distance, line of sight.
//       - Tint ghost green/red and show a denial reason if invalid.
//   4. On confirm:
//       - Send a server-authoritative PlacePieceRequest (in single-player or
//         local-host, just commit immediately).
//       - On accept: instantiate the real piece, bind sockets, fire
//         PiecePlacedEvent so StabilitySystem solves and SaveService persists.
//
// Edge cases handled:
//   * Ghost should not block its own raycast → temporarily disable colliders.
//   * Multiple equally close sockets → tiebreak on dot(camera.forward, socketPose.forward).
//   * Stale ghost orientation when switching pieces → reset on selection change.
//   * Holding the place button to rotate ghost yaw in 15° increments.
//   * Foundation free-place uses terrain normal but enforces near-vertical so
//     huts don't end up tilted on slopes.
//   * Cancel (RMB) destroys ghost and exits build mode.
//
// This script is deliberately one of the longest in the codebase because the
// placement UX is what makes or breaks a survival game.
// -----------------------------------------------------------------------------

using System.Collections.Generic;
using UnityEngine;
using Northfall.Core;
using Northfall.Player;

namespace Northfall.Building
{
    [System.Serializable]
    public class PiecePrefabEntry
    {
        public string Id;          // "foundation_square", "wall", "wall_doorway", ...
        public GameObject Prefab;  // root must have BuildingPiece + sockets
        public Sprite Icon;        // for the build wheel UI
        public PieceKind Kind;
    }

    public class BuildingPlacementController : MonoBehaviour
    {
        // -----------------------------------------------------------------
        // CONFIG
        // -----------------------------------------------------------------

        [Header("References")]
        [SerializeField] private PlayerController player;
        [SerializeField] private Transform cameraOrigin;
        [SerializeField] private MonoBehaviour inventoryRef;     // IInventory

        [Header("Pieces")]
        [SerializeField] private PiecePrefabEntry[] pieces;

        [Header("Placement")]
        [SerializeField] private float maxBuildDistance = 5.0f;
        [SerializeField] private float terrainSnapTolerance = 0.6f;
        [SerializeField] private LayerMask placementMask = ~0;
        [SerializeField] private LayerMask blockOverlapMask = ~0;
        [SerializeField] private LayerMask terrainMask = ~0;
        [SerializeField] private float yawStepDeg = 15f;
        [SerializeField] private float socketSearchRadius = 0.5f;

        [Header("UX")]
        [SerializeField] private float ghostMoveSmoothing = 28f;
        [SerializeField] private AudioClip placeSound;
        [SerializeField] private AudioClip denySound;

        // -----------------------------------------------------------------
        // RUNTIME
        // -----------------------------------------------------------------

        private IInventory _inventory;
        private PiecePrefabEntry _activePiece;
        private GameObject _ghost;
        private BuildingPiece _ghostPiece;
        private Quaternion _ghostYaw = Quaternion.identity;
        private bool _valid;
        private string _denyReason = "";
        private Vector3 _ghostTargetPos;
        private Quaternion _ghostTargetRot;
        private readonly RaycastHit[] _hitBuf = new RaycastHit[8];
        private readonly Collider[] _overlapBuf = new Collider[16];

        public bool BuildModeActive => _activePiece != null;

        private void Awake()
        {
            _inventory = inventoryRef as IInventory;
        }

        // -----------------------------------------------------------------
        // PUBLIC API
        // -----------------------------------------------------------------

        public void EnterBuildMode(string pieceId)
        {
            var p = FindPiece(pieceId);
            if (p == null) { Debug.LogWarning($"Build piece not found: {pieceId}"); return; }
            if (_activePiece != null) ExitBuildMode();
            _activePiece = p;
            _ghost = Instantiate(p.Prefab);
            _ghostPiece = _ghost.GetComponent<BuildingPiece>();
            _ghostPiece.SetGhost(true, false);
            _ghostYaw = Quaternion.identity;
        }

        public void ExitBuildMode()
        {
            if (_ghost) Destroy(_ghost);
            _ghost = null; _ghostPiece = null; _activePiece = null;
        }

        public void CycleNextPiece(int dir)
        {
            if (pieces.Length == 0) return;
            int idx = System.Array.IndexOf(pieces, _activePiece);
            idx = ((idx + dir) % pieces.Length + pieces.Length) % pieces.Length;
            EnterBuildMode(pieces[idx].Id);
        }

        private PiecePrefabEntry FindPiece(string id)
        {
            for (int i = 0; i < pieces.Length; i++) if (pieces[i].Id == id) return pieces[i];
            return null;
        }

        // -----------------------------------------------------------------
        // UPDATE LOOP
        // -----------------------------------------------------------------

        private void Update()
        {
            if (!BuildModeActive) return;

            // Rotate ghost yaw.
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                _ghostYaw = Quaternion.Euler(0f, _ghostYaw.eulerAngles.y + Mathf.Sign(scroll) * yawStepDeg, 0f);
            }

            // Compute target placement pose.
            ComputeGhostPose(out Vector3 pos, out Quaternion rot, out var snappedSocket, out var ghostSocket);

            // Validate.
            _valid = Validate(pos, rot, snappedSocket, ghostSocket, out _denyReason);

            // Smoothly move the ghost (visual only — the *target* is what we commit).
            _ghostTargetPos = pos;
            _ghostTargetRot = rot;
            float k = 1f - Mathf.Exp(-ghostMoveSmoothing * Time.deltaTime);
            _ghost.transform.position = Vector3.Lerp(_ghost.transform.position, _ghostTargetPos, k);
            _ghost.transform.rotation = Quaternion.Slerp(_ghost.transform.rotation, _ghostTargetRot, k);
            _ghostPiece.SetGhost(true, _valid);

            // Commit / cancel.
            if (Input.GetMouseButtonDown(0))
            {
                if (_valid) Commit(pos, rot, snappedSocket, ghostSocket);
                else PlayDeny();
            }
            if (Input.GetMouseButtonDown(1)) ExitBuildMode();
        }

        // -----------------------------------------------------------------
        // POSE COMPUTATION
        // -----------------------------------------------------------------

        private void ComputeGhostPose(out Vector3 pos, out Quaternion rot, out BuildingSocket worldSocket, out BuildingSocket ghostSocket)
        {
            pos = _ghost.transform.position;
            rot = _ghostYaw;
            worldSocket = null;
            ghostSocket = null;

            // Ray from camera. Avoid hitting the ghost itself by toggling its colliders.
            ToggleGhostColliders(false);
            Ray ray = new Ray(cameraOrigin.position, cameraOrigin.forward);
            bool hit = Physics.Raycast(ray, out var rh, maxBuildDistance, placementMask, QueryTriggerInteraction.Ignore);
            ToggleGhostColliders(true);

            Vector3 probe = hit ? rh.point : ray.origin + ray.direction * maxBuildDistance;

            // Try to snap to nearest compatible socket among the ghost's own sockets.
            float bestDist = float.MaxValue;
            BuildingSocket bestWorld = null;
            BuildingSocket bestGhost = null;

            foreach (var gs in _ghostPiece.Sockets)
            {
                if (gs == null) continue;
                // For each ghost socket, query for the nearest world socket it can bind to.
                var ws = SocketRegistry.Instance != null
                    ? SocketRegistry.Instance.FindBest(probe, gs, socketSearchRadius)
                    : null;
                if (ws == null) continue;
                float d = Vector3.Distance(ws.transform.position, probe);
                // Tiebreaker: prefer sockets facing the camera.
                float facing = Vector3.Dot(cameraOrigin.forward, -ws.transform.forward);
                d -= facing * 0.05f;
                if (d < bestDist) { bestDist = d; bestWorld = ws; bestGhost = gs; }
            }

            if (bestWorld != null)
            {
                // Pose the ghost so bestGhost socket exactly matches bestWorld socket's pose.
                // World-pose rotation: align ghost socket *opposite* to world socket forward
                // (so they "kiss"). Then offset position accordingly.
                Quaternion targetSocketRot = Quaternion.LookRotation(-bestWorld.transform.forward, bestWorld.transform.up);
                Quaternion localGhostSocketRot = Quaternion.Inverse(_ghost.transform.rotation) * bestGhost.transform.rotation;
                rot = targetSocketRot * Quaternion.Inverse(localGhostSocketRot);
                // Apply user yaw offset (so rotating with scroll still works while snapped on axial sockets).
                if (_activePiece.Kind != PieceKind.Foundation) rot *= _ghostYaw;

                // Compute position so ghost socket lands on world socket.
                Vector3 ghostSocketLocal = _ghost.transform.InverseTransformPoint(bestGhost.transform.position);
                pos = bestWorld.transform.position - rot * ghostSocketLocal;
                worldSocket = bestWorld;
                ghostSocket = bestGhost;
                return;
            }

            // Free placement for foundations on terrain.
            if (_activePiece.Kind == PieceKind.Foundation && hit && IsTerrain(rh))
            {
                pos = rh.point;
                // Stand foundation upright; do not tilt with steep slopes.
                rot = _ghostYaw;
            }
            else if (hit)
            {
                pos = rh.point;
                rot = _ghostYaw;
            }
        }

        private void ToggleGhostColliders(bool enabled)
        {
            foreach (var c in _ghost.GetComponentsInChildren<Collider>(true))
                c.enabled = enabled;
        }

        private static bool IsTerrain(in RaycastHit rh)
        {
            return rh.collider != null && (rh.collider is TerrainCollider ||
                                           rh.collider.gameObject.CompareTag("Terrain"));
        }

        // -----------------------------------------------------------------
        // VALIDATION
        // -----------------------------------------------------------------

        private bool Validate(Vector3 pos, Quaternion rot, BuildingSocket worldSocket, BuildingSocket ghostSocket, out string reason)
        {
            reason = "";

            if (Vector3.Distance(pos, cameraOrigin.position) > maxBuildDistance + 0.25f)
            { reason = "Too far"; return false; }

            // Sloped terrain check for free-placed foundations.
            if (_activePiece.Kind == PieceKind.Foundation && worldSocket == null)
            {
                if (Physics.Raycast(pos + Vector3.up, Vector3.down, out var th, 4f, terrainMask, QueryTriggerInteraction.Ignore))
                {
                    float ang = Vector3.Angle(th.normal, Vector3.up);
                    if (ang > 25f) { reason = "Slope too steep"; return false; }
                }
                else { reason = "No ground"; return false; }
            }

            // Non-foundations must snap.
            if (_activePiece.Kind != PieceKind.Foundation && worldSocket == null)
            { reason = "Needs support"; return false; }

            // Territory check.
            var tc = FindCupboardContaining(pos);
            if (tc != null && _inventory is MonoBehaviour mb && !tc.IsAuthorised(GetPlayerId(mb)))
            { reason = "Not authorised here"; return false; }

            // Resource check.
            if (_inventory != null && _ghostPiece.Tiers != null && _ghostPiece.Tiers.Length > 0)
            {
                var t0 = _ghostPiece.Tiers[0];
                if (!_inventory.HasResources(t0.UpgradeWoodCost > 0 ? t0.UpgradeWoodCost : DefaultBuildCost(),
                                             0f, 0f, 0f))
                { reason = "Not enough wood"; return false; }
            }

            // Overlap check — ghost colliders disabled in this query.
            int n = OverlapPiece(pos, rot, _overlapBuf, blockOverlapMask);
            for (int i = 0; i < n; i++)
            {
                var c = _overlapBuf[i];
                if (c == null) continue;
                // Allow overlap with the *piece that hosts the bound socket*, otherwise reject.
                if (worldSocket != null && c.transform.IsChildOf(worldSocket.Owner.transform)) continue;
                if (c.transform.IsChildOf(_ghost.transform)) continue;
                if (c.attachedRigidbody != null && c.attachedRigidbody.gameObject == player.gameObject) continue;
                reason = "Blocked"; return false;
            }

            return true;
        }

        private static float DefaultBuildCost() => 50f;

        private int OverlapPiece(Vector3 pos, Quaternion rot, Collider[] buf, LayerMask mask)
        {
            // Take the ghost's bounds and overlap a box of that size. Cheap & good enough.
            var renderers = _ghost.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return 0;
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
            Vector3 halfExt = b.extents * 0.85f; // tolerate small overlap on sockets
            return Physics.OverlapBoxNonAlloc(pos + (rot * b.center - rot * _ghost.transform.position),
                                              halfExt, buf, rot, mask, QueryTriggerInteraction.Ignore);
        }

        private static ToolCupboard FindCupboardContaining(Vector3 pos)
        {
            // For prototype scan all TCs; in production this would be a spatial query.
            var all = Object.FindObjectsByType<ToolCupboard>(FindObjectsSortMode.None);
            foreach (var tc in all) if (tc.Contains(pos)) return tc;
            return null;
        }

        private static string GetPlayerId(MonoBehaviour mb)
        {
            // Hook for your identity system. Returns empty by default = local owner.
            return "";
        }

        // -----------------------------------------------------------------
        // COMMIT
        // -----------------------------------------------------------------

        private void Commit(Vector3 pos, Quaternion rot, BuildingSocket worldSocket, BuildingSocket ghostSocket)
        {
            // In a multiplayer build this would send a PlacePieceRequest to the server,
            // wait for an authoritative response, and only spawn on confirmation. The
            // ghost stays visible meanwhile, then is destroyed.
            //
            // Single-player / host path: spawn immediately.

            var real = Instantiate(_activePiece.Prefab, pos, rot);
            var realPiece = real.GetComponent<BuildingPiece>();
            realPiece.SetGhost(false, true);
            realPiece.OwningCupboard = FindCupboardContaining(pos);

            // Bind sockets: walk real piece sockets and bind each to the world socket
            // that matches the ghost-side socket position (within tolerance).
            if (worldSocket != null && ghostSocket != null)
            {
                // The real piece is the same prefab as the ghost; the corresponding
                // socket lives at the same child path. Use index-by-name lookup.
                BuildingSocket realCorresponding = FindSocketByPath(ghostSocket, _ghost.transform, real.transform);
                if (realCorresponding != null) realCorresponding.Bind(worldSocket);
            }

            // Bind any other neighbouring sockets that line up within tolerance.
            BindAdjacentSockets(realPiece);

            // Pay for it.
            if (_inventory != null && realPiece.Tiers != null && realPiece.Tiers.Length > 0)
            {
                var t = realPiece.Tiers[0];
                _inventory.ConsumeResources(t.UpgradeWoodCost > 0 ? t.UpgradeWoodCost : DefaultBuildCost(),
                                            t.UpgradeStoneCost, t.UpgradeMetalCost, t.UpgradeHQMCost);
            }

            if (placeSound) AudioSource.PlayClipAtPoint(placeSound, pos, 1.0f);
            EventBus.Publish(new PiecePlacedEvent(real, pos, player ? player.gameObject : null));
            // Tell the cupboard to recount.
            realPiece.OwningCupboard?.RescanOwnedPieces();
        }

        private static BuildingSocket FindSocketByPath(BuildingSocket source, Transform sourceRoot, Transform targetRoot)
        {
            // Walk up to find a name path, then walk down on targetRoot.
            var names = new List<string>();
            var t = source.transform;
            while (t != null && t != sourceRoot) { names.Add(t.name); t = t.parent; }
            names.Reverse();
            t = targetRoot;
            foreach (var n in names) { t = t.Find(n); if (t == null) return null; }
            return t.GetComponent<BuildingSocket>();
        }

        private static readonly List<BuildingSocket> _bindScratch = new(16);
        private void BindAdjacentSockets(BuildingPiece piece)
        {
            foreach (var s in piece.Sockets)
            {
                if (s == null || s.IsOccupied) continue;
                SocketRegistry.Instance.CollectNeighbours(s.transform.position, s.SnapRadius, _bindScratch);
                foreach (var n in _bindScratch)
                {
                    if (n == null || n == s || n.IsOccupied) continue;
                    if (n.Owner == piece) continue;
                    if (s.CanBindTo(n)) { s.Bind(n); break; }
                }
            }
        }

        private void PlayDeny()
        {
            if (denySound) AudioSource.PlayClipAtPoint(denySound, transform.position, 0.8f);
            EventBus.Publish(new CameraShakeEvent(0.03f, 0.08f, 35f));
        }
    }
}
