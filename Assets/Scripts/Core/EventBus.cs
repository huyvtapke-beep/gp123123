// -----------------------------------------------------------------------------
// EventBus.cs
// -----------------------------------------------------------------------------
// Tiny, allocation-free, typed pub/sub. The whole game uses this to decouple
// systems. Producers publish a struct; consumers subscribe to that struct type.
// No string keys, no boxing, no reflection.
//
// Design notes:
//  - Event types are structs. They are payloads, not commands.
//  - Subscribers are stored in a flat list per-type. Unsubscribe is O(n) but
//    n is small (UI, audio, analytics). We deliberately don't use a dict<Action>
//    map because we want zero allocation on Publish.
//  - Reentrancy: if a handler subscribes/unsubscribes during dispatch, we
//    iterate over a snapshot to avoid mutation issues.
//  - Thread safety: caller is responsible. Publish from the main thread.
// -----------------------------------------------------------------------------

using System;
using System.Collections.Generic;

namespace Northfall.Core
{
    public static class EventBus
    {
        private static class Bucket<T> where T : struct
        {
            public static readonly List<Action<T>> Subs = new List<Action<T>>(8);
            // Snapshot reused per Publish to avoid re-allocating each frame.
            public static Action<T>[] Snapshot = Array.Empty<Action<T>>();
            public static int SnapshotLen;
            public static bool Dirty;
        }

        public static void Subscribe<T>(Action<T> handler) where T : struct
        {
            if (handler == null) return;
            Bucket<T>.Subs.Add(handler);
            Bucket<T>.Dirty = true;
        }

        public static void Unsubscribe<T>(Action<T> handler) where T : struct
        {
            if (handler == null) return;
            Bucket<T>.Subs.Remove(handler);
            Bucket<T>.Dirty = true;
        }

        public static void Publish<T>(in T evt) where T : struct
        {
            if (Bucket<T>.Dirty)
            {
                int n = Bucket<T>.Subs.Count;
                if (Bucket<T>.Snapshot.Length < n) Bucket<T>.Snapshot = new Action<T>[Math.Max(n, 4)];
                for (int i = 0; i < n; i++) Bucket<T>.Snapshot[i] = Bucket<T>.Subs[i];
                Bucket<T>.SnapshotLen = n;
                Bucket<T>.Dirty = false;
            }
            int len = Bucket<T>.SnapshotLen;
            var snap = Bucket<T>.Snapshot;
            for (int i = 0; i < len; i++)
            {
                try { snap[i]?.Invoke(evt); }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                }
            }
        }

        public static void Clear<T>() where T : struct
        {
            Bucket<T>.Subs.Clear();
            Bucket<T>.Dirty = true;
        }
    }
}
