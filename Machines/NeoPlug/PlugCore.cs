#nullable disable
// One Neo Plug machine's plug-in: opening it, the 64-slot parameter bank that mirrors it, state, MIDI, and the audio
// block. The generator and the effect machine are thin shells over this (docs/specs/plugin-host.md §3.3 to §3.6).
//
// Threads. PlugMain (see PlugMain.cs) opens, closes, saves and loads state and runs the pump; it holds Gate for the
// calls that must not overlap the audio. The audio thread takes Gate with TryEnter and plays silence when it can't.
// Nothing on the audio path allocates.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using NeoBuzz.Plug;

namespace NeoBuzz.Plug
{
    /// <summary>What one slot is bound to, for the manifest and the tests.</summary>
    public struct SlotBinding
    {
        public int Slot;
        public uint Id;
        public string Name, Units, Module;
        public int Steps, Max, Default;
        public double Min, MaxValue, DefValue;
    }

    sealed class PlugCore : IDisposable
    {
        public const int Slots = 64, Chunk = 256, MaxTracks = 16;
        public const int RawMax = 65534;
        static readonly bool DebugMidi = Environment.GetEnvironmentVariable("NEOPLUG_DEBUG") == "1";
        public static readonly HashSet<PlugCore> Live = new();

        public readonly object Gate = new();
        /// <summary>Guards the plug-in's editor (H3) against the plug-in being closed under it. Never held with Gate taken second.</summary>
        public readonly object EditorLock = new();
        PlugEditorSession editor;
        internal IntPtr PluginHandle => plugin;
        internal void EditorOpened(PlugEditorSession s) { lock (EditorLock) editor = s; }
        internal void EditorClosed(PlugEditorSession s) { lock (EditorLock) if (ReferenceEquals(editor, s)) editor = null; }
        readonly IBuzzMachineHost host;
        readonly bool effect;

        IntPtr plugin;
        PlugNative.ClassInfo info;
        public PlugState State = new();
        public volatile bool Missing;
        public string Problem = "";
        public volatile bool Busy;
        public bool Instrument { get; private set; }
        public bool IsOpen => plugin != IntPtr.Zero;
        public string Name => State.Name ?? "";

        // Slots
        readonly uint[] slotId = new uint[Slots];
        readonly bool[] bound = new bool[Slots];
        readonly double[] smin = new double[Slots], smax = new double[Slots], sdef = new double[Slots];
        readonly int[] ssteps = new int[Slots];
        readonly string[] sname = new string[Slots], sunits = new string[Slots], smodule = new string[Slots];
        readonly int[] mirror = new int[Slots];
        readonly int[] defRaw = new int[Slots];   // the value a slot has when the plug-in is opened: its default for the engine (the engine sets new machines to their defaults)
        readonly int[] toController = new int[Slots];   // 1: the pump tells the plug-in's controller about the engine's write
        readonly int[] pending = new int[Slots];
        readonly long[] wroteAt = new long[Slots];
        IParameter[] slotParams;
        int applyQueued;
        readonly int[] applyValue = new int[Slots];
        int nativeParamCount;
        public int Revision;
        public int NativeParamCount => IsOpen && !Missing ? Volatile.Read(ref nativeParamCount) : 0;

        // Output buses (H1b): the plug-in's output buses or ports; one of them feeds the machine's output
        int outCount = 1;
        string[] outNames = new string[0];
        volatile int outBus;
        public int OutputCount => outCount;
        public int OutBus => outBus;
        public IReadOnlyList<string> OutputNames => outNames;

        public void SetOutBus(int index)
        {
            index = Math.Clamp(index, 0, 15);
            outBus = index;
            var p = plugin;
            if (p != IntPtr.Zero) PlugNative.np_out_select(p, index < outCount ? index : 0);
        }

        void ReadOutputs()
        {
            int n = Math.Max(1, PlugNative.np_out_count(plugin));
            var names = new string[n];
            var buf = new byte[128];
            for (int i = 0; i < n; i++)
            {
                names[i] = PlugNative.np_out_info(plugin, i, buf, buf.Length, out _) == 0 ? PlugNative.Str(buf) : "";
                if (names[i].Length == 0) names[i] = "Output " + (i + 1);
            }
            outCount = n;
            outNames = names;
            PlugNative.np_out_select(plugin, outBus < n ? outBus : 0);
        }

        // Song loading (item 3 of H1b): the engine writes slot values (its starting zeros, then the song's) while a song loads, before the
        // plug-in's own state arrives; the state is the truth, so those writes are held until it has been loaded, and dropped then.
        // A machine that never gets a state (one made from the Gear menu) gets them after a moment.
        volatile bool awaitState;
        long awaitSince;
        readonly int[] deferred = new int[Slots];
        readonly int[] guardStartupDefault = new int[Slots];
        int needApplyFromGuard;

        /// <summary>The plug-in has just been opened for a machine whose state may follow (a song loading).</summary>
        public void AwaitState()
        {
            Array.Fill(deferred, -1);
            Array.Clear(guardStartupDefault, 0, Slots);
            Volatile.Write(ref awaitSince, Environment.TickCount64);
            awaitState = true;
        }

        /// <summary>The state arrived (or there is none to wait for): what was held is dropped.</summary>
        public void StateArrived()
        {
            awaitState = false;
            Array.Fill(deferred, -1);
            Array.Clear(guardStartupDefault, 0, Slots);
        }

        /// <summary>
        /// Protects a freshly opened plug-in's live initial patch values when ManagedMachineHost.SetParameterDefaults
        /// sends DefValue (defRaw[i]) right after SetInstrument / MachineState during interactive machine creation.
        /// </summary>
        public void GuardStartupDefaults()
        {
            for (int i = 0; i < Slots; i++)
                Volatile.Write(ref guardStartupDefault[i], bound[i] && Volatile.Read(ref mirror[i]) != defRaw[i] ? 1 : 0);
        }

        // Audio
        int rate = 44100;
        int latency, tailFrames;
        int auxIn;
        int quiet;
        double beatPos;
        bool wasPlaying;
        readonly float[] inL = new float[Chunk], inR = new float[Chunk], auxL = new float[Chunk], auxR = new float[Chunk], outL = new float[Chunk], outR = new float[Chunk];
        readonly PlugNative.Event[] events = new PlugNative.Event[1024];
        readonly PlugNative.Event[] chunkEvents = new PlugNative.Event[1024];
        readonly PlugNative.Event[] outEvents = new PlugNative.Event[512];
        readonly PlugEventQueue<PlugNative.Event> midiQueue = new(1024, 128);   // note-ons stop 128 short of full: a note-off always gets in
        volatile bool stopAll;
        volatile bool resetRequested;
        public volatile int MidiChannel;

        // Tracks (generator)
        readonly int[] trackKey = new int[MaxTracks];
        readonly int[] pendingNote = new int[MaxTracks], pendingVel = new int[MaxTracks], pendingDelay = new int[MaxTracks];
        readonly int[] carryNote = new int[MaxTracks], carryVel = new int[MaxTracks], carryFrames = new int[MaxTracks];
        readonly int[] pendingParam = new int[MaxTracks], pendingValue = new int[MaxTracks];

        // Placement (H2): where the plug-in runs, and whether its sandbox is still there
        string placement = PlugPlacement.InProcess;        // the placement it is open with (resolved)
        public string Placement => placement;
        public string PlacementWhy { get; private set; } = "";
        public bool Sandboxed => PlugPlacement.IsSandbox(placement);
        public volatile bool Crashed;
        public string CrashReason { get; private set; } = "";
        public int ServerPid { get; private set; }
        PlugState lastGood;                                  // the state a reload starts from: the last one saved, loaded or taken in the background
        int changes, snapped;
        long snapAt = Environment.TickCount64;
        int reactivateQueued;       // 1 while a re-activation (the host's rate changed) waits on PlugMain: a block posts one job, not one each
        readonly Action reactivateJob;
        internal Action<Action> Poster = PlugMain.Post;   // a test replaces it to see how many jobs a mismatch posts
        readonly Sample[] held = new Sample[2048];   // the last block played: repeated once when a state save holds the gate, not zeros
        int heldCount;
        bool heldSound;
        long lastRender;   // when a block last came in (the audio is running): the snapshot waits, its state save holds the gate
        IntPtr workgroupSet;
        /// <summary>Raised on PlugMain when the placement or the crash state changed (the machine refreshes its menu and manifest).</summary>
        public event Action PlacementChanged;

        // MIDI out: a note wire now (docs/specs/note-wires.md). A song saved before kept one target machine by name: it waits here until the host takes it and makes the wire.
        volatile string midiTargetName = "";
        INoteEmitter emitter;
        volatile bool notesOut;

