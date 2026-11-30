#nullable disable
// Neo Script (docs/specs/neo-script.md): a live-coding note machine. A script written in YAML (our own strict subset, compiled off the audio thread to a flat program that
// never allocates and is cut at a budget) plays notes and chords and sets up to 8 targets, parameters of other machines, in time with the song. Notes in and notes out as
// Neo Arp (a note insert before an instrument, or a free note wire); the targets are bound as the canvas modulators' are (the picker, the stored range, the agent's modulate
// tool). The logic is the engine's (Engine/ScriptEngine.cs); parameters are generated from Params.def; the editor is NeoScriptEditor.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Script
{
    /// <summary>
    /// Saved with the song and in presets: the script's text, and the targets' bindings. In a preset the text is on one line, with the two characters \n for a line break
    /// (Presets.txt keeps one line to a value): <see cref="ScriptLines.Decode"/> turns them back.
    /// </summary>
    public class NeoScriptState
    {
        public string Script { get; set; } = "";
        public List<ModTargetState> Targets { get; set; } = new List<ModTargetState>();
    }

    internal static class ScriptLines
    {
        /// <summary>A one-line text with \n in it (a preset's) becomes lines; a text that already has line breaks is as it is.</summary>
        public static string Decode(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\n') >= 0) return s ?? "";
            return s.Replace("\\n", "\n");
        }

        public static string Encode(string s) => (s ?? "").Replace("\r", "").Replace("\n", "\\n");
    }

    [MachineDecl(Name = "Neo Script", ShortName = "Script", Author = "neo-buzz", MaxTracks = 0, InputCount = 0, OutputCount = 1)]
    public partial class NeoScriptMachine : NeoMachineBase, IBuzzMachine, INoteCapable, INoteReceiver, IModulator, IScriptAgentHost, IDisposable
    {
        const int InputCapacity = 4096;

        readonly ScriptEngine engine;
        INoteEmitter emitter;
        readonly ScriptEvent[] input = new ScriptEvent[InputCapacity];
        int inputCount;
        // Notes that came the old way (MidiNote, from a thread that is not the audio thread): taken at the start of the next block.
        readonly ScriptEvent[] late = new ScriptEvent[InputCapacity];
        int lateCount;
        readonly object lateGate = new object();
        int rate;
        double beatsPerBar = 4;
        int barCheck;
        string scriptText = "";
        ScriptAgentApi api;
        readonly ModBank bank = new ModBank();
        readonly Timer maintenance;
        volatile bool needResolve = true;
        volatile bool disposed;
        bool resolveBusy;

        public NeoScriptMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            engine = new ScriptEngine(Values);
            ModulationBoard.Register(this);
            maintenance = new Timer(_ => Maintain(), null, 700, 700);
        }

        internal ScriptEngine Engine => engine;

        /// <summary>The text in the editor (what was last applied, good or not).</summary>
        internal string ScriptText => scriptText;

        /// <summary>Raised when the script was replaced from outside the editor (the agent, a preset, a song opening): the open editor shows the new text.</summary>
        internal event Action ScriptReplaced;

        /// <summary>Takes a script: compiled here, on the caller's thread; it takes over at the next step or bar. Returns the compile result.</summary>
        internal ScriptCompileResult Apply(string text)
        {
            scriptText = text ?? "";
            var r = engine.SetScript(scriptText);
            needResolve = true;
            return r;
        }

        // Note wires (docs/specs/note-wires.md): it takes notes and sends notes, so it can be a note insert.
        bool INoteCapable.AcceptsNotes => true;
        bool INoteCapable.SendsNotes => true;

        void INoteReceiver.ReceiveNotes(ReadOnlySpan<NoteMessage> events)
        {
            // Audio thread, just before Work: the events are kept for it.
            for (int i = 0; i < events.Length && inputCount < InputCapacity; i++)
            {
                var e = events[i];
                input[inputCount++] = new ScriptEvent { Offset = e.Offset, Kind = (ScriptKind)(byte)e.Kind, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Data2 };
            }
        }

        /// <summary>The old way in (a machine with no note wires reaches it through MidiNote): at the start of the next block.</summary>
        public void MidiNote(int channel, int value, int velocity)
        {
            var e = velocity > 0 ? ScriptEvent.On(0, channel, value, velocity) : ScriptEvent.Off(0, channel, value);
            lock (lateGate)
                if (lateCount < InputCapacity) late[lateCount++] = e;
        }

        public void MidiControlChange(int ctrl, int channel, int value)
        {
            var e = new ScriptEvent { Offset = 0, Kind = ScriptKind.Controller, Channel = (byte)(channel & 15), Data1 = (byte)(ctrl & 127), Data2 = value };
            lock (lateGate)
                if (lateCount < InputCapacity) late[lateCount++] = e;
        }

        /// <summary>The Panic command: every note the script sounds ends.</summary>
        public void Panic() => engine.RequestPanic();

        public bool Work(Sample[] output, int n, WorkModes mode)
        {
            Array.Clear(output, 0, n);
            if (SampleRate != rate)
            {
                rate = SampleRate;
                engine.SetSampleRate(rate);
            }
            emitter ??= host.Machine as INoteEmitter;

            // The notes that came by MidiNote go first (offset 0), then the wire's, which are in time order.
            if (lateCount > 0)
            {
                lock (lateGate)
                {
                    int free = InputCapacity - inputCount;
                    int take = Math.Min(free, lateCount);
                    if (take > 0)
                    {
                        Array.Copy(input, 0, input, take, Math.Min(inputCount, InputCapacity - take));
                        Array.Copy(late, 0, input, 0, take);
                        inputCount = Math.Min(InputCapacity, inputCount + take);
                    }
                    lateCount = 0;
                }
            }

            var block = new ScriptBlock { Samples = n, BeatsPerBar = beatsPerBar };
            ReadClock(ref block);
            engine.Process(in block, new ReadOnlySpan<ScriptEvent>(input, 0, inputCount));
            inputCount = 0;

            if (emitter != null)
            {
                var o = engine.Out;
                for (int i = 0; i < engine.OutCount; i++)
                {
                    ref var e = ref o[i];
                    if (e.Offset >= n) continue;
                    emitter.EmitNote(new NoteMessage { Offset = e.Offset, Kind = (NoteMessageKind)(byte)e.Kind, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Data2 });
                }
            }

            if (needResolve && !resolveBusy) { needResolve = false; ThreadPool.QueueUserWorkItem(_ => Maintain()); }
            try { ScriptTargets.Apply(bank, engine.TargetValue, engine.TargetDriven); }
            catch (Exception) { /* a parameter that went away: the next resolve finds it */ }
            return false;
        }

        /// <summary>The transport and the song position at the start of this block, from the host.</summary>
        void ReadClock(ref ScriptBlock block)
        {
            var mi = host?.MasterInfo;
            if (mi == null) return;
            int spt = Math.Max(1, mi.SamplesPerTick), tpb = Math.Max(1, mi.TicksPerBeat);
            block.SamplesPerBeat = (double)spt * tpb;
            try
            {
                var buzz = host.Machine?.Graph?.Buzz;
                if (buzz != null && buzz.Playing)
                {
                    block.Playing = true;
                    block.Beat = (buzz.Song.PlayPosition + mi.PosInTick / (double)spt) / tpb;
                }
                if (buzz != null && (barCheck++ & 63) == 0)
                {
                    int bars = (buzz as ISessionHost)?.Session?.BeatsPerBar ?? 4;
                    if (bars >= 1) beatsPerBar = bars;
                    block.BeatsPerBar = beatsPerBar;
                }
            }
            catch (Exception)
            {
                block.Playing = false;
            }
        }

        // ---------------------------------------------------------------- the song's state

        /// <summary>Kept with the song and in presets: the script and the targets (a target's base, so a reload resumes it).</summary>
        public NeoScriptState MachineState
        {
            get
            {
                var s = new NeoScriptState { Script = scriptText };
                lock (bank.Gate)
                    for (int i = 0; i < ModBank.Max; i++)
                    {
                        var t = bank.Slots[i];
                        if (!t.Used) continue;
                        s.Targets.Add(new ModTargetState
                        {
                            Slot = i, Machine = t.Machine, Param = t.Param, ParamIndex = t.ParamIndex, IsTrack = t.IsTrack, Track = t.Track,
                            Depth = t.Depth, Bipolar = t.Bipolar, RangeMin = t.RangeMin, RangeMax = t.RangeMax, Curve = t.Curve,
                            Base = t.Has ? t.Base : t.SavedBase, Applied = t.Has ? t.Applied : t.SavedApplied,
                        });
                    }
                return s;
            }
            set
            {
                value ??= new NeoScriptState();
                scriptText = ScriptLines.Decode(value.Script ?? "");
                if (scriptText.Length > 0) engine.SetScript(scriptText);
                else engine.SetScript("");
                lock (bank.Gate)
                {
                    for (int i = 0; i < ModBank.Max; i++) bank.Slots[i] = new ModSlot();
                    foreach (var t in value.Targets ?? new List<ModTargetState>())
                    {
                        if (t.Slot < 0 || t.Slot >= ModBank.Max) continue;
                        bank.Slots[t.Slot] = new ModSlot
                        {
                            Used = true, Machine = t.Machine ?? "", Param = t.Param ?? "", ParamIndex = t.ParamIndex, IsTrack = t.IsTrack, Track = t.Track,
                            Depth = Math.Clamp(t.Depth, -100, 100), Bipolar = t.Bipolar, RangeMin = t.RangeMin, RangeMax = t.RangeMax,
                            Curve = Math.Clamp(t.Curve, -100, 100), SavedBase = t.Base, SavedApplied = t.Applied,
                            State = (int)ModulationState.MachineMissing,
                        };
                    }
                }
                needResolve = true;
                ScriptReplaced?.Invoke();
            }
        }

        // ---------------------------------------------------------------- the agent

        /// <summary>Agent server: one operation (describe, read, set_script, bind_target, builtins) with its JSON arguments; the reply is JSON.</summary>
        public string Invoke(string op, string argsJson)
        {
            api ??= new ScriptAgentApi(engine, this);
            string reply = api.Invoke(op, argsJson);
            if (api.Edited) ScriptReplaced?.Invoke();
            return reply;
        }

        /// <summary>Agent server (machine_data_import): "script" loads a YAML file as the script; a script that does not compile is refused with its line and column.</summary>
        public string ImportData(string kind, string path, int item, Action<int, int> setParameter)
        {
            if (kind != "script") throw new ArgumentException($"Neo Script imports \"script\", not \"{kind}\"");
            string text = File.ReadAllText(path);
            var r = Apply(text);
            if (!r.Ok) throw new InvalidDataException($"line {r.Error.Value.Line}, column {r.Error.Value.Col}: {r.Error.Value.Message}");
            ScriptReplaced?.Invoke();
            return $"Script loaded: grid {r.Program.GridText}, {r.Program.TargetCount} targets; it takes over at the next step or bar.";
        }

        string IScriptAgentHost.Bind(int slot, string machineName, string parameterName, int track)
        {
            var graph = host?.Machine?.Graph;
            if (graph == null) return "the machine is not in a song";
            IMachine target = null;
            foreach (var m in graph.Machines) if (string.Equals(m.Name, machineName, StringComparison.OrdinalIgnoreCase) && !ReferenceEquals(m, host.Machine)) target = m;
            if (target == null) return $"there is no machine \"{machineName}\" in the song";
            IParameter parameter = null;
            foreach (var g in target.ParameterGroups)
            {
                if (g.Type != ParameterGroupType.Global && g.Type != ParameterGroupType.Track) continue;
                foreach (var p in g.Parameters)
                    if (p.Type != ParameterType.Note && string.Equals(p.Name, parameterName, StringComparison.OrdinalIgnoreCase)) { parameter = p; break; }
                if (parameter != null) break;
            }
            if (parameter == null) return $"{target.Name} has no parameter \"{parameterName}\"";
            var old = default(ModulationInfo);
            foreach (var t in ((IModulator)this).Targets) if (t.Slot == slot) old = t;
            return SetTarget(slot, target, parameter, track, old ?? new ModulationInfo(), out _);
        }

        IReadOnlyList<(int Slot, string Machine, string Parameter, string State)> IScriptAgentHost.Bindings()
        {
            var list = new List<(int, string, string, string)>();
            foreach (var t in ((IModulator)this).Targets) list.Add((t.Slot, t.Machine, t.Param, t.State.ToString()));
            return list;
        }

        void IScriptAgentHost.ScriptChanged(string text) => scriptText = text ?? "";

        // ---------------------------------------------------------------- IModulator (the targets: the picker, the stored range, the modulate tool)

        public IMachine Machine => host?.Machine;
        public string Kind => "Script";
        public float Output => 0f;
        public int ReadScope(float[] dest) => 0;
        public string ListenMachine { get => ""; set { } }
        public int ListenTrack { get => -1; set { } }

        public IReadOnlyList<ModulationInfo> Targets
        {
            get
            {
                var list = new List<ModulationInfo>();
                lock (bank.Gate)
                    for (int i = 0; i < ModBank.Max; i++)
                    {
                        var t = bank.Slots[i];
                        if (!t.Used) continue;
                        var info = new ModulationInfo
                        {
                            Slot = i, Source = host?.Machine?.Name ?? "", Kind = Kind, Machine = t.Machine, Param = t.Param, ParamIndex = t.ParamIndex,
                            Track = t.Track, IsTrack = t.IsTrack, Depth = t.Depth, Bipolar = t.Bipolar, RangeMin = t.RangeMin, RangeMax = t.RangeMax,
                            Curve = t.Curve, State = (ModulationState)t.State,
                        };
                        var p = t.Port;
                        if (p != null)
                        {
                            info.Min = p.Min; info.Max = p.Max; info.SafeMin = p.SafeMin; info.SafeMax = p.SafeMax;
                            info.Current = p.Get();
                            info.Base = t.Has ? t.Base : info.Current;
                            ScriptTargets.Range(t, p, out int lo, out int hi);
                            info.Low = lo; info.High = hi;
                        }
                        list.Add(info);
                    }
                return list;
            }
        }

        public string SetTarget(int slot, IMachine machine, IParameter parameter, int track, ModulationInfo info, out int placed)
        {
            placed = -1;
            if (machine == null || parameter == null) return "no such machine or parameter";
            if (ReferenceEquals(machine, host?.Machine)) return "a script can't drive its own machine";
            if (!(parameter.Group is { } g) || (g.Type != ParameterGroupType.Global && g.Type != ParameterGroupType.Track))
                return $"{parameter.Name} is not a parameter a script can drive (inputs and notes are not)";
            if (parameter.Type == ParameterType.Note) return $"{parameter.Name} is a note column, not a value";
            bool isTrack = g.Type == ParameterGroupType.Track;
            if (!isTrack) track = 0;
            if (isTrack && (track < 0 || track >= Math.Max(1, g.TrackCount))) return $"{machine.Name} has no track {track}";
            var port = ModResolver.Port(machine, parameter, track, out string refusal);
            lock (bank.Gate)
            {
                if (slot < 0)
                {
                    for (int i = 0; i < ModBank.Max && slot < 0; i++)
                    {
                        var t = bank.Slots[i];
                        if (t.Used && ReferenceEquals(t.Target, machine) && t.Param == parameter.Name && t.Track == track && t.IsTrack == isTrack) slot = i;
                    }
                    for (int i = 0; i < ModBank.Max && slot < 0; i++) if (!bank.Slots[i].Used) slot = i;
                    if (slot < 0) return $"{host?.Machine?.Name} already has {ModBank.Max} targets; remove one first";
                }
                if (slot >= ModBank.Max) return "slots are 0 to 7";
                var s = bank.Slots[slot];
                bool same = s.Used && ReferenceEquals(s.Target, machine) && s.Param == parameter.Name && s.Track == track && s.IsTrack == isTrack;
                if (s.Used && !same) Release(s);
                if (!same) s.Has = false;
                s.Used = true;
                s.Target = machine;
                s.Machine = machine.Name;
                s.Param = parameter.Name;
                s.ParamIndex = parameter.IndexInGroup;
                s.IsTrack = isTrack;
                s.Track = track;
                s.Depth = Math.Clamp(info?.Depth ?? 100, -100, 100);
                s.Bipolar = info?.Bipolar ?? false;
                s.Curve = Math.Clamp(info?.Curve ?? 0, -100, 100);
                s.RangeMin = info?.RangeMin ?? ModSlot.None;
                s.RangeMax = info?.RangeMax ?? ModSlot.None;
                s.SavedBase = s.SavedApplied = ModSlot.None;
                if (port == null)
                {
                    s.Port = null;
                    s.State = (int)ModulationState.Refused;
                }
                else
                {
                    if (!same) s.Port = port;
                    s.State = (int)ModulationState.Active;
                    s.Applied = ModSlot.None;
                }
                placed = slot;
            }
            if (port == null) return refusal;
            ModulationBoard.Raise();
            return null;
        }

        static void Release(ModSlot s)
        {
            var p = s.Port;
            if (p != null && s.Has)
            {
                try { if (p.Get() == s.Applied && s.Applied != s.Base) p.Put(s.Base); } catch (Exception) { }
            }
            s.Has = false;
        }

        public string EditTarget(int slot, ModulationInfo values)
        {
            if (slot < 0 || slot >= ModBank.Max || values == null) return "slots are 0 to 7";
            lock (bank.Gate)
            {
                var s = bank.Slots[slot];
                if (!s.Used) return "that slot has no target";
                s.Depth = Math.Clamp(values.Depth, -100, 100);
                s.Bipolar = values.Bipolar;
                s.Curve = Math.Clamp(values.Curve, -100, 100);
                bool both = values.RangeMin != ModSlot.None && values.RangeMax != ModSlot.None;
                s.RangeMin = both ? values.RangeMin : ModSlot.None;
                s.RangeMax = both ? values.RangeMax : ModSlot.None;
                s.Applied = ModSlot.None;   // the next block writes the value again inside the new range
            }
            ModulationBoard.Raise();
            return null;
        }

        public void RemoveTarget(int slot)
        {
            if (slot < 0 || slot >= ModBank.Max) return;
            lock (bank.Gate)
            {
                Release(bank.Slots[slot]);
                bank.Slots[slot] = new ModSlot();
            }
            ModulationBoard.Raise();
        }

        /// <summary>Off the audio thread (the first block after a change, and a timer): follows renames, drops deleted targets, finds a target by name where its machine was made again.</summary>
        internal void Maintain()
        {
            if (disposed || resolveBusy) return;
            resolveBusy = true;
            try
            {
                var machines = host?.Machine?.Graph?.Machines;
                if (machines == null) return;
                bool changed = false;
                lock (bank.Gate)
                {
                    for (int i = 0; i < ModBank.Max; i++)
                    {
                        var s = bank.Slots[i];
                        if (!s.Used) continue;
                        changed |= ResolveSlot(s, machines);
                    }
                }
                if (changed) ModulationBoard.Raise();
            }
            catch (Exception)
            {
                // The graph changed under us: the next round finds it.
            }
            finally
            {
                resolveBusy = false;
            }
        }

        bool ResolveSlot(ModSlot s, IList<IMachine> machines)
        {
            var before = (s.State, s.Machine, s.Port);
            IMachine m = s.Target as IMachine;
            if (m != null)
            {
                bool found = false;
                foreach (var x in machines) if (ReferenceEquals(x, m)) { found = true; break; }
                if (!found) { m = null; s.Target = null; s.Port = null; s.Has = false; }
            }
            if (m == null)
            {
                foreach (var x in machines)
                    if (x.Name == s.Machine && !ReferenceEquals(x, host?.Machine)) { m = x; break; }
                if (m == null)
                {
                    s.State = (int)ModulationState.MachineMissing;
                    return before.State != s.State;
                }
                s.Target = m;
                s.Port = null;
                s.Has = false;
            }
            s.Machine = m.Name;
            if (s.Port == null)
            {
                IParameter found = ModResolver.Find(m, s.IsTrack, s.Param, s.ParamIndex);
                if (found == null)
                {
                    s.State = (int)ModulationState.ParamMissing;
                    return before.State != s.State || before.Machine != s.Machine;
                }
                s.Param = found.Name;
                s.ParamIndex = found.IndexInGroup;
                var port = ModResolver.Port(m, found, s.Track, out _);
                s.Port = port;
                s.State = (int)(port == null ? ModulationState.Refused : ModulationState.Active);
            }
            return before.State != s.State || before.Machine != s.Machine || !ReferenceEquals(before.Port, s.Port);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { maintenance.Dispose(); } catch (Exception) { }
            try { bank.ReleaseAll(); } catch (Exception) { }
            ModulationBoard.Unregister(this);
        }

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "Reset: variables, seed and notes back to the start",
                Command = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => engine.RequestReset() },
            },
            new MenuItemVM
            {
                Text = "Panic: release every note",
                Command = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => Panic() },
            },
            new MenuItemVM
            {
                Text = "About Neo Script...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoAbout.Show(
                        "Neo Script — live coding in YAML: a small language of its own for notes and parameters. A grid from 1/1 to 1/64 (and triplets), variables and lists, handlers for " +
                        "start, every step, every bar and every note that arrives; notes, chords, scales, Euclidean rhythms, seeded dice, and up to 8 targets that move parameters of " +
                        "other machines, smoothed. It is compiled off the audio thread, cut at a budget, deterministic from its seed and sandboxed: no files, no network. A new script takes " +
                        "over at the next step or bar and no note is left hanging; a script with an error leaves the last good one running. Put it before a synth as a note insert, or on a note wire.\n\n" +
                        "Part of neo-buzz (docs/specs/neo-script.md).", "Neo Script"),
                },
            },
        };
    }

#if AVALONIA   // fork: the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoScriptEditor();
    }
#endif
}
