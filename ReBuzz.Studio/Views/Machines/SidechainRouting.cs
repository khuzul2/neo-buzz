// #376: where a machine's second audio input (the sidechain, or Neo Vocoder's carrier) gets its sound from: what can be picked, what is
// picked now, and the change itself as one undo step: the wire and the machine's own Internal/External switch go together.

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Core.Tracks;

namespace ReBuzz.Studio.Views.Machines
{
    /// <summary>One thing a sidechain can listen to: a machine's output, named as the track it ends or as the machine.</summary>
    internal sealed record SidechainSource(IMachine Machine, string Label, string Why)
    {
        public bool Allowed => Why == null;
    }

    internal enum SidechainState
    {
        /// <summary>Nothing wired, and the machine listens to its own input.</summary>
        None,
        /// <summary>The machine listens to its sidechain, and nothing is wired to it.</summary>
        Missing,
        /// <summary>Something is wired, and the machine is switched to its own input.</summary>
        Off,
        /// <summary>Wired, and listened to (or the machine has no one switch to tell).</summary>
        On,
    }

    internal static class SidechainRouting
    {
        /// <summary>The input a sidechain goes into, 0-based.</summary>
        public const int Channel = 1;

        public static bool Has(IMachine m) =>
            m != null && m.InputChannelCount > Channel && m.DLL?.Info?.Type == MachineType.Effect && !m.IsControlMachine;

        /// <summary>What the machine calls its second input: "Sidechain", "Carrier".</summary>
        public static string NameOf(IMachine m) => InputName(m, Channel);

        public static string InputName(IMachine m, int index)
        {
            string name = m?.GetChannelName(true, index);
            return string.IsNullOrWhiteSpace(name) ? index == 0 ? "Input" : "Sidechain" : name.Trim();
        }

        public static IMachineConnection WireOf(IMachine m) =>
            Has(m) ? m.Inputs.FirstOrDefault(c => c.Source != null && c.DestinationChannel == Channel) : null;

        /// <summary>
        /// The one parameter that makes the machine listen to its second input, or null: Neo Comp's and Neo Gate's Sidechain, Neo Follow's Listen to,
        /// Neo Vocoder's Carrier. 1 is the second input in each. Neo EQ and Neo Multiband choose it per band, so theirs stays with the user.
        /// </summary>
        public static IParameter SwitchOf(IMachine m)
        {
            if (!Has(m) || m.ParameterGroups.Count < 2) return null;
            return m.ParameterGroups[1].Parameters.FirstOrDefault(p => p.Name is "Sidechain" or "Listen to" or "Carrier");
        }

        /// <summary>Said where a source is picked, for a machine that chooses per band.</summary>
        public static string PerBandHint(IMachine m) => m?.DLL?.Name switch
        {
            "Neo EQ" => "Then set a band's Detector to Sidechain.",
            "Neo Multiband" => "Then set a band's Key to External.",
            _ => null,
        };

        public static SidechainState StateOf(IMachine m)
        {
            bool wired = WireOf(m) != null;
            var sw = SwitchOf(m);
            if (sw == null) return wired ? SidechainState.On : SidechainState.None;
            bool on = sw.GetValue(0) == 1;
            return wired ? on ? SidechainState.On : SidechainState.Off : on ? SidechainState.Missing : SidechainState.None;
        }

        /// <summary>The name a wired source goes by: its track's when it is the end of one.</summary>
        public static string LabelOf(ReBuzzCore core, IMachine source)
        {
            if (source == null) return null;
            var track = Tracks(core).FirstOrDefault(t => t.End == source);
            return track.End != null ? track.Name : source.Name;
        }

        static List<(string Name, IMachine Head, IMachine End, List<IMachine> All)> Tracks(ReBuzzCore core) =>
            SongTracks.Of(core.SongCore).Entries
                .Where(e => e.Kind != TrackKind.MasterChain)
                .Select(e => (e.Name, Head: SongTracks.MachineOf(e.Head), All: e.Machines.Select(SongTracks.MachineOf).Where(x => x != null).ToList()))
                .Where(e => e.Head != null && e.All.Count > 0)
                .Select(e => (e.Name, e.Head, EndOf(e.All), e.All)).ToList();