        public PlugCore(IBuzzMachineHost host, bool effect)
        {
            this.host = host;
            this.effect = effect;
            reactivateJob = ReactivateIfMismatched;
            if (effect) mix = new PlugMixStage();
            Array.Fill(pending, -1);
            Array.Fill(trackKey, -1);
            Array.Fill(pendingNote, -1);
            Array.Fill(pendingVel, -1);
            Array.Fill(pendingDelay, -1);
            Array.Fill(carryNote, -1);
            Array.Fill(pendingParam, -1);
            Array.Fill(pendingValue, -1);
            lock (Live) Live.Add(this);
            PlugMain.AddPump(Pump);
        }

        public void Dispose()
        {
            PlugMain.RemovePump(Pump);
            lock (Live) Live.Remove(this);
            try { PlugMain.Invoke(CloseNow, 10000); } catch (Exception) { }
        }

        static void Log(string m) => Console.Error.WriteLine("[neoplug] " + m);

        /// <summary>
        /// Audio thread: the host plays at <paramref name="hostRate"/> and the plug-in does not. Asks PlugMain to re-activate it, once until that has run
        /// (a block each posted a closure and took PlugMain's queue lock). Returns whether a job was posted.
        /// </summary>
        internal bool RequestReactivate(int hostRate)
        {
            if (hostRate <= 0 || hostRate == rate) return false;
            if (Interlocked.Exchange(ref reactivateQueued, 1) != 0) return false;
            Poster(reactivateJob);
            return true;
        }

        void ReactivateIfMismatched()
        {
            try { if (HostRate() != rate) Reactivate(offlineMode); }
            finally { Volatile.Write(ref reactivateQueued, 0); }
        }

        /// <summary>
        /// PlugMain: whether the plug-in's own window may flush its edits now. While blocks come in they carry the edits (a flush stops the plug-in's
        /// processing and takes the gate, which silences the block that finds it taken), so the flush waits until the audio has been quiet for a moment.
        /// </summary>
        internal bool FlushDue(long now) => now - Volatile.Read(ref lastRender) >= 250;

        int HostRate()
        {
            int sr = 0;
            try { sr = host?.MasterInfo?.SamplesPerSec ?? 0; } catch (Exception) { }
            return sr > 0 ? sr : 44100;
        }

        // --- Opening and closing (PlugMain) ----------------------------------------------------------

        /// <summary>Opens the plug-in an entry names. Returns false (the machine shows as missing) when it can't.</summary>
        public bool Open(PlugEntry entry, string display, bool fromSong)
        {
            if (!PlugMock.IsMockPath(entry?.Path) && !PlugNative.Available(out string why))
            {
                Missing = true;
                Problem = why;
                return false;
            }
            return PlugMain.Invoke(() => OpenOnMain(entry, display, fromSong));
        }

        bool OpenOnMain(PlugEntry entry, string display, bool fromSong)
        {
            Busy = true;
            try
            {
                lock (Gate)
                {
                    CloseLocked();
                    State.Format = entry.Format;
                    State.Path = entry.Path;
                    State.Id = entry.Id;
                    State.Name = entry.Name;
                    State.Vendor = entry.Vendor;
                    State.Display = display ?? entry.Display;
                    var err = new byte[1024];
                    string why;
                    string place;
                    if (PlugMock.IsMockPath(entry.Path))
                    {
                        place = PlugPlacement.InProcess;
                        why = "in-process mock plug-in";
                    }
                    else
                    {
                        place = PlugPlacement.Resolve(State.Placement, entry.Format, entry.Id, entry.Name, entry.Path, out why);
                        if (PlugPlacement.IsSandbox(place) && PlugNative.np_server_available() == 0)
                        {
                            why = "the sandbox server (neoplug-server) is not installed beside the plug-in library, so it runs in process";
                            place = PlugPlacement.InProcess;
                        }
                    }
                    placement = place;
                    PlacementWhy = why;
                    Crashed = false;
                    CrashReason = "";
                    string openId = string.IsNullOrEmpty(entry.Id) ? null : entry.Id;
                    plugin = PlugPlacement.IsSandbox(place)
                        ? PlugNative.np_open_ex(entry.Path, openId, PlugPlacement.Native(place), err, err.Length)
                        : PlugNative.np_open(entry.Path, openId, err, err.Length);
                    if (plugin == IntPtr.Zero)
                    {
                        Missing = true;
                        Problem = "could not load: " + PlugNative.Str(err);
                        Log($"{entry.Name}: {Problem}");
                        PlacementChanged?.Invoke();
                        return false;
                    }
                    Missing = false;
                    Problem = "";
                    ServerPid = PlugPlacement.IsSandbox(place) ? PlugNative.np_server_pid(plugin) : 0;
                    workgroupSet = IntPtr.Zero;
                    PlugNative.np_info(plugin, out info);
                    Instrument = info.is_instrument != 0;
                    rate = HostRate();
                    if (PlugNative.np_activate(plugin, rate, Chunk, 0, err, err.Length) != 0)
                        Log($"{entry.Name}: activate failed: {PlugNative.Str(err)}");
                    Refresh();
                    ReadOutputs();
                    Bind();
                    ReadNoteNames();
                    Volatile.Write(ref nativeParamCount, PlugNative.np_param_count(plugin));
                    Interlocked.Increment(ref Revision);
                    Log($"loaded {entry.Format} \"{entry.Name}\" at {rate} Hz ({nativeParamCount} parameters, {CountBound()} bound, latency {latency}), {PlugPlacement.Label(place).ToLowerInvariant()}" +
                        (ServerPid > 0 ? $" (server {ServerPid})" : "") + $"; {why}");
                    PlacementChanged?.Invoke();
                    return true;
                }
            }
            finally { Busy = false; }
        }

        void Refresh()
        {
            latency = Math.Max(0, PlugNative.np_latency(plugin));
            int tail = PlugNative.np_tail(plugin);
            tailFrames = tail < 0 ? rate * 6 : tail;
            auxIn = PlugNative.np_aux_channels(plugin);
        }

        int CountBound()
        {
            int n = 0;
            for (int i = 0; i < Slots; i++) if (bound[i]) n++;
            return n;
        }

        /// <summary>What the plug-in's editor can do for a window API ("hwnd", "nsview"): 1 embedded, 2 floating, 0 none. UI thread.</summary>
        public int EditorSupport(string api)
        {
            if (Missing || plugin == IntPtr.Zero || Busy || Crashed) return 0;
            if (!PlugMock.IsMockHandle(plugin) && !(OperatingSystem.IsWindows() && api == "hwnd") && !(OperatingSystem.IsMacOS() && api == "nsview")) return 0;
            try
            {
                lock (EditorLock) return plugin == IntPtr.Zero ? 0 : PlugNative.np_gui_support(plugin, api);
            }
            catch (Exception) { return 0; }
        }

        public bool EditorOpen => editor != null;

        // --- Note names (docs/specs/daw-modes.md §8.9, NM1) ---------------------------------------------------
        // What the plug-in calls its keys (a drum plug-in's pads): CLAP's note-name extension, VST3's program pitch names. Read on the main
        // thread (PlugMain) when it opens, loads state, or says they changed (np_poll's PollNoteNames), then kept as an immutable array the UI
        // reads without a lock. The version moves only when the names do.

        readonly struct NoteName
        {
            public readonly int Key, Channel;
            public readonly string Name;
            public NoteName(int key, int channel, string name) { Key = key; Channel = channel; Name = name; }
        }

        static readonly NoteName[] noNames = Array.Empty<NoteName>();
        NoteName[] noteNames = noNames;
        int noteNameVersion;
        readonly byte[] noteNameBuf = new byte[PlugNative.NoteNameSize * 512];

        /// <summary>Changes whenever the plug-in's note names do. Any thread.</summary>
        public int NoteNameVersion => Volatile.Read(ref noteNameVersion);

        /// <summary>Raised (on PlugMain) after the names changed.</summary>
        public event Action NoteNamesChanged;

        /// <summary>The plug-in's named keys for a MIDI channel (-1: all), as the studio's note map reads them. Any thread; null when it names none.</summary>
        public IReadOnlyList<NoteMapEntry> ReadNoteMap(int channel)
        {
            var names = Volatile.Read(ref noteNames);
            if (names.Length == 0) return null;
            var list = new List<NoteMapEntry>(names.Length);
            var seen = new HashSet<int>();
            foreach (var n in names)
            {
                if (channel >= 0 && n.Channel >= 0 && n.Channel != channel) continue;
                if (!seen.Add(n.Key)) continue;
                list.Add(new NoteMapEntry(n.Key, n.Name));
            }
            return list;
        }

