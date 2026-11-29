// Fork (docs/specs/note-wires.md section 12, GRV1): a note machine that holds its notes back (Neo Groove's lookahead) reports a latency, and the track
// it feeds has to be compensated by it like any other latent path, though no audio runs through the note machine. The notes' arrival at each machine is
// the latest of its note sources' own latency plus their arrival; the machine's own latency in the delay compensation grows by that (the instrument's audio
// is that late, so the other paths wait for it). Pure, by index: the engine's latency plan builds it on the UI thread and applies it without allocating,
// so ReBuzz.SessionTests compiles this file.
#nullable disable
using System;
using System.Collections.Generic;

namespace ReBuzz.Core.NoteWires
{
    public sealed class NoteLatencyPlan
    {
        /// <summary>The machines (by the builder's numbering) and the note edges as arrays, sources before the edges they feed.</summary>
        readonly int[] from, to;
        public int Count { get; }

        NoteLatencyPlan(int count, int[] from, int[] to) { Count = count; this.from = from; this.to = to; }

        public static readonly NoteLatencyPlan Empty = new NoteLatencyPlan(0, Array.Empty<int>(), Array.Empty<int>());

        public bool IsEmpty => from.Length == 0;

        /// <summary>The plan for <paramref name="count"/> machines and the edges between them (a cycle, which the note wire rules refuse, is cut where met).</summary>
        public static NoteLatencyPlan Build(int count, IReadOnlyList<(int From, int To)> edges)
        {
            if (count == 0 || edges.Count == 0) return Empty;
            var indegree = new int[count];
            var outs = new List<int>[count];
            foreach (var (f, t) in edges)
            {
                if (f == t || f < 0 || t < 0 || f >= count || t >= count) continue;
                indegree[t]++;
                (outs[f] ??= new List<int>()).Add(t);
            }
            var rank = new int[count];
            Array.Fill(rank, -1);
            var queue = new Queue<int>();
            for (int i = 0; i < count; i++) if (indegree[i] == 0) queue.Enqueue(i);
            int r = 0;
            while (queue.Count > 0)
            {
                int n = queue.Dequeue();
                rank[n] = r++;
                if (outs[n] == null) continue;
                foreach (int m in outs[n]) if (--indegree[m] == 0) queue.Enqueue(m);
            }
            for (int i = 0; i < count; i++) if (rank[i] < 0) rank[i] = r++;       // a cycle: kept, in index order
            var list = new List<(int From, int To)>();
            foreach (var (f, t) in edges) if (f != t && f >= 0 && t >= 0 && f < count && t < count && rank[f] < rank[t]) list.Add((f, t));
            list.Sort((a, b) => rank[a.From] != rank[b.From] ? rank[a.From].CompareTo(rank[b.From]) : a.To.CompareTo(b.To));
            var fa = new int[list.Count];
            var ta = new int[list.Count];
            for (int i = 0; i < list.Count; i++) { fa[i] = list[i].From; ta[i] = list[i].To; }
            return new NoteLatencyPlan(count, fa, ta);
        }

        /// <summary>Allocates nothing. <paramref name="own"/>: each machine's own reported latency; <paramref name="arrival"/> (cleared here): the latency of the notes reaching each machine.</summary>
        public void Apply(int[] own, int[] arrival)
        {
            Array.Clear(arrival, 0, Count);
            for (int e = 0; e < from.Length; e++)
            {
                int v = own[from[e]] + arrival[from[e]];
                if (v > arrival[to[e]]) arrival[to[e]] = v;
            }
        }
    }
}
