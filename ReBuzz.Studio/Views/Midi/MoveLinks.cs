// Fork (#374): unified model of everything that moves a control or the song: controller links (track page, global, legacy bindings),
// modulator links, and arrangement automation lanes. One record type with text, range/depth, edit, and remove (each an undo step).

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Agent.App;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Views.Midi
{
    internal enum MoveLinkKind { Controller, Modulator, Automation }

    /// <summary>One link that moves a control: a MIDI controller, a modulator, or an Arrangement automation lane (#374).</summary>
    internal sealed record MoveLink(
        MoveLinkKind Kind,
        string Badge,
        string Source,
        string TargetText,
        string Scope,
        MapTarget Target,
        MapInfo MapInfo = null,
        MidiBindingInfo LegacyBinding = null,
        IModulator Modulator = null,
        ModulationInfo ModInfo = null,
        IMachine Machine = null,
        IParameter Parameter = null,
        int Track = 0)
    {
        public bool IsCommand => Target?.IsCommand == true;
        public bool IsMixer => Target?.IsMixer == true;

        /// <summary>Combined text matched by the Map list's search box.</summary>
        public string SearchText =>
            $"{Badge} {Source} {TargetText} {Scope} {Target?.Machine} {Target?.ParamName} {Modulator?.Kind}";
    }

    internal static class MoveLinks
    {
        /// <summary>The modulator kinds offered in Add menus, in order (#374).</summary>
        public static readonly (string Label, string Kind, string DllName)[] AddKinds =
        {
            ("LFO", "LFO", "Neo LFO"),
            ("Envelope", "Envelope", "Neo Envelope"),
            ("Macro", "Macro", "Neo Macro"),
        };

        /// <summary>Every link currently moving one target: controllers, modulators, and automation (#374).</summary>
        public static IReadOnlyList<MoveLink> ForTarget(ReBuzzCore core, MapTarget target, IMachine machine = null, DeviceParam param = null)
        {
            var list = new List<MoveLink>();
            if (core == null) return list;

            if (target == null && param?.Parameter != null)
                target = MidiMapping.TargetOf(param.Parameter, param.Track);

            if (machine == null && param?.Parameter != null)
                machine = param.Machine;

            IParameter resolvedParam = param?.Parameter;
            int resolvedTrack = param?.Track ?? 0;
            if (resolvedParam == null && target != null && !target.IsCommand && !target.IsMixer)
                ResolveParam(core, target, out machine, out resolvedParam, out resolvedTrack);

            // 1. Controller links (selected track's page, global, and legacy bindings matching this target).
            if (core.MidiMapping is { } mm && target != null)
            {
                var seenLegacy = new HashSet<(string, string, int)>();
                foreach (var info in mm.Active())
                {
                    if (info.Target == null || !MatchesTarget(mm, info.Target, target)) continue;
                    if (info.Legacy)
                    {
                        var key = (info.Target.Machine, info.Target.ParamName, info.Target.Track);
                        seenLegacy.Add(key);
                        int ch = info.Source.Channel + 1;
                        int cc = info.Source.Number;
                        var legacy = new MidiBindingInfo(info.Target.Machine, info.Target.ParamName, info.Target.Track, ch, cc);
                        list.Add(FromController(mm, info, legacy, machine, resolvedParam, resolvedTrack));
                    }
                    else
                    {
                        list.Add(FromController(mm, info, null, machine, resolvedParam, resolvedTrack));
                    }
                }
                // Also include any legacy binding reported by MidiBackend that was not already in Active().
                if (machine != null && resolvedParam != null)
                {
                    var (ch0, cc) = resolvedParam.GetMIDIBinding(resolvedTrack);
                    if (ch0 >= 0 && cc >= 0 && !seenLegacy.Contains((machine.Name, resolvedParam.Name, resolvedTrack)))
                    {
                        var legacy = new MidiBindingInfo(machine.Name, resolvedParam.Name, resolvedTrack, ch0 + 1, cc);
                        var src = new MapSource("", MapKind.ControlChange, ch0, cc);
                        var info = new MapInfo { Scope = "global", Legacy = true, Source = src, Control = src.Short(), Short = src.Short(), Target = target };
                        list.Add(FromController(mm, info, legacy, machine, resolvedParam, resolvedTrack));
                    }
                }
            }

            // 2. Modulator links targeting this parameter.
            if (machine != null && resolvedParam != null && !IsInput(resolvedParam) && resolvedParam.Type != ParameterType.Note)
            {
                bool isTrack = resolvedParam.Group?.Type == ParameterGroupType.Track;
                foreach (var mod in ChainModulation.InSong(core))
                {
                    foreach (var info in ChainModulation.Targets(mod))
                    {
                        if (info.State == ModulationState.Refused) continue;
                        if (!ReferenceEquals(ModulationBoard.Resolve(mod, info), machine)) continue;
                        if (info.Param != resolvedParam.Name || info.IsTrack != isTrack || (isTrack && info.Track != resolvedTrack)) continue;
                        list.Add(FromModulator(mod, info, target, machine, resolvedParam, resolvedTrack));
                    }
                }
            }

            // 3. Arrangement automation lane.
            if (machine != null && resolvedParam != null && !IsInput(resolvedParam) && resolvedParam.Type != ParameterType.Note)
            {
                bool hasLane = param != null
                    ? DeviceMenus.HasLane(machine, param)
                    : HasLane(core, machine, resolvedParam, resolvedTrack);
                if (hasLane)
                {
                    list.Add(new MoveLink(
                        MoveLinkKind.Automation,
                        "Auto",
                        "Automation in the Arrangement",
                        TargetLabel(target, machine, resolvedParam, resolvedTrack),
                        "Arrangement",
                        target,
                        Machine: machine,
                        Parameter: resolvedParam,
                        Track: resolvedTrack));
                }
            }

            return list;
        }

        /// <summary>Every link in the song: all controller maps (global, track pages, legacy bindings) and all modulations (#374).</summary>
        public static IReadOnlyList<MoveLink> ForSong(ReBuzzCore core)
        {
            var list = new List<MoveLink>();
            if (core == null) return list;

            // 1. Controller links: all track pages, global entries, and legacy bindings.
            var seenLegacy = new HashSet<(string Machine, string Param, int Track)>();
            if (core.MidiMapping is { } mm)
            {
                foreach (var info in mm.All())
                {
                    if (info.Target == null) continue;
                    ResolveParam(core, info.Target, out var m, out var p, out int tr);
                    if (info.Legacy)
                    {
                        seenLegacy.Add((info.Target.Machine, info.Target.ParamName, info.Target.Track));
                        var legacy = new MidiBindingInfo(info.Target.Machine, info.Target.ParamName, info.Target.Track, info.Source.Channel + 1, info.Source.Number);
                        list.Add(FromController(mm, info, legacy, m, p, tr));
                    }
                    else
                    {
                        list.Add(FromController(mm, info, null, m, p, tr));
                    }
                }
            }

            // Ensure every legacy binding from MidiBackend.List is present (including if MidiMapping is null or missed any).
            if (core.SongCore != null)
            {
                foreach (var b in new MidiBackend(core).List(null))
                {
                    if (seenLegacy.Contains((b.Machine, b.Parameter, b.Track))) continue;
                    seenLegacy.Add((b.Machine, b.Parameter, b.Track));
                    var m = core.SongCore.MachinesList.FirstOrDefault(x => x.Name == b.Machine);
                    IParameter p = null;
                    if (m != null)
                    {
                        p = m.ParameterGroups.SelectMany(g => g.Parameters)
                            .FirstOrDefault(x => x.Name == b.Parameter && (b.Track == 0 || x.Group.Type == ParameterGroupType.Track));
                    }
                    var target = p != null ? MidiMapping.TargetOf(p, b.Track) : MapTarget.Parameter(b.Machine, b.Parameter, b.Track);
                    var src = new MapSource("", MapKind.ControlChange, b.Channel - 1, b.Controller);
                    var info = new MapInfo { Scope = "global", Legacy = true, Source = src, Control = src.Short(), Short = src.Short(), Target = target };
                    list.Add(FromController(core.MidiMapping, info, b, m, p, b.Track));
                }
            }

            // 2. Modulator links across the song.
            foreach (var mod in ChainModulation.InSong(core))
            {
                foreach (var info in ChainModulation.Targets(mod).OrderBy(t => t.Slot))
                {
                    if (info.State == ModulationState.Refused) continue;
                    var m = ModulationBoard.Resolve(mod, info);
                    IParameter p = null;
                    if (m != null)
                    {
                        var groupType = info.IsTrack ? ParameterGroupType.Track : ParameterGroupType.Global;
                        p = m.ParameterGroups.Where(g => g.Type == groupType).SelectMany(g => g.Parameters)
                            .FirstOrDefault(x => x.Name == info.Param);
                    }
                    var target = p != null
                        ? MidiMapping.TargetOf(p, info.Track)
                        : MapTarget.Parameter(info.Machine, (info.IsTrack ? MapTarget.TrackPrefix : "") + info.Param, info.Track);
                    list.Add(FromModulator(mod, info, target, m, p, info.Track));
                }
            }

            return list;
        }

        /// <summary>The live value text for a control's head, including modulation range when modulators move it (#374).</summary>
        public static string LiveValueText(IMachine machine, DeviceParam param)
        {
            if (param == null) return "";
            string now = param.Describe(param.Value);
            if (machine == null || param.IsInput || param.Parameter == null || param.Parameter.Type == ParameterType.Note) return now;
            var incoming = ModulationBoard.Incoming(machine)
                .Where(i => i.Param == param.Parameter.Name && i.IsTrack == param.IsTrack && (!i.IsTrack || i.Track == param.Track))
                .ToList();
            if (incoming.Count == 0) return now;
            int lo = Math.Clamp(incoming.Min(i => i.Low), param.Min, param.Max);
            int hi = Math.Clamp(incoming.Max(i => i.High), param.Min, param.Max);
            return $"{now}, moving between {param.Describe(lo)} and {param.Describe(hi)}";
        }

        /// <summary>Edits range, invert, and takeover of a controller link (one undo step) (#374).</summary>
        public static bool EditControllerDrive(ReBuzzCore core, MoveLink link, double min, double max, bool invert, Takeover takeover)
        {
            if (core?.MidiMapping is not { } mm || link?.Kind != MoveLinkKind.Controller || link.Target == null || link.IsCommand)
                return false;
            if (min < 0 || max > 1 || min > max) return false;
            if (link.MapInfo?.Legacy == true)
            {
                // Replace a legacy binding with a new-style global entry so range/invert/takeover are preserved.
                using (Machines.MachineEdits.Group(core))
                {
                    if (link.LegacyBinding is { } lb)
                        new MidiBackend(core).Unbind(lb.Machine, lb.Parameter, lb.Track);
                    var drive = new MapDrive { Min = min, Max = max, Invert = invert, Takeover = takeover };
                    return mm.MapControl(link.MapInfo.Source, KnobEncoding.Absolute, link.Target, MapScope.Global, drive).Ok;
                }
            }
            return mm.SetDrive(link.Target, min, max, invert, takeover);
        }

        /// <summary>Edits a modulator link's depth or polarity (one undo step). Returns refusal or null (#374).</summary>
        public static string EditModulator(ReBuzzCore core, MoveLink link, Action<ModulationInfo> change)
        {
            if (core == null || link?.Kind != MoveLinkKind.Modulator || link.Modulator == null || link.ModInfo == null)
                return "That link is gone.";
            return ModulationEdits.Edit(core, link.Modulator, link.ModInfo.Slot, change);
        }

        /// <summary>Removes one link as one undo step (#374).</summary>
        public static bool Remove(ReBuzzCore core, MoveLink link)
        {
            if (core == null || link == null) return false;
            if (link.Kind == MoveLinkKind.Modulator)
            {
                if (link.Modulator == null || link.ModInfo == null) return false;
                ModulationEdits.Remove(core, link.Modulator, link.ModInfo.Slot);
                return true;
            }
            if (link.Kind == MoveLinkKind.Controller)
            {
                if (link.LegacyBinding is { } lb)
                {
                    new MidiBackend(core).Unbind(lb.Machine, lb.Parameter, lb.Track);
                    core.MidiMapping?.Rebuild();
                    return true;
                }
                var mm = core.MidiMapping;
                var info = link.MapInfo;
                if (mm == null || info == null) return false;
                return mm.Edit((c, s) =>
                {
                    if (info.Scope == "global")
                    {
                        var list = s.Global ?? c.Global;
                        list.RemoveAll(e => e.Target.Equals(info.Target) && e.Source.Equals(info.Source));
                    }
                    else if (info.TrackId != null && s.Find(info.TrackId) is { } pages && info.Page >= 0 && info.Page < pages.Pages.Count)
                    {
                        var page = pages.Pages[info.Page];
                        if (info.Slot >= 0)
                            page.Slots.Remove(info.Slot);
                        else
                            page.Direct.RemoveAll(e => e.Target.Equals(info.Target) && e.Source.Equals(info.Source));
                    }
                });
            }
            return false;
        }

        /// <summary>Creates a new modulator machine near the target and wires it to the parameter in ONE undo step (#374).</summary>
        public static IModulator AddNewModulator(ReBuzzCore core, string dllName, IMachine targetMachine, IParameter param, int track, out string error)
        {
            error = null;
            if (core == null || targetMachine == null || param == null) { error = "Nothing to modulate."; return null; }
            var kind = core.Instruments.FirstOrDefault(i => i.MachineDLL?.Name == dllName && !i.MachineDLL.IsMissing && !i.MachineDLL.IsCrashed);
            if (kind == null) { error = $"{dllName} is not installed."; return null; }
            IModulator created = null;
            string refusal = null;
            using (Machines.MachineEdits.Group(core))
            {
                created = ChainModulation.Add(core, kind, targetMachine);
                if (created != null)
                    refusal = ModulationEdits.Add(core, created, targetMachine, param, track);
            }
            error = refusal;
            return created;
        }

        /// <summary>Removes every controller link in the song (track pages, global, and legacy bindings) in ONE undo step (#374).</summary>
        public static int ClearAllControllers(ReBuzzCore core)
        {
            if (core == null) return 0;
            int count = 0;
            using (Machines.MachineEdits.Group(core))
            {
                if (core.MidiMapping is { } mm)
                {
                    mm.Edit((c, s) =>
                    {
                        var g = s.Global ?? c.Global;
                        count += g.Count;
                        g.Clear();
                        foreach (var t in s.Tracks)
                            foreach (var p in t.Pages)
                            {
                                count += p.Slots.Count + p.Direct.Count;
                                p.Slots.Clear();
                                p.Direct.Clear();
                            }
                    });
                }
                if (core.SongCore != null)
                {
                    var backend = new MidiBackend(core);
                    var legacy = backend.List(null);
                    foreach (var b in legacy)
                    {
                        backend.Unbind(b.Machine, b.Parameter, b.Track);
                        count++;
                    }
                    if (legacy.Count > 0) core.MidiMapping?.Rebuild();
                }
            }
            return count;
        }

        /// <summary>Removes every modulation link in the song in ONE undo step (#374).</summary>
        public static int ClearAllModulation(ReBuzzCore core)
        {
            if (core == null) return 0;
            int count = 0;
            using (Machines.MachineEdits.Group(core))
            {
                foreach (var mod in ChainModulation.InSong(core))
                {
                    foreach (var info in ChainModulation.Targets(mod).ToList())
                    {
                        ModulationEdits.Remove(core, mod, info.Slot);
                        count++;
                    }
                }
            }
            return count;
        }

        /// <summary>Resolves a parameter MapTarget back to its machine, parameter, and track.</summary>
        public static bool ResolveParam(ReBuzzCore core, MapTarget target, out IMachine machine, out IParameter param, out int track)
        {
            machine = null;
            param = null;
            track = 0;
            if (core == null || target == null || target.IsCommand || target.IsMixer) return false;
            machine = core.SongCore?.MachinesList.FirstOrDefault(m => m.Name == target.Machine);
            if (machine == null) return false;
            param = core.MidiMapping?.ParameterOf(target);
            if (param == null)
            {
                var gt = target.IsTrackParam ? ParameterGroupType.Track : target.IsInputParam ? ParameterGroupType.Input : ParameterGroupType.Global;
                param = machine.ParameterGroups.Where(g => g.Type == gt).SelectMany(g => g.Parameters)
                    .FirstOrDefault(p => p.Name == target.ParamName);
            }
            track = target.Track;
            return param != null;
        }

        /// <summary>Display label for a target: "Machine · Parameter" (with track number when there are more), or the command/mixer name.</summary>
        public static string TargetLabel(MapTarget target, IMachine machine = null, IParameter param = null, int track = 0)
        {
            if (target == null) return machine != null && param != null ? $"{machine.Name} · {param.Name}" : "";
            if (target.IsCommand || target.IsMixer) return target.Text;
            string mName = machine?.Name ?? target.Machine;
            string pName = param?.Name ?? target.ParamName;
            bool multiTrack = param != null
                ? param.Group?.Type == ParameterGroupType.Track && param.Group.TrackCount > 1
                : target.IsTrackParam && target.Track > 0;
            return multiTrack ? $"{mName} · {pName} (Track {track + 1})" : $"{mName} · {pName}";
        }

        /// <summary>Short kind label for a modulator badge: "LFO", "Env", "Mac", "Step".</summary>
        public static string ShortKind(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return "Mod";
            return kind.Length <= 4 ? kind : kind.Substring(0, 3);
        }

        // ------------------------------------------------------------------ internals

        static MoveLink FromController(MidiMapping mm, MapInfo info, MidiBindingInfo legacy, IMachine machine, IParameter param, int track)
        {
            string badge;
            string source;
            if (legacy != null)
            {
                badge = $"CC{legacy.Controller}";
                source = $"Chan {legacy.Channel}, Ctrl {legacy.Controller}";
            }
            else if (info.Slot >= 0)
            {
                badge = info.Short;
                string trackName = info.TrackId != null && info.TrackId.Contains(':')
                    ? info.TrackId.Substring(info.TrackId.IndexOf(':') + 1)
                    : mm?.SelectedTrack?.Name ?? "Track";
                source = $"{info.Short} · {trackName}";
            }
            else
            {
                badge = info.Source.Compact;
                source = info.Source.Short();
            }
            string scope = info.Scope == "track"
                ? (info.TrackId != null && info.TrackId.Contains(':') ? info.TrackId.Substring(info.TrackId.IndexOf(':') + 1) : "This Track")
                : "Global";
            return new MoveLink(
                MoveLinkKind.Controller,
                badge,
                source,
                TargetLabel(info.Target, machine, param, track),
                scope,
                info.Target,
                MapInfo: info,
                LegacyBinding: legacy,
                Machine: machine,
                Parameter: param,
                Track: track);
        }

        static MoveLink FromModulator(IModulator mod, ModulationInfo info, MapTarget target, IMachine machine, IParameter param, int track)
        {
            string targetText = info.IsTrack && (param == null || param.Group?.TrackCount > 1)
                ? $"{info.Machine} · {info.Param} (Track {info.Track + 1})"
                : $"{info.Machine} · {info.Param}";
            return new MoveLink(
                MoveLinkKind.Modulator,
                ShortKind(mod.Kind),
                mod.Machine?.Name ?? mod.Kind,
                targetText,
                "",
                target,
                Modulator: mod,
                ModInfo: info,
                Machine: machine,
                Parameter: param,
                Track: track);
        }

        static bool MatchesTarget(MidiMapping mm, MapTarget mapped, MapTarget control)
        {
            if (mapped.Equals(control)) return true;
            return mapped.IsMixer && control.IsMixer && mapped.Bank > 0 && control.Bank == 0
                && mapped.Mix == control.Mix && mapped.Send == control.Send
                && mm.BankTrack(mapped.Bank)?.Id == control.Strip;
        }

        static bool IsInput(IParameter p) => p?.Group?.Type == ParameterGroupType.Input;

        static bool HasLane(ReBuzzCore core, IMachine machine, IParameter param, int track)
        {
            if (core?.Arrangement is not { } a) return false;
            var groups = machine.ParameterGroups;
            for (int g = 0; g < groups.Count; g++)
                if (ReferenceEquals(groups[g], param.Group))
                    return a.HasParameterLane(machine.Name, new ColumnKey(g, param.IndexInGroup, track));
            return false;
        }
    }
}