        /// <summary>Reads the names again (PlugMain, the plug-in open). Raises NoteNamesChanged when they differ.</summary>
        void ReadNoteNames()
        {
            NoteName[] now = noNames;
            if (plugin != IntPtr.Zero && !Missing && !Crashed)
            {
                try
                {
                    int n = Math.Min(PlugNative.np_note_names(plugin, noteNameBuf, 512), 512);
                    if (n > 0)
                    {
                        now = new NoteName[n];
                        for (int i = 0; i < n; i++)
                        {
                            int o = i * PlugNative.NoteNameSize;
                            int key = BitConverter.ToInt32(noteNameBuf, o), ch = BitConverter.ToInt32(noteNameBuf, o + 4);
                            int len = 0;
                            while (len < 64 && noteNameBuf[o + 8 + len] != 0) len++;
                            now[i] = new NoteName(key, ch, Encoding.UTF8.GetString(noteNameBuf, o + 8, len));
                        }
                    }
                }
                catch (Exception) { now = noNames; }       // (an older library without np_note_names: no names)
            }
            var was = noteNames;
            bool same = was.Length == now.Length;
            for (int i = 0; same && i < now.Length; i++)
                same = was[i].Key == now[i].Key && was[i].Channel == now[i].Channel && was[i].Name == now[i].Name;
            if (same) return;
            Volatile.Write(ref noteNames, now);
            Interlocked.Increment(ref noteNameVersion);
            try { NoteNamesChanged?.Invoke(); } catch (Exception) { }
        }

        void CloseLocked()
        {
            if (plugin == IntPtr.Zero) return;
            // An open editor goes first: the plug-in's window must not outlive the plug-in.
            lock (EditorLock)
            {
                var e = editor;
                editor = null;
                e?.PluginGone();
            }
            try { PlugNative.np_deactivate(plugin); } catch (Exception) { }
            try { PlugNative.np_close(plugin); } catch (Exception) { }
            plugin = IntPtr.Zero;
            Volatile.Write(ref nativeParamCount, 0);
            ReadNoteNames();     // (none: the plug-in is gone)
        }

        /// <summary>Closes the plug-in at process exit or on dispose (PlugMain).</summary>
        public void CloseNow()
        {
            lock (Gate) CloseLocked();
        }

        /// <summary>Closes any open plug-in and resets all 64 slots back to unbound empty state (Undo of ChoosePlugin).</summary>
        public void CloseAndResetEmpty()
        {
            PlugMain.Invoke(() =>
            {
                lock (Gate)
                {
                    CloseLocked();
                    State = new PlugState();
                    Missing = false;
                    Problem = "";
                    Crashed = false;
                    CrashReason = "";
                    outCount = 1;
                    outNames = Array.Empty<string>();
                    outBus = 0;
                    for (int i = 0; i < Slots; i++) ClearSlotLocked(i);
                    Interlocked.Increment(ref Revision);
                    PlacementChanged?.Invoke();
                }
            });
            PushToEngine();
        }

        void ClearSlotLocked(int i)
        {
            bound[i] = false;
            slotId[i] = 0;
            sname[i] = sunits[i] = smodule[i] = "";
            ssteps[i] = 0;
            smin[i] = 0;
            smax[i] = 1;
            sdef[i] = 0;
            mirror[i] = 0;
            defRaw[i] = 0;
            Volatile.Write(ref pending[i], -1);
            Volatile.Write(ref toController[i], 0);
            Volatile.Write(ref guardStartupDefault[i], 0);
        }

        void SyncSlotIdsStringLocked()
        {
            var ids = new string[Slots];
            for (int i = 0; i < Slots; i++) ids[i] = bound[i] ? slotId[i].ToString() : "";
            State.SlotIds = string.Join(",", ids);
        }

        // --- Slots -------------------------------------------------------------------------------------

        void Bind()
        {
            for (int i = 0; i < Slots; i++)
            {
                bound[i] = false;
                slotId[i] = 0;
                sname[i] = sunits[i] = smodule[i] = "";
                ssteps[i] = 0;
                Volatile.Write(ref pending[i], -1);
                Volatile.Write(ref guardStartupDefault[i], 0);
            }
            int count = PlugNative.np_param_count(plugin);
            Volatile.Write(ref nativeParamCount, count);
            var infos = new List<PlugNative.ParamInfo>();
            for (int k = 0; k < count; k++)
                if (PlugNative.np_param_info_at(plugin, k, out var pi) == 0) infos.Add(pi);
            var byId = new Dictionary<uint, PlugNative.ParamInfo>();
            foreach (var pi in infos) byId[pi.id] = pi;

            var saved = new List<string>((State.SlotIds ?? "").Split(','));
            bool haveMap = saved.Count == Slots && saved.Exists(s => s.Length > 0);
            var used = new HashSet<uint>();
            if (haveMap)
            {
                for (int i = 0; i < Slots; i++)
                    if (uint.TryParse(saved[i], out uint id) && byId.TryGetValue(id, out var pi) && used.Add(id)) Assign(i, pi);
            }
            else
            {
                int next = 0;
                foreach (var pi in infos)
                {
                    const int skip = PlugNative.ParamReadOnly | PlugNative.ParamHidden | PlugNative.ParamBypass;
                    if ((pi.flags & PlugNative.ParamAutomatable) == 0 || (pi.flags & skip) != 0) continue;
                    if (next >= Slots) break;
                    used.Add(pi.id);
                    Assign(next++, pi);
                }
            }
            // an id of 0 is a valid parameter id, so unbound slots are the empty entries
            SyncSlotIdsStringLocked();
            for (int i = 0; i < Slots; i++)
            {
                mirror[i] = bound[i] ? ToRaw(i, PlugNative.np_param_get(plugin, slotId[i])) : 0;
                defRaw[i] = bound[i] ? ToRaw(i, sdef[i]) : 0;
                toController[i] = 0;
            }
        }

        void Assign(int i, PlugNative.ParamInfo pi)
        {
            string unit = PlugNative.Str(pi.module);
            bool numeric = unit.Length > 0 && unit.All(char.IsDigit);   // a VST3 unit id, not a name
            bound[i] = true;
            slotId[i] = pi.id;
            smin[i] = pi.min;
            smax[i] = pi.max;
            sdef[i] = pi.def;
            ssteps[i] = pi.flags != 0 && (pi.flags & PlugNative.ParamStepped) != 0 && pi.steps > 0 ? pi.steps : 0;
            sname[i] = PlugNative.Str(pi.name);
            sunits[i] = PlugNative.Str(pi.units);
            smodule[i] = numeric ? "" : unit;
        }

        public int SlotMax(int i) => bound[i] && ssteps[i] > 0 ? ssteps[i] : RawMax;

        int ToRaw(int i, double v)
        {
            double span = smax[i] - smin[i];
            if (!(span > 0)) return 0;
            double t = Math.Clamp((v - smin[i]) / span, 0, 1);
            return ssteps[i] > 0 ? (int)Math.Round(t * ssteps[i]) : (int)Math.Round(t * RawMax);
        }

        double ToValue(int i, int raw)
        {
            double span = smax[i] - smin[i];
            if (ssteps[i] > 0) return smin[i] + span * Math.Clamp(raw, 0, ssteps[i]) / ssteps[i];
            return (double)(float)(smin[i] + span * Math.Clamp(raw, 0, RawMax) / (double)RawMax);   // a float: what plug-ins keep, so two paths give the same state
        }

        public bool IsBound(int i) => i >= 0 && i < Slots && bound[i];
        public int SlotValue(int i) => i >= 0 && i < Slots ? Volatile.Read(ref mirror[i]) : 0;

        public int FindBoundSlot(uint id)
        {
            for (int i = 0; i < Slots; i++)
                if (bound[i] && slotId[i] == id) return i;
            return -1;
        }

        static double NormalizedToNative(in PlugNative.ParamInfo pi, double norm)
        {
            norm = Math.Clamp(norm, 0.0, 1.0);
            double span = pi.max - pi.min;
            if (!(span > 0)) return pi.min;
            int steps = (pi.flags & PlugNative.ParamStepped) != 0 && pi.steps > 0 ? pi.steps : 0;
            if (steps > 0) return pi.min + span * Math.Round(norm * steps) / steps;
            return (double)(float)(pi.min + span * norm);
        }

        static string FormatParamValue(IntPtr handle, in PlugNative.ParamInfo pi, double nativeVal, byte[] buf)
        {
            if (handle != IntPtr.Zero && PlugNative.np_param_text(handle, pi.id, nativeVal, buf, buf.Length) >= 0)
            {
                string t = PlugNative.Str(buf);
                if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
            }
            string units = PlugNative.Str(pi.units);
            string num = nativeVal.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (units.Length == 0) return num;
            return units == "%" || units == "°" ? num + units : num + "\u00A0" + units;
        }

