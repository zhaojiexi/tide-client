using System;
using System.Collections.Generic;
using System.Linq;

namespace Tide
{
    // UI thread only. Keep IDs of complete, unresolved offers for this game.
    // The worker gets immutable groups and never retains a screen capture here.
    internal sealed class RecoveryHistory
    {
        private static readonly string[] Empty = new string[0];
        private readonly List<string[]> closed = new List<string[]>();
        private readonly Dictionary<string[],string> previous = new Dictionary<string[],string>();
        private readonly HashSet<string> removed = new HashSet<string>();
        private string[] open;
        private int remaining;
        private long next, deadline, nextHover;
        internal int Generation { get; private set; }

        private void Stop()
        {
            Generation++;
            remaining = 0;
            previous.Clear();
        }
        internal void Cancel() { Stop(); open = null; }
        internal void DiscardOffers()
        {
            Cancel();
            closed.Clear();
            nextHover = 0;
        }
        internal void Reset() { DiscardOffers(); removed.Clear(); }
        internal bool Blocked(string id) { return removed.Contains(id); }
        internal bool HasClosed { get { return closed.Count!=0; } }
        internal string[] TooltipCandidates(string[] held)
        {
            if(closed.Count==0 || open!=null)return Empty;
            held=held??Empty;
            return closed.Where(group=>!group.Any(id=>held.Contains(id) || Blocked(id)))
                         .SelectMany(group=>group).Distinct().ToArray();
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
            if (misses == 2 && open != null)
            {
                if (!open.Any(id => held.Contains(id) || Blocked(id)))
                {
                    if (closed.Count == 6) closed.RemoveAt(0);
                    closed.Add(open);
                }
                open = null;
                return;
            }
            if (misses != 0 || stable == null) return;
            // A partial read may be a reroll. Only a complete, stable group can
            // start a new round. Never use a re-opened offer to verify itself.
            if (open != null && open.SequenceEqual(stable)) return;
            open = null;
            if (stable.Length < 3 || stable.Length > 4 || stable.Any(String.IsNullOrEmpty)
                || stable.Distinct().Count() != stable.Length) return;
            closed.RemoveAll(group => group.Any(stable.Contains));
            if (!stable.Any(id => held.Contains(id) || Blocked(id))) open = (string[])stable.Clone();
            if (closed.Count > 0 && open != null) Trigger(now, true);
            else Stop();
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
