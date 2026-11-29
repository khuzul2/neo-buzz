#nullable disable
// Neo Patch (SYN1c, docs/sdk/tempo-sync.md): what the node inspector shows and writes for a node's musical timing. The LFO, Delay and Sample & Hold
// nodes each have a rate or time control, and Sync and Feel controls appended after their old ones. The decisions are the shared TimingModel's (the
// same words, order and greying as every Neo editor's tempo-time control), built here over the node's own controls so the inspector (drawn on the
// canvas) and the tests need no window.

using System;
using System.Collections.Generic;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Patch
{
    /// <summary>Where a node's timing is in its controls: the free rate or time, the Sync list (Free first) and the Feel.</summary>
    internal readonly struct NodeTiming
    {
        public NodeTiming(int rate, int sync, int feel, bool hz, double maxSeconds)
        {
            Rate = rate; Sync = sync; Feel = feel; Hz = hz; MaxSeconds = maxSeconds;
        }

        public int Rate { get; }
        public int Sync { get; }
        public int Feel { get; }
        /// <summary>The free value is a rate in Hz (and the synced one is read as Hz); else a time.</summary>
        public bool Hz { get; }
        /// <summary>The longest time the node runs (0: none).</summary>
        public double MaxSeconds { get; }
    }

    internal static class PatchTiming
    {
        /// <summary>The timing of a node kind, or false when it has none.</summary>
        public static bool TryGet(NodeKind kind, out NodeTiming t)
        {
            switch (kind)
            {
                case NodeKind.Lfo: t = new NodeTiming(NodeInfo.LfoRate, NodeInfo.LfoSync, NodeInfo.LfoFeel, true, 0); return true;
                case NodeKind.SampleHold: t = new NodeTiming(NodeInfo.ShRate, NodeInfo.ShSync, NodeInfo.ShFeel, true, 0); return true;
                case NodeKind.Delay: t = new NodeTiming(NodeInfo.DelayTime, NodeInfo.DelaySync, NodeInfo.DelayFeel, false, DelayJob.MaxSyncMs / 1000.0); return true;
                default: t = default; return false;
            }
        }

        static readonly Dictionary<NodeKind, TimingModel> models = new Dictionary<NodeKind, TimingModel>();

        static ParamDef EnumDef(ControlInfo c) => new ParamDef(0, c.Name, c.Name, 0, c.Choices.Length - 1, 0, MapKind.Enum, names: c.Choices);

        /// <summary>The shared model over the node kind's Sync and Feel controls (cached).</summary>
        public static TimingModel Model(NodeKind kind)
        {
            lock (models)
            {
                if (models.TryGetValue(kind, out var m)) return m;
                if (!TryGet(kind, out var t)) return null;
                var info = NodeInfo.For(kind);
                m = new TimingModel(EnumDef(info.Controls[t.Sync]), EnumDef(info.Controls[t.Feel]), null, t.Hz, t.MaxSeconds);
                models[kind] = m;
                return m;
            }
        }

        public static int Division(Node n, NodeTiming t) => (int)(n.Controls[t.Sync] + 0.5f);
        public static int Feel(Node n, NodeTiming t) => (int)(n.Controls[t.Feel] + 0.5f);

        /// <summary>Whether the node runs on its own Rate or Time (Free) rather than the song's tempo.</summary>
        public static bool IsFree(Node n)
        {
            if (!TryGet(n.Kind, out var t)) return true;
            return Model(n.Kind).IsFree(Division(n, t), 0);
        }

        /// <summary>"1/8 dotted = 2.67 Hz at 120 BPM", or "... clamped to 2.00 s ..." for a Delay; empty while Free.</summary>
        public static string Readout(Node n, double bpm)
        {
            if (!TryGet(n.Kind, out var t)) return "";
            return Model(n.Kind).Readout(Division(n, t), Feel(n, t), 0, bpm, "");
        }

        /// <summary>What a division pick or a Feel pick writes: control values to set, in order.</summary>
        public static List<(int Control, int Value)> Writes(TimingWrite w, NodeTiming t)
        {
            var r = new List<(int, int)>();
            if (w.Division is int d) r.Add((t.Sync, d));
            if (w.Feel is int f) r.Add((t.Feel, f));
            return r;
        }
    }
}