        /// <summary>Enumerates all native plug-in parameters (even >64) with current values and slot bindings.</summary>
        public IReadOnlyList<PluginParameterEntry> GetAllParameters()
        {
            if (Missing || plugin == IntPtr.Zero || Crashed) return Array.Empty<PluginParameterEntry>();
            try
            {
                return PlugMain.Invoke(() =>
                {
                    if (Missing || plugin == IntPtr.Zero || Crashed) return (IReadOnlyList<PluginParameterEntry>)Array.Empty<PluginParameterEntry>();
                    int count = PlugNative.np_param_count(plugin);
                    Volatile.Write(ref nativeParamCount, count);
                    var list = new List<PluginParameterEntry>(Math.Max(0, count));
                    var buf = new byte[160];
                    var slotById = new Dictionary<uint, int>();
                    for (int s = 0; s < Slots; s++)
                        if (bound[s]) slotById[slotId[s]] = s;
                    for (int k = 0; k < count; k++)
                    {
                        if (PlugNative.np_param_info_at(plugin, k, out var pi) != 0) continue;
                        double span = pi.max - pi.min;
                        int slot = slotById.TryGetValue(pi.id, out int bs) ? bs : -1;
                        double cur = slot >= 0 && Volatile.Read(ref pending[slot]) is int pend && pend >= 0
                            ? ToValue(slot, pend)
                            : PlugNative.np_param_get(plugin, pi.id);
                        double norm = span > 0 ? Math.Clamp((cur - pi.min) / span, 0.0, 1.0) : 0.0;
                        double defNorm = span > 0 ? Math.Clamp((pi.def - pi.min) / span, 0.0, 1.0) : 0.0;
                        string rawMod = PlugNative.Str(pi.module);
                        string group = rawMod.Length > 0 && rawMod.All(char.IsDigit) ? "" : rawMod;
                        string units = PlugNative.Str(pi.units);
                        string valText = FormatParamValue(plugin, in pi, cur, buf);
                        int steps = (pi.flags & PlugNative.ParamStepped) != 0 && pi.steps > 0 ? pi.steps : 0;
                        bool isReadOnly = (pi.flags & PlugNative.ParamReadOnly) != 0;
                        bool isAuto = (pi.flags & PlugNative.ParamAutomatable) != 0 && !isReadOnly;
                        list.Add(new PluginParameterEntry(
                            pi.id, k, PlugNative.Str(pi.name), group, units, valText,
                            norm, defNorm, steps, isAuto, isReadOnly, slot));
                    }
                    return (IReadOnlyList<PluginParameterEntry>)list;
                }, 15000);
            }
            catch (Exception) { return Array.Empty<PluginParameterEntry>(); }
        }

        public double GetParameterNormalized(uint id)
        {
            if (Missing || plugin == IntPtr.Zero || Crashed) return 0.0;
            int slot = FindBoundSlot(id);
            if (slot >= 0)
            {
                int max = SlotMax(slot);
                return max > 0 ? Math.Clamp(SlotValue(slot) / (double)max, 0.0, 1.0) : 0.0;
            }
            try
            {
                return PlugMain.Invoke(() =>
                {
                    if (plugin == IntPtr.Zero || !TryFindParamInfo(id, out var pi)) return 0.0;
                    double span = pi.max - pi.min;
                    return span > 0 ? Math.Clamp((PlugNative.np_param_get(plugin, id) - pi.min) / span, 0.0, 1.0) : 0.0;
                }, 5000);
            }
            catch (Exception) { return 0.0; }
        }

        public string DescribeParameter(uint id, double norm)
        {
            if (Missing || plugin == IntPtr.Zero || Crashed) return "";
            try
            {
                return PlugMain.Invoke(() =>
                {
                    if (plugin == IntPtr.Zero || !TryFindParamInfo(id, out var pi)) return "";
                    double val = NormalizedToNative(in pi, norm);
                    return FormatParamValue(plugin, in pi, val, new byte[160]);
                }, 5000);
            }
            catch (Exception) { return ""; }
        }

        public void SetParameterNormalized(uint id, double norm)
        {
            if (Missing || plugin == IntPtr.Zero || Crashed) return;
            norm = Math.Clamp(norm, 0.0, 1.0);
            int slot = FindBoundSlot(id);
            if (slot >= 0)
            {
                int max = SlotMax(slot);
                int raw = (int)Math.Round(norm * max);
                SlotSet(slot, raw);
                try { slotParams?[slot]?.SetValue(1 << 16, raw); } catch (Exception) { }
                try
                {
                    PlugMain.Invoke(() =>
                    {
                        if (plugin != IntPtr.Zero && FlushDue(Environment.TickCount64))
                            lock (Gate) PlugNative.np_param_set(plugin, id, ToValue(slot, raw));
                        return 0;
                    }, 5000);
                }
                catch (Exception) { }
                return;
            }
            try
            {
                PlugMain.Invoke(() =>
                {
                    if (plugin == IntPtr.Zero || !TryFindParamInfo(id, out var pi)) return 0;
                    if ((pi.flags & PlugNative.ParamReadOnly) != 0) return 0;
                    double val = NormalizedToNative(in pi, norm);
                    midiQueue.Push(new PlugNative.Event { type = PlugNative.EvParam, param_id = id, value = val }, isNoteOn: false);
                    lock (Gate)
                    {
                        if (plugin != IntPtr.Zero) PlugNative.np_param_set(plugin, id, val);
                    }
                    Interlocked.Increment(ref changes);
                    return 0;
                }, 5000);
            }
            catch (Exception) { }
        }

        public bool BindParameterToSlot(uint id, int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= Slots || Missing || plugin == IntPtr.Zero || Crashed) return false;
            bool ok;
            try
            {
                ok = PlugMain.Invoke(() =>
                {
                    lock (Gate)
                    {
                        if (plugin == IntPtr.Zero || !TryFindParamInfo(id, out var pi)) return false;
                        for (int i = 0; i < Slots; i++)
                            if (i != slotIndex && bound[i] && slotId[i] == id) ClearSlotLocked(i);
                        Assign(slotIndex, pi);
                        mirror[slotIndex] = ToRaw(slotIndex, PlugNative.np_param_get(plugin, id));
                        defRaw[slotIndex] = ToRaw(slotIndex, pi.def);
                        Volatile.Write(ref pending[slotIndex], -1);
                        Volatile.Write(ref toController[slotIndex], 0);
                        SyncSlotIdsStringLocked();
                        Interlocked.Increment(ref changes);
                        Interlocked.Increment(ref Revision);
                        return true;
                    }
                }, 10000);
            }
            catch (Exception) { return false; }
            if (ok) PushToEngine();
            return ok;
        }

