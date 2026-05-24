// -----------------------------------------------------------------------------
// BuildingSocket.cs
// -----------------------------------------------------------------------------
// A socket is an attachment point on a building piece. Sockets are typed
// (foundation top, wall side, doorway frame, etc.) and only accept compatible
// counterpart sockets. Sockets are children transforms of a BuildingPiece.
//
// On Awake, every socket registers itself with the SocketRegistry so the
// placement controller can do fast spatial queries instead of touching every
// piece in the scene.
// -----------------------------------------------------------------------------

using UnityEngine;

namespace Northfall.Building
{
    public enum SocketType : byte
    {
        FoundationTop,      // floor sits here, walls can root here
        FoundationEdge,     // adjacent foundation connects here
        WallSide,           // adjacent wall on same level
        WallTop,            // wall above this wall, or a roof
        DoorwayFrame,       // door/hatch sub-piece slots here
        FloorEdge,          // adjacent floor
        Pillar,             // vertical support
        RoofPeak,           // roof piece sits here
        Window,             // window frame
    }

    [DisallowMultipleComponent]
    public class BuildingSocket : MonoBehaviour
    {
        [SerializeField] private SocketType type = SocketType.FoundationEdge;
        [Tooltip("Sockets within this radius will be considered for snapping.")]
        [SerializeField] private float snapRadius = 0.35f;
        [Tooltip("Which socket types may bind to this one.")]
        [SerializeField] private SocketType[] accepts = System.Array.Empty<SocketType>();

        public SocketType Type => type;
        public float SnapRadius => snapRadius;
        public BuildingPiece Owner { get; private set; }
        public BuildingSocket BoundTo { get; private set; }
        public bool IsOccupied => BoundTo != null;

        private void Awake()
        {
            Owner = GetComponentInParent<BuildingPiece>();
            SocketRegistry.Instance?.Register(this);
        }

        private void OnDestroy()
        {
            SocketRegistry.Instance?.Unregister(this);
        }

        public bool CanBindTo(BuildingSocket other)
        {
            if (other == null || other == this) return false;
            if (Owner == other.Owner) return false;
            if (IsOccupied || other.IsOccupied) return false;
            for (int i = 0; i < accepts.Length; i++)
                if (accepts[i] == other.type) return true;
            return false;
        }

        public void Bind(BuildingSocket other)
        {
            BoundTo = other;
            other.BoundTo = this;
        }

        public void Unbind()
        {
            if (BoundTo != null) BoundTo.BoundTo = null;
            BoundTo = null;
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            Gizmos.color = IsOccupied ? Color.green : Color.cyan;
            Gizmos.DrawWireSphere(transform.position, snapRadius);
            Gizmos.DrawLine(transform.position, transform.position + transform.forward * 0.2f);
        }
#endif
    }
}