        /// <summary>Where a track leaves: its last machine that feeds something outside it.</summary>
        static IMachine EndOf(List<IMachine> all) =>
            all.LastOrDefault(m => m.Outputs.Any(o => o.DestinationChannel == 0 && !all.Contains(o.Destination))) ?? all[^1];

        /// <summary>Every track but the machine's own, as it sounds after its effects.</summary>
        public static List<SidechainSource> TrackSources(ReBuzzCore core, IMachine m) =>
            Tracks(core).Where(t => !t.All.Contains(m)).Select(t => Source(core, m, t.End, t.Name)).ToList();

        /// <summary>The same tracks before their effects, where they have any.</summary>
        public static List<SidechainSource> BeforeEffects(ReBuzzCore core, IMachine m) =>
            Tracks(core).Where(t => !t.All.Contains(m) && t.Head != t.End).Select(t => Source(core, m, t.Head, t.Name)).ToList();

        /// <summary>Machines that are no track: a trigger that is not heard, for one.</summary>
        public static List<SidechainSource> OtherSources(ReBuzzCore core, IMachine m)
        {
            var inTracks = SongTracks.Of(core.SongCore).Entries.SelectMany(e => e.Machines).Select(SongTracks.MachineOf).ToHashSet();
            return core.SongCore.Machines.Where(x => x != m && !inTracks.Contains(x) && !x.IsControlMachine && x.DLL?.Info?.Type != MachineType.Master)
                .Select(x => Source(core, m, x, x.Name)).ToList();
        }

        static SidechainSource Source(ReBuzzCore core, IMachine m, IMachine from, string label)
        {
            bool current = WireOf(m)?.Source == from;
            string why = current ? null : from.Outputs.Any(o => o.Destination == m)
                ? $"{from.Name} already goes into {m.Name}'s {InputName(m, 0)}"
                : MachineEdits.WhyNotConnect(core, from, m);
            return new SidechainSource(from, label, why);
        }

        /// <summary>
        /// The sidechain listens to <paramref name="source"/> (null: to nothing, the machine to its own input again), one undo step. A wire from the
        /// same machine stays as it is. False, and nothing changed, when the song's rules refuse the wire.
        /// </summary>
        public static bool Set(ReBuzzCore core, IMachine m, IMachine source)
        {
            if (!Has(m)) return false;
            var was = WireOf(m);
            bool newWire = source != null && was?.Source != source;
            if (newWire && !core.SongCore.CanConnectMachines(source, m)) return false;
            using (MachineEditing.Group(core))
            {
                foreach (var c in m.Inputs.Where(c => c.DestinationChannel == Channel && c.Source != source).ToList())
                    core.SongCore.DisconnectMachines(c);
                if (newWire) core.SongCore.ConnectMachines(source, m, new[] { 0 }, new[] { Channel }, 0x4000, 0x4000);
                Listen(core, m, source != null);
            }
            return true;
        }

        /// <summary>Switches the machine to its second input or back to its own, where it has one switch for it.</summary>
        public static void Listen(ReBuzzCore core, IMachine m, bool on)
        {
            if (SwitchOf(m) is not { } sw || m is not MachineCore mc) return;
            int now = sw.GetValue(0), want = on ? 1 : now == 1 ? 0 : now;
            if (now != want) AgentActions.SetParameter(core, mc, sw, 0, want);
        }

        /// <summary>A wire to the machine's other input (its menu), one undo step.</summary>
        public static void MoveWire(ReBuzzCore core, IMachineConnection wire, int channel)
        {
            var m = wire?.Destination;
            if (!Has(m) || wire.DestinationChannel == channel) return;
            int amp = wire.Amp, pan = wire.Pan;
            var source = wire.Source;
            var outputs = wire.SourceChannels.ToArray();
            using (MachineEditing.Group(core))
            {
                core.SongCore.DisconnectMachines(wire);
                core.SongCore.ConnectMachines(source, m, outputs, new[] { channel }, amp, pan);
                Listen(core, m, WireOf(m) != null);
            }
        }
    }
}