        public bool UnbindSlot(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= Slots || Missing || plugin == IntPtr.Zero || Crashed) return false;
            bool ok;
            try
            {
                ok = PlugMain.Invoke(() =>
                {
                    lock (Gate)
                    {
                        if (!bound[slotIndex]) return false;
                        ClearSlotLocked(slotIndex);
                        SyncSlotIdsStringLocked();
                        Interlocked.Increment(ref changes);
                        Interlocked.Increment(ref Revision);
                        return true;
                    }
                }, 10000);
            }
            catch (Exception) { return false; }
            if (ok) PushToEngine();
            return ok;
        }

        bool TryFindParamInfo(uint id, out PlugNative.ParamInfo found)
        {
            int count = PlugNative.np_param_count(plugin);
            for (int k = 0; k < count; k++)
                if (PlugNative.np_param_info_at(plugin, k, out var pi) == 0 && pi.id == id) { found = pi; return true; }
            found = default;
            return false;
        }

        public List<SlotBinding> Bindings()
        {
            var list = new List<SlotBinding>();
            for (int i = 0; i < Slots; i++)
                if (bound[i])
                    list.Add(new SlotBinding
                    {
                        Slot = i, Id = slotId[i], Name = sname[i], Units = sunits[i], Module = smodule[i], Steps = ssteps[i], Max = SlotMax(i),
                        Min = smin[i], MaxValue = smax[i], DefValue = sdef[i], Default = defRaw[i],
                    });
            return list;
        }

        /// <summary>The machine's slot property setter (the engine's thread, inside Tick). Idempotent: ReBuzz re-sending the value we mirror does nothing.</summary>
        public void SlotSet(int i, int raw)
        {
            if (i < 0 || i >= Slots) return;
            if (awaitState)
            {
                // Before the plug-in's state: the write waits (and a slot's own value is not changed meanwhile).
                if (raw != Volatile.Read(ref mirror[i])) Volatile.Write(ref deferred[i], raw);
                return;
            }
            if (Interlocked.Exchange(ref guardStartupDefault[i], 0) == 1 && raw == defRaw[i])
            {
                int keep = Volatile.Read(ref mirror[i]);
                if (keep != raw)
                {
                    Volatile.Write(ref applyValue[i], keep + 1);
                    Volatile.Write(ref needApplyFromGuard, 1);
                }
                return;
            }
            if (raw == Volatile.Read(ref mirror[i])) return;
            Volatile.Write(ref mirror[i], raw);
            Volatile.Write(ref wroteAt[i], Environment.TickCount64);
            Interlocked.Increment(ref changes);
            if (bound[i])
            {
                Volatile.Write(ref pending[i], raw);
                Volatile.Write(ref toController[i], 1);
            }
        }

        /// <summary>The text of a slot value as the plug-in shows it ("-6.0 dB", "Saw").</summary>
        public string SlotText(int i, int raw)
        {
            if (i < 0 || i >= Slots || !bound[i] || plugin == IntPtr.Zero) return null;
            try
            {
                var buf = new byte[160];
                return PlugNative.np_param_text(plugin, slotId[i], ToValue(i, raw), buf, buf.Length) >= 0 ? PlugNative.Str(buf) : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The text for a value, asked on PlugMain (the engine's describe calls come from other threads).</summary>
        public string SlotTextSafe(int i, int raw)
        {
            if (Missing || plugin == IntPtr.Zero || PlugMain.OnThread) return SlotText(i, raw);
            string cached = textCache(i, raw);
            return cached;
        }

        readonly Dictionary<long, string> texts = new();
        string textCache(int i, int raw)
        {
            long key = ((long)i << 32) | (uint)raw;
            lock (texts)
            {
                if (texts.TryGetValue(key, out var t)) return t;
            }
            string s;
            try { s = PlugMain.Invoke(() => SlotText(i, raw), 2000); } catch (Exception) { return null; }
            lock (texts)
            {
                if (texts.Count > 4096) texts.Clear();
                texts[key] = s;
            }
            return s;
        }

        /// <summary>Gives the engine the slots' names and ranges, and its values the plug-in's (the caller's thread, not PlugMain).</summary>
        public void PushToEngine()
        {
            var runtime = host as IBuzzMachineHostRuntime;
            if (runtime == null) return;
            lock (texts) texts.Clear();
            for (int i = 0; i < Slots; i++)
            {
                if (bound[i])
                {
                    string desc = smodule[i].Length > 0 ? $"{sname[i]} ({smodule[i]})" : sname[i];
                    if (sunits[i].Length > 0) desc += " [" + sunits[i] + "]";
                    runtime.SetGlobalParameterInfo(i, sname[i], desc, 0, SlotMax(i), defRaw[i], true);
                }
                else runtime.SetGlobalParameterInfo(i, "Slot " + (i + 1), "Unused", 0, RawMax, 0, false);
            }
            runtime.SetGlobalParameterInfo(Slots, "Output", outCount > 1 ? "Which output bus of the plug-in feeds this machine: " + string.Join(", ", outNames.Select((n, k) => $"{k} {n}")) : "The plug-in has one output",
                0, Math.Max(1, Math.Min(15, outCount - 1)), 0, outCount > 1);
            try
            {
                var list = host.Machine.ParameterGroups[1].Parameters;
                if (list.Count > Slots && outBus > 0) list[Slots].SetValue(1 << 16, outBus);
                var p = new IParameter[Slots];
                for (int i = 0; i < Slots && i < list.Count; i++) p[i] = list[i];
                slotParams = p;
                for (int i = 0; i < Slots; i++) p[i]?.SetValue(1 << 16, Volatile.Read(ref mirror[i]));
            }
            catch (Exception e) { Log("could not set the slot values: " + e.Message); }
        }

        // --- The pump (PlugMain, every ~20 ms) --------------------------------------------------------

        void Pump()
        {
            if (plugin == IntPtr.Zero || Missing || Busy || Crashed) return;
            try
            {
                if (Sandboxed)
                {
                    // The sandbox's server may have ended (a crash, a hang, a kill): the slot is silent, and the machine says so.
                    if (PlugNative.np_status(plugin) == 2) { MarkCrashed(); return; }
                    FollowWorkgroup();
                    SnapshotIfChanged();
                }
                PlugNative.np_idle(plugin);
                if (awaitState && Environment.TickCount64 - Volatile.Read(ref awaitSince) > 1500)
                {
                    // No state came (a machine made from the Gear menu): what was held was the engine's starting values, not edits.
                    // The engine takes the plug-in's values instead, and writes after this reach the plug-in.
                    awaitState = false;
                    for (int i = 0; i < Slots; i++)
                        if (Interlocked.Exchange(ref deferred[i], -1) >= 0 && bound[i]) Volatile.Write(ref applyValue[i], Volatile.Read(ref mirror[i]) + 1);
                    if (Interlocked.Exchange(ref applyQueued, 1) == 0) ThreadPool.QueueUserWorkItem(_ => ApplyToEngine());
                }
                int flags = PlugNative.np_poll(plugin);
                if ((flags & PlugNative.PollFlush) != 0 && FlushDue(Environment.TickCount64)) lock (Gate) PlugNative.np_flush(plugin);   // the plug-in's own window changed a value: apply it now when no audio runs (running blocks carry it)
                if ((flags & PlugNative.PollDirty) != 0) Interlocked.Increment(ref changes);
                if ((flags & PlugNative.PollLatency) != 0) Refresh();
                if ((flags & PlugNative.PollRestart) != 0) Reactivate(offlineMode);
                if ((flags & PlugNative.PollNoteNames) != 0) lock (Gate) ReadNoteNames();
                long now = Environment.TickCount64;
                bool any = Interlocked.Exchange(ref needApplyFromGuard, 0) != 0;
                for (int i = 0; i < Slots; i++)
                {
                    if (!bound[i]) continue;
                    // The engine wrote this slot: the processor gets it as an event; a VST3 controller needs to be told too.
                    if (Volatile.Read(ref toController[i]) == 1 && Volatile.Read(ref pending[i]) < 0)
                    {
                        Volatile.Write(ref toController[i], 0);
                        PlugNative.np_param_set(plugin, slotId[i], ToValue(i, Volatile.Read(ref mirror[i])));
                    }
                    if (now - Volatile.Read(ref wroteAt[i]) < 400 || Volatile.Read(ref pending[i]) >= 0) continue;
                    int raw = ToRaw(i, PlugNative.np_param_get(plugin, slotId[i]));
                    if (raw == Volatile.Read(ref mirror[i])) continue;
                    if (DebugMidi) Log($"pump: {sname[i]} is {raw} in the plug-in, {Volatile.Read(ref mirror[i])} in the engine: the engine follows");
                    Volatile.Write(ref mirror[i], raw);
                    Volatile.Write(ref applyValue[i], raw + 1);
                    Interlocked.Increment(ref changes);
                    any = true;
                }
                if (any && Interlocked.Exchange(ref applyQueued, 1) == 0) ThreadPool.QueueUserWorkItem(_ => ApplyToEngine());
            }
            catch (Exception) { }
        }

        // The plug-in changed a parameter itself (its own window, an automation echo): tell the engine, off PlugMain, since
        // IParameter.SetValue takes the machine's work lock.
        void ApplyToEngine()
        {
            try
            {
                var p = slotParams;
                if (p == null) return;
                for (int i = 0; i < Slots; i++)
                {
                    int v = Interlocked.Exchange(ref applyValue[i], 0);
                    if (v > 0) p[i]?.SetValue(1 << 16, v - 1);
                }
            }
            catch (Exception) { }
            finally { Volatile.Write(ref applyQueued, 0); }
        }

        // --- State ---------------------------------------------------------------------------------------

        /// <summary>The state for a song: the plug-in's own blob, deflated, with the identity and the slot map.</summary>
        public PlugState SaveState()
        {
            if (Missing || plugin == IntPtr.Zero) return State;
            if (Crashed)
            {
                // The plug-in is gone: a song saved now keeps the last state it had.
                var keep = (lastGood ?? State).Copy();
                keep.MidiChannel = MidiChannel;
                keep.MidiOut = midiTargetName;
                keep.Placement = State.Placement;
                return keep;
            }
            try
            {
                var saved = PlugMain.Invoke(CaptureState, 20000);
                if (Sandboxed && saved != null && !Crashed) lastGood = saved.Copy();
                return saved;
            }
            catch (Exception e)
            {
                Log("could not save the plug-in's state: " + e.Message);
                return State;
            }
        }

        /// <summary>PlugMain: the plug-in's state as a song keeps it.</summary>
        PlugState CaptureState()
        {
            {
                {
                    PlugNative.np_idle(plugin);
                    lock (Gate)
                    {
                        // Engine-side slot writes no block has delivered yet go to the plug-in now: its state has to hold them.
                        for (int i = 0; i < Slots; i++)
                        {
                            int v = Interlocked.Exchange(ref pending[i], -1);
                            if (v >= 0 && bound[i])
                            {
                                PlugNative.np_param_set(plugin, slotId[i], ToValue(i, v));
                                Volatile.Write(ref toController[i], 0);
                                if (DebugMidi) Log($"save: slot {i} ({sname[i]}) queued {v} flushed into the plug-in");
                            }
                        }
                        int size = PlugNative.np_state_save(plugin, null, 0);
                        if (size > 0)
                        {
                            var blob = new byte[size];
                            int got = PlugNative.np_state_save(plugin, blob, size);
                            if (got > 0 && got <= size) State.Blob = PlugState.Pack(got == size ? blob : blob.AsSpan(0, got).ToArray());
                            if (DebugMidi) Log($"save: {got} bytes; plug-in values now " + string.Join(", ", Enumerable.Range(0, Slots).Where(k => bound[k]).Take(4).Select(k => $"{sname[k]}={ToRaw(k, PlugNative.np_param_get(plugin, slotId[k]))}")));
                        }
                    }
                    var copy = State.Copy();
                    copy.MidiChannel = MidiChannel;
                    copy.MidiOut = midiTargetName;
                    return copy;
                }
            }
        }

        // --- The sandbox (H2) ----------------------------------------------------------------------------------

        readonly object crashLock = new object();

        /// <summary>Reads the sandbox's state now, for a caller that asks (machine_describe, the menu): the pump notices a crash within 20 ms, an offline render can end before that.</summary>
        public void CheckCrashed()
        {
            if (Crashed || !Sandboxed || plugin == IntPtr.Zero || Missing) return;
            if (PlugNative.np_status(plugin) == 2) MarkCrashed();
        }

        void MarkCrashed()
        {
            lock (crashLock)
            {
            if (Crashed) return;
            var text = new byte[256];
            PlugNative.np_status_text(plugin, text, text.Length);
            CrashReason = PlugNative.Str(text);
            // An open editor goes: its window belongs to the process that is gone.
            PlugEditorSession open;
            lock (EditorLock) { open = editor; editor = null; }
            try { open?.PluginGone(); } catch (Exception) { }
            // Order matters: the revision is bumped first and Crashed (volatile) is published last. A reader on another thread that
            // sees Crashed (CheckCrashed returns at once for it) must also see the new Revision, or it serves the manifest cached
            // from before the crash. Closing the editor can take long on macOS (it waits for the UI thread), which made the window wide.
            Interlocked.Increment(ref Revision);
            Crashed = true;
            Log($"{Name}: the plug-in's sandbox ended: {CrashReason}. The slot is silent; reload it from the machine's menu.");
            PlacementChanged?.Invoke();
            }
        }

        /// <summary>The state a reload starts from: the last one saved, loaded or taken in the background, else what the machine knows.</summary>
        public PlugState LastGoodOrCurrent()
        {
            var keep = (lastGood ?? State).Copy();
            keep.MidiChannel = MidiChannel;
            keep.MidiOut = midiTargetName;
            keep.Placement = State.Placement;
            return keep;
        }

        /// <summary>A sandboxed plug-in's state is taken now and then while it changes, so a reload after a crash is not far behind (the song's own autosave is unchanged).</summary>
        void SnapshotIfChanged()
        {
            long now = Environment.TickCount64;
            int c = Volatile.Read(ref changes);
            if (c == snapped || now - snapAt < 15000 || awaitState) return;
            // The save holds the gate, and a block that finds it taken is silent: while audio runs it waits (at most a minute), so a render
            // and a song playing do not lose a block to it, and two runs of one song stay the same samples.
            if (now - Volatile.Read(ref lastRender) < 250 && now - snapAt < 60000) return;
            snapAt = now;
            snapped = c;
            try
            {
                lock (Gate)
                {
                    int size = PlugNative.np_state_save(plugin, null, 0);
                    if (size <= 0) return;
                    var blob = new byte[size];
                    int got = PlugNative.np_state_save(plugin, blob, size);
                    if (got <= 0 || got > size || Crashed) return;
                    var copy = State.Copy();
                    copy.Blob = PlugState.Pack(got == size ? blob : blob.AsSpan(0, got).ToArray());
                    copy.MidiChannel = MidiChannel;
                    copy.MidiOut = midiTargetName;
                    lastGood = copy;
                }
            }
            catch (Exception) { }
        }

        /// <summary>macOS: the audio device's workgroup, for the servers' audio threads (the engine attaches and detaches it as the device changes).</summary>
        void FollowWorkgroup()
        {
            if (!OperatingSystem.IsMacOS()) return;
            var wg = (host as IBuzzMachineHostRuntime)?.AudioWorkgroup ?? IntPtr.Zero;
            if (wg == workgroupSet) return;
            workgroupSet = wg;
            try { PlugNative.np_set_workgroup(wg, (host as IBuzzMachineHostRuntime)?.AudioWorkgroupPeriod ?? 0.003); } catch (Exception) { }
        }

        /// <summary>One line for the machine's menu and the agent: where it runs, and whether its server is up.</summary>
        public string PlacementText()
        {
            CheckCrashed();
            string label = PlugPlacement.Label(placement);
            if (!Sandboxed) return label.ToLowerInvariant() + (PlacementWhy.StartsWith("forced") ? " (" + PlacementWhy + ")" : "");
            if (Crashed) return $"{label.ToLowerInvariant()}: CRASHED, {CrashReason}; silent until reloaded";
            return $"{label.ToLowerInvariant()}, server {ServerPid}" + (PlacementWhy.StartsWith("forced") ? " (" + PlacementWhy + ")" : "");
        }

        /// <summary>Loads a song's state (the plug-in is open already, or missing and the state is kept unchanged).</summary>
        public void LoadState(PlugState s)
        {
            MidiChannel = Math.Clamp(s.MidiChannel, 0, 15);
            SetLegacyTarget(s.MidiOut);
            notesOut = s.NotesOut || !string.IsNullOrEmpty(s.MidiOut);
            StateArrived();
            if (Missing || plugin == IntPtr.Zero)
            {
                var keep = s.Copy();
                State = keep;
                return;
            }
            bool mapChanged = !string.Equals(State.SlotIds ?? "", s.SlotIds ?? "", StringComparison.Ordinal);
            State.MidiChannel = s.MidiChannel;
            State.MidiOut = s.MidiOut;
            State.NotesOut = notesOut;
            var blob = PlugState.Unpack(s.Blob);
            if ((blob == null || blob.Length == 0) && !mapChanged) return;
            try
            {
                PlugMain.Invoke(() =>
                {
                    Busy = true;
                    try
                    {
                        lock (Gate)
                        {
                            if (blob != null && blob.Length > 0)
                            {
                                var err = new byte[512];
                                PlugNative.np_deactivate(plugin);
                                int rc = PlugNative.np_state_load(plugin, blob, blob.Length, err, err.Length);
                                PlugNative.np_activate(plugin, rate, Chunk, offlineMode ? 1 : 0, err, err.Length);
                                PlugNative.np_idle(plugin);
                                Refresh();
                                ReadNoteNames();      // (a program or a kit loaded with the state names the keys its own way)
                                if (rc != 0) Log($"state load failed: {PlugNative.Str(err)}");
                            }
                            if (mapChanged)
                            {
                                State.SlotIds = s.SlotIds;
                                Bind();
                                Interlocked.Increment(ref Revision);
                            }
                            for (int i = 0; i < Slots; i++)
                                if (bound[i]) Volatile.Write(ref mirror[i], ToRaw(i, PlugNative.np_param_get(plugin, slotId[i])));
                            Array.Fill(pending, -1);
                            Array.Fill(toController, 0);
                            if (DebugMidi) Log("load: values after the blob " + string.Join(", ", Enumerable.Range(0, Slots).Where(k => bound[k]).Take(4).Select(k => $"{sname[k]}={mirror[k]}")));
                        }
                    }
                    finally { Busy = false; }
                }, 60000);
                lastGood = s.Copy();   // (what a reload after a crash starts from, until a later save or snapshot replaces it)
                Volatile.Write(ref snapped, Volatile.Read(ref changes));
                if (mapChanged) PushToEngine();
                else
                {
                    var p = slotParams;
                    if (p != null) for (int i = 0; i < Slots; i++) p[i]?.SetValue(1 << 16, Volatile.Read(ref mirror[i]));
                }
            }
            catch (Exception e) { Log("could not load the plug-in's state: " + e.Message); }
        }

        // --- Offline rendering ---------------------------------------------------------------------------

        bool offlineMode;

        void Dump(string where)
        {
            Log($"{where}: " + string.Join(", ", Enumerable.Range(0, Slots).Where(k => bound[k] && sname[k].StartsWith("Delay Time Left")).Take(2).Select(k => $"{sname[k]}: plug-in {ToRaw(k, PlugNative.np_param_get(plugin, slotId[k]))}, engine {Volatile.Read(ref mirror[k])}")));
        }

        // Activating, resetting or re-initialising may put a plug-in back to its own defaults while the engine still holds the
        // song's values (and the host believes it has sent them): send every value that differs. The caller holds the gate.
        void Resync(string why)
        {
            for (int i = 0; i < Slots; i++)
            {
                if (!bound[i] || Volatile.Read(ref pending[i]) >= 0) continue;
                int mine = Volatile.Read(ref mirror[i]);
                if (ToRaw(i, PlugNative.np_param_get(plugin, slotId[i])) == mine) continue;
                if (DebugMidi) Log($"{why}: {sname[i]} was reset in the plug-in: sending {mine} again");
                PlugNative.np_param_set(plugin, slotId[i], ToValue(i, mine));
                Volatile.Write(ref wroteAt[i], Environment.TickCount64);
            }
        }

        void Reactivate(bool offline)
        {
            if (plugin == IntPtr.Zero) return;
            lock (Gate)
            {
                var err = new byte[512];
                offlineMode = offline;
                if (DebugMidi) Dump("before deactivate");
                PlugNative.np_deactivate(plugin);
                if (DebugMidi) Dump("after deactivate");
                rate = HostRate();
                PlugNative.np_activate(plugin, rate, Chunk, offline ? 1 : 0, err, err.Length);
                if (DebugMidi) Dump("after activate");
                Refresh();
                Resync("activate");
            }
        }

        /// <summary>A render starts: the plug-in is told it's offline, and forgets what rang before.</summary>
        public void BeginRender()
        {
            if (Missing || plugin == IntPtr.Zero) return;
            try
            {
                PlugMain.Invoke(() =>
                {
                    Reactivate(true);
                    lock (Gate)
                    {
                        PlugNative.np_reset(plugin);
                        if (DebugMidi) Dump("after reset");
                        Resync("reset");
                    }
                }, 20000);
            }
            catch (Exception) { }
            ClearPlaying();
        }

        public void EndRender()
        {
            if (Missing || plugin == IntPtr.Zero) return;
            try { PlugMain.Invoke(() => Reactivate(false), 20000); } catch (Exception) { }
            ClearPlaying();
        }

        void ClearPlaying()
        {
            midiQueue.Clear();
            Array.Fill(trackKey, -1);
            Array.Fill(carryNote, -1);
            Array.Fill(pending, -1);
            quiet = 0;
            beatPos = 0;
            wasPlaying = false;
        }

        public int Latency => latency;

        // --- Mix (effects only): PlugMixStage keeps the dry input and blends it against the plug-in's output, delayed by the plug-in's latency ---
        readonly PlugMixStage mix;
        volatile int mixRaw = 1000;

        /// <summary>Mix, 0 … 1000 (an effect's dry/wet; 1000 is only the plug-in).</summary>
        public int MixRaw
        {
            get => mixRaw;
            set => mixRaw = Math.Clamp(value, 0, 1000);
        }

        // --- MIDI out --------------------------------------------------------------------------------------

        /// <summary>True when the plug-in is known to make notes (it played some, or a wire was made from it, or the person said so): the machine then shows a note-out port.</summary>
        public bool NotesOut
        {
            get => notesOut;
            set { notesOut = value; State.NotesOut = value; }
        }

        /// <summary>What a song saved before note wires named as the MIDI target: kept until the host takes it (once); it makes the plug-in a note sender.</summary>
        public string TakeLegacyTarget()
        {
            string t = midiTargetName;
            midiTargetName = "";
            State.MidiOut = "";
            if (string.IsNullOrEmpty(t)) return null;
            NotesOut = true;
            return t;
        }

        void SetLegacyTarget(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            midiTargetName = name;
            State.MidiOut = name;
        }

        /// <summary>Audio thread, from a render: the plug-in's note events of one chunk go down the note wires at their frame in the block.</summary>
        void EmitOut(int blockOffset, int count)
        {
            var em = emitter ??= host.Machine as INoteEmitter;
            for (int k = 0; k < count; k++)
            {
                var o = outEvents[k];
                NoteMessage m = default;
                m.Offset = blockOffset + (int)o.frame; m.Channel = (byte)(o.channel & 15);
                if (o.type == PlugNative.EvNoteOn) { m.Kind = NoteMessageKind.NoteOn; m.Data1 = (byte)(o.key & 127); m.Data2 = Math.Clamp((int)Math.Round(o.value * 127), 1, 127); }
                else if (o.type == PlugNative.EvNoteOff) { m.Kind = NoteMessageKind.NoteOff; m.Data1 = (byte)(o.key & 127); }
                else continue;
                if (!notesOut) NotesOut = true;
                em?.EmitNote(m);
            }
        }

        // --- Input events (any thread) ------------------------------------------------------------------

        void QueueMidi(in PlugNative.Event e)
        {
            midiQueue.Push(e, e.type == PlugNative.EvNoteOn);
        }

        /// <summary>Events a note wire carried this block (audio thread, just before Work): queued at their frame in the block.</summary>
        public void ReceiveNotes(ReadOnlySpan<NoteMessage> events)
        {
            for (int i = 0; i < events.Length; i++)
            {
                ref readonly var e = ref events[i];
                int ch = e.Channel & 15;
                switch (e.Kind)
                {
                    case NoteMessageKind.NoteOn: QueueMidi(new PlugNative.Event { frame = (uint)e.Offset, type = PlugNative.EvNoteOn, channel = ch, key = e.Data1 & 127, note_id = -1, value = Math.Max(1, e.Data2) / 127.0 }); break;
                    case NoteMessageKind.NoteOff: QueueMidi(new PlugNative.Event { frame = (uint)e.Offset, type = PlugNative.EvNoteOff, channel = ch, key = e.Data1 & 127, note_id = -1 }); break;
                    case NoteMessageKind.PitchBend: QueueMidi(new PlugNative.Event { frame = (uint)e.Offset, type = PlugNative.EvPitchBend, channel = ch, value = Math.Clamp((e.Data2 - 8192) / 8192.0, -1, 1) }); break;
                    case NoteMessageKind.Pressure: QueueMidi(new PlugNative.Event { frame = (uint)e.Offset, type = PlugNative.EvChannelPressure, channel = ch, value = Math.Clamp(e.Data2 / 127.0, 0, 1) }); break;
                    case NoteMessageKind.Controller: if (e.Data1 < 128) QueueMidi(new PlugNative.Event { frame = (uint)e.Offset, type = PlugNative.EvCc, channel = ch, key = e.Data1, value = Math.Clamp(e.Data2 / 127.0, 0, 1) }); break;
                }
            }
        }

        public void MidiNote(int channel, int value, int velocity)
        {
            int ch = (channel == 0 ? MidiChannel : channel) & 15;
            QueueMidi(new PlugNative.Event { type = velocity > 0 ? PlugNative.EvNoteOn : PlugNative.EvNoteOff, channel = ch, key = value & 127, note_id = -1, value = velocity / 127.0 });
        }

        public void MidiControlChange(int ctrl, int channel, int value)
        {
            channel = (channel == 0 ? MidiChannel : channel) & 15;
            if (ctrl == 0xE0) QueueMidi(new PlugNative.Event { type = PlugNative.EvPitchBend, channel = channel, value = Math.Clamp((value - 8192) / 8192.0, -1, 1) });
            else if (ctrl == 0xD0) QueueMidi(new PlugNative.Event { type = PlugNative.EvChannelPressure, channel = channel, value = Math.Clamp(value / 127.0, 0, 1) });
            else if (ctrl >= 0 && ctrl < 128) QueueMidi(new PlugNative.Event { type = PlugNative.EvCc, channel = channel, key = ctrl, value = Math.Clamp(value / 127.0, 0, 1) });
        }

        public void StopAll() => stopAll = true;

        // --- Track parameters (generator) ---------------------------------------------------------------

        public void SetNote(int track, int note) { if ((uint)track < MaxTracks) Volatile.Write(ref pendingNote[track], note); }
        public void SetVelocity(int track, int v) { if ((uint)track < MaxTracks) Volatile.Write(ref pendingVel[track], v); }
        public void SetDelay(int track, int d) { if ((uint)track < MaxTracks) Volatile.Write(ref pendingDelay[track], d); }
        public void SetParam(int track, int v) { if ((uint)track < MaxTracks) Volatile.Write(ref pendingParam[track], v); }
        public void SetValue(int track, int v) { if ((uint)track < MaxTracks) Volatile.Write(ref pendingValue[track], v); }

        // --- The audio block ---------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static bool HasSignal(Sample[] x, int n)
        {
            for (int i = 0; i < n; i++)
                if (x[i].L != 0 || x[i].R != 0) return true;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static void SortByFrame(PlugNative.Event[] e, int n)
        {
            for (int i = 1; i < n; i++)
            {
                var x = e[i];
                int j = i - 1;
                while (j >= 0 && e[j].frame > x.frame)
                {
                    e[j + 1] = e[j];
                    j--;
                }
                e[j + 1] = x;
            }
        }

        /// <summary>
        /// One block for the machine: <paramref name="input"/> is the main input (null for a generator), <paramref name="side"/> the
        /// sidechain (null when nothing is connected). Returns whether the output has sound (or may, within the tail).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public bool Render(Sample[] input, Sample[] side, Sample[] output, int n)
        {
            if (!Monitor.TryEnter(Gate))
            {
                // The plug-in's state is being saved: keep advancing the dry delay ring so Mix < 100% never discontinuities dry history.
                if (heldCount == n)
                {
                    if (effect)
                    {
                        if (input != null) mix.Skip(input, n);
                        else mix.Advance(n);
                    }
                    Array.Copy(held, output, n);
                    heldCount = 0;
                    return heldSound;
                }
                Array.Clear(output, 0, n);
                if (effect)
                {
                    if (input != null)
                    {
                        mix.Keep(input, n);
                        mix.Apply(output, n, Volatile.Read(ref latency), mixRaw, Math.Max(1, Volatile.Read(ref rate)));
                        return mixRaw < 1000;
                    }
                    mix.Advance(n);
                }
                return false;
            }
            try
            {
                if (Crashed)
                {
                    if (effect)
                    {
                        if (input != null) mix.Skip(input, n);
                        else mix.Advance(n);
                    }
                    Array.Clear(output, 0, n);   // a sandbox that ended: the slot is silent, the song plays on
                    return false;
                }
                if (plugin == IntPtr.Zero || Missing)
                {
                    if (effect && input != null) mix.Skip(input, n);
                    if (effect && input != null && !ReferenceEquals(input, output)) Array.Copy(input, output, n);
                    else if (!effect) Array.Clear(output, 0, n);
                    return effect && input != null;
                }
                Volatile.Write(ref lastRender, Environment.TickCount64);
                if (effect && input != null) mix.Keep(input, n);
                var master = host.MasterInfo;
                int ne = 0;
                bool playing = false;
                IBuzz buzz = null;
                try { buzz = host.Machine?.Graph?.Buzz; playing = buzz?.Playing == true; } catch (Exception) { }
                double bpm = master.BeatsPerMin > 0 ? master.BeatsPerMin : 120;
                int samplesPerTick = master.SamplesPerTick > 0 ? master.SamplesPerTick : 5000;
                int ticksPerBeat = master.TicksPerBeat > 0 ? master.TicksPerBeat : 4;
                int hostRate = master.SamplesPerSec;
                RequestReactivate(hostRate);
                double samplesPerBeat = master.SamplesPerTick > 0 && master.TicksPerBeat > 0
                    ? (double)samplesPerTick * ticksPerBeat
                    : 60.0 * Math.Max(1, rate) / bpm;

                if (stopAll)
                {
                    stopAll = false;
                    events[ne++] = new PlugNative.Event { type = PlugNative.EvAllNotesOff };
                    Array.Fill(trackKey, -1);
                    Array.Fill(carryNote, -1);
                }
                if (wasPlaying && !playing) events[ne++] = new PlugNative.Event { type = PlugNative.EvAllNotesOff };
                if (!playing) beatPos = 0;
                else if (buzz?.Song != null && master.SamplesPerTick > 0 && master.TicksPerBeat > 0)
                    beatPos = (buzz.Song.PlayPosition + (double)master.PosInTick / samplesPerTick) / ticksPerBeat;
                wasPlaying = playing;

                int ch = MidiChannel;
                for (int t = 0; t < MaxTracks; t++)
                {
                    int note = Interlocked.Exchange(ref pendingNote[t], -1);
                    int vel = Interlocked.Exchange(ref pendingVel[t], -1);
                    int delay = Interlocked.Exchange(ref pendingDelay[t], -1);
                    int pslot = Interlocked.Exchange(ref pendingParam[t], -1);
                    int pval = Interlocked.Exchange(ref pendingValue[t], -1);
                    if (pslot > 0 && pval >= 0 && playing && pslot <= Slots && bound[pslot - 1] && ne < events.Length - 1)
                        events[ne++] = new PlugNative.Event { type = PlugNative.EvParam, param_id = slotId[pslot - 1], value = ToValue(pslot - 1, pval) };
                    int frame = 0;
                    if (note >= 0)
                    {
                        if (delay > 0) frame = (int)((long)delay * samplesPerTick / 128);
                        carryNote[t] = note;
                        carryVel[t] = vel;
                        carryFrames[t] = frame;
                    }
                    if (carryNote[t] < 0) continue;
                    if (carryFrames[t] >= n)
                    {
                        carryFrames[t] -= n;
                        continue;
                    }
                    int f = carryFrames[t];
                    int nt = carryNote[t];
                    int nv = carryVel[t];
                    carryNote[t] = -1;
                    if (ne >= events.Length - 2) continue;
                    if (trackKey[t] >= 0)
                    {
                        events[ne++] = new PlugNative.Event { frame = (uint)f, type = PlugNative.EvNoteOff, channel = ch, key = trackKey[t], note_id = -1 };
                        trackKey[t] = -1;
                    }
                    if (nt == Note.Off) continue;
                    int semi = (nt & 15) - 1, key = (nt >> 4) * 12 + semi;
                    if (semi < 0 || semi > 11 || key < 0 || key > 127) continue;
                    events[ne++] = new PlugNative.Event { frame = (uint)f, type = PlugNative.EvNoteOn, channel = ch, key = key, note_id = -1, value = (nv > 0 ? nv : 100) / 127.0 };
                    trackKey[t] = key;
                }
                midiQueue.DrainTo(events, ref ne, events.Length - 1);
                for (int i = 0; i < Slots && ne < events.Length - 1; i++)
                {
                    int v = Interlocked.Exchange(ref pending[i], -1);
                    if (v >= 0)
                    {
                        Volatile.Write(ref wroteAt[i], Environment.TickCount64);   // the plug-in takes it in this block: the pump waits for it to show
                        Volatile.Write(ref toController[i], 0);   // and it tells its own controller of it: a copy sent by the pump would arrive blocks late (in a sandbox, after newer values) and put an old value back
                    }
                    if (v >= 0 && bound[i]) events[ne++] = new PlugNative.Event { type = PlugNative.EvParam, param_id = slotId[i], value = ToValue(i, v) };
                }
                SortByFrame(events, ne);

                bool inputActive = (input != null && HasSignal(input, n)) || (side != null && HasSignal(side, n));
                int limit = tailFrames + latency + 4096;
                if (ne > 0 || inputActive) quiet = 0;
                else if (effect && !EditorOpen && !playing && quiet > limit)
                {
                    Array.Clear(output, 0, n);
                    mix?.Advance(n);
                    return false;
                }

                bool any = false;
                int ei = 0;
                for (int off = 0; off < n; off += Chunk)
                {
                    int c = Math.Min(Chunk, n - off);
                    int ck = 0;
                    while (ei < ne && events[ei].frame < (uint)(off + c) && ck < chunkEvents.Length)
                    {
                        var e = events[ei++];
                        e.frame = e.frame >= (uint)off ? e.frame - (uint)off : 0;
                        chunkEvents[ck++] = e;
                    }
                    bool haveIn = input != null;
                    bool haveSide = side != null && auxIn > 0;
                    if (haveIn)
                        for (int i = 0; i < c; i++)
                        {
                            inL[i] = input[off + i].L * (1f / 32768f);
                            inR[i] = input[off + i].R * (1f / 32768f);
                        }
                    if (haveSide)
                        for (int i = 0; i < c; i++)
                        {
                            auxL[i] = side[off + i].L * (1f / 32768f);
                            auxR[i] = side[off + i].R * (1f / 32768f);
                        }
                    int rc = PlugNative.Process(plugin, haveIn ? inL : null, haveIn ? inR : null, haveSide ? auxL : null, haveSide ? auxR : null, outL, outR, c,
                                                chunkEvents, ck, outEvents, outEvents.Length, out int outCount, bpm, playing ? 1 : 0, playing ? beatPos : -1);
                    if (rc < 0)
                    {
                        for (int i = 0; i < c; i++) output[off + i] = default;
                    }
                    else
                    {
                        for (int i = 0; i < c; i++)
                        {
                            float l = outL[i] * 32768f, r = outR[i] * 32768f;
                            if (!float.IsFinite(l)) l = 0;   // a NaN or Inf from the plug-in would stay in every Neo effect's state after it
                            if (!float.IsFinite(r)) r = 0;
                            output[off + i].L = l;
                            output[off + i].R = r;
                            if (l != 0 || r != 0) any = true;
                        }
                        if (outCount > 0 && DebugMidi) Console.Error.WriteLine($"[neoplug] {outCount} events out");
                        if (outCount > 0) EmitOut(off, outCount);
                    }
                    if (playing) beatPos += c / samplesPerBeat;
                }
                if (effect && input != null) mix.Apply(output, n, latency, mixRaw, rate);
                if (any) quiet = 0;
                else if (quiet <= limit) quiet += n;
                bool sound = any || quiet <= limit;
                if (n <= held.Length)
                {
                    Array.Copy(output, held, n);
                    heldCount = n;
                    heldSound = sound;
                }
                return sound;
            }
            finally
            {
                Monitor.Exit(Gate);
            }
        }
    }
}
