using System;
using System.Collections.Generic;
using System.Linq;

namespace Tide
{
    // UI thread only. Keep IDs of stable, unresolved offers for this game.
    // The worker gets immutable groups and never retains a screen capture here.
    internal sealed class RecoveryHistory
    {
        private static readonly string[] Empty = new string[0];
        private readonly List<string[]> closed = new List<string[]>();
        private readonly Dictionary<string[],string> previous = new Dictionary<string[],string>();
        private readonly HashSet<string> removed = new HashSet<string>();
        private readonly Dictionary<string,long> offeredAt = new Dictionary<string,long>();
        private string[] open, partial;
        private long lastFull;
        private bool fadeEligible;
        private int remaining;
        private long next, deadline, nextHover;
        internal int Generation { get; private set; }

        private void Stop()
        {
            Generation++;
            remaining = 0;
            previous.Clear();
        }
        internal void Cancel() { Stop(); open = partial = null; fadeEligible = false; }
        // Losing focus or rescanning is not a pick. Retain IDs only, discard
        // all observations and require fresh evidence after returning.
        internal void Suspend(string[] held)
        {
            Archive(held ?? Empty);
            Cancel();
        }
        private void Archive(string[] held)
        {
            if (open != null && !open.Any(id => held.Contains(id) || Blocked(id)))
            {
                if (closed.Count == 6) closed.RemoveAt(0);
                closed.Add(open);
            }
            open = partial = null;
            fadeEligible = false;
        }
        internal void DiscardOffers()
        {
            Cancel();
            closed.Clear();
            offeredAt.Clear();
            nextHover = 0;
        }
        internal void Reset() { DiscardOffers(); removed.Clear(); }
        internal bool Blocked(string id) { return removed.Contains(id); }
        internal bool OfferOpen { get { return open != null; } }
        // Insert late confirmations before known later rounds. Never reorder
        // existing manual entries or infer an order from the current cursor.
        internal string[] Merge(string[] held, string[] added)
        {
            var result = new List<string>(held ?? Empty);
            foreach (var id in added)
            {
                if (result.Contains(id) || Blocked(id) || result.Count >= 6) continue;
                long at;
                int pos = -1;
                if (offeredAt.TryGetValue(id, out at))
                    pos = result.FindIndex(other => offeredAt.ContainsKey(other) && offeredAt[other] > at);
                result.Insert(pos < 0 ? result.Count : pos, id);
            }
            return result.ToArray();
        }
        internal void Sync(string[] oldHeld, string[] held)
        {
            held = held ?? Empty;
            removed.UnionWith((oldHeld ?? Empty).Except(held));
            removed.ExceptWith(held);
            Predicate<string[]> resolved = group => group.Any(id => held.Contains(id) || Blocked(id));
            if (open != null && resolved(open)) open = null;
            closed.RemoveAll(resolved);
            if (closed.Count == 0) Stop();
        }
        internal void Observe(string[] stable, int misses, string[] held, long now)
        {
            held = held ?? Empty;
            if (misses == 2)
            {
                // Allow the ordinary two-miss debounce, but not an old fragment
                // which survived a long gap between reads.
                if (fadeEligible && partial != null && now - lastFull > 1600) open = null;
                Archive(held);
                return;
            }
            if (misses != 0 || stable == null) return;
            // A settled offer can lose titles while it closes. Keep the full
            // group only during a short, strictly shrinking same-slot fade.
            // A repeated partial layout takes the normal reroll path below.
            if (fadeEligible && now - lastFull <= 800 && HeldTracker.Fading(open, stable) &&
                (partial == null || FurtherFade(partial, stable)))
            {
                partial = (string[])stable.Clone();
                return;
            }
            fadeEligible = false;
            // Partial offers get an additional identical observation, including
            // the empty positions. One fading/reroll frame cannot create a group.
            var ids = stable.Where(id => !String.IsNullOrEmpty(id)).ToArray();
            if (stable.Length < 3 || stable.Length > 4 || ids.Length < 2 ||
                ids.Distinct().Count() != ids.Length) { open = partial = null; return; }
            if (ids.Length < stable.Length)
            {
                if (partial == null || !partial.SequenceEqual(stable))
                {
                    partial = (string[])stable.Clone();
                    open = null;
                    return;
                }
            }
            else
            {
                fadeEligible = partial == null && open != null && open.SequenceEqual(ids) && now - lastFull <= 800;
                lastFull = now;
                partial = null;
            }
            if (open != null && open.SequenceEqual(ids)) return;
            open = null;
            closed.RemoveAll(group => group.Any(ids.Contains));
            if (!ids.Any(id => held.Contains(id) || Blocked(id)))
            {
                open = ids;
                foreach (var id in ids) offeredAt[id] = now;
            }
            if (closed.Count > 0 && open != null) Trigger(now, true);
            else Stop();
        }
        private static bool FurtherFade(string[] prior, string[] slots)
        {
            bool lost = false;
            for (int i = 0; i < slots.Length; i++)
            {
                if (String.IsNullOrEmpty(prior[i])) {
                    if (!String.IsNullOrEmpty(slots[i])) return false;
                } else if (String.IsNullOrEmpty(slots[i])) lost = true;
            }
            return lost;
        }
        internal void Trigger(long now, bool manual)
        {
            if (closed.Count == 0 || (!manual && now < nextHover)) return;
            Stop();
            next = now;
            nextHover = deadline = now + 4000;
            remaining = 3;
        }
        internal string[][] Due(long now)
        {
            if (remaining > 0 && now > deadline) Stop();
            return remaining > 0 && now >= next ? closed.ToArray() : new string[0][];
        }
        internal string[] Verify(string[][] groups, string[] matches, long now)
        {
            if (remaining == 0 || now < next || now > deadline || groups.Length == 0) return Empty;
            var results = new List<string>();
            for (int i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                if (!closed.Contains(group)) continue;
                string id = i < matches.Length ? matches[i] : null;
                string last;
                if (id == null || !group.Contains(id) || Blocked(id)) previous.Remove(group);
                else if (previous.TryGetValue(group, out last) && last == id)
                {
                    results.Add(id);
                    closed.Remove(group);
                    previous.Remove(group);
                }
                else previous[group] = id;
            }
            next = now + 250;
            if (--remaining == 0 || closed.Count == 0) Stop();
            return results.ToArray();
        }
    }
}
