#nullable disable
// Neo machines' Buzz glue (docs/specs/machines.md §3), linked as source into each machine.
// Deliberately does not implement IBuzzMachine: ReBuzz takes the first type in the assembly that
// does as the machine, so only the machine class itself may.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;

namespace NeoBuzz.Machine
{
    public abstract class NeoMachineBase : IVersionedMachine, IRenamedParameters, INoteMapProvider
    {
        protected readonly IBuzzMachineHost host;
        bool wasPlaying;

        internal NeoMachineBase(IBuzzMachineHost host, ParamDef[] table)
        {
            this.host = host;
            Values = new ParamValues(table);
        }

        /// <summary>Raw parameter values as ReBuzz sets them (generated properties write here).</summary>
        internal ParamValues Values { get; }

        /// <summary>The machine's parameter table.</summary>
        internal ParamDef[] Table => Values.Table;

        /// <summary>Sample rate from the host (44100 until the host says otherwise).</summary>
        protected int SampleRate
        {
            get
            {
                int sr = host?.MasterInfo?.SamplesPerSec ?? 0;
                return sr > 0 ? sr : 44100;
            }
        }

        /// <summary>Tempo from the host, for tempo-synced rates.</summary>
        protected double BeatsPerMinute
        {
            get
            {
                int bpm = host?.MasterInfo?.BeatsPerMin ?? 0;
                return bpm > 0 ? bpm : 120;
            }
        }

        // ---------------------------------------------------------------- versioned state (docs/specs/machines.md §3.4)

        StateMigrations chain;

        /// <summary>
        /// The machine's migrations (null: version 0, its table is the layout every song has). Override with a static chain once the table changes;
        /// it is read on the UI/loader thread only.
        /// </summary>
        internal virtual StateMigrations Migrations => null;

        StateMigrations Chain => chain ??= Migrations ?? new StateMigrations(Table);

        /// <summary>The version of the layout and data this build saves (see <see cref="IVersionedMachine"/>).</summary>
        public int StateVersion => Chain.Current;

        /// <summary>Each global parameter's stable key (its Params.def id), in index order.</summary>
        public IReadOnlyList<string> ParameterKeys => Chain.Keys;

        public int[] MigrateGlobals(int fromVersion, int[] saved)
        {
            try { return Chain.MigrateGlobals(fromVersion, saved ?? Array.Empty<int>()); }
            catch { return null; }
        }

        public IReadOnlyDictionary<string, int> MigrateKeyed(int fromVersion, IReadOnlyDictionary<string, int> saved)
        {
            try { return Chain.Migrate(fromVersion, saved); }
            catch { return null; }
        }

        public byte[] MigrateData(int fromVersion, byte[] data)
        {
            try { return Chain.MigrateData(fromVersion, data); }
            catch { return null; }
        }

        public int MapParameterIndex(int fromVersion, int savedIndex)
        {
            try { return Chain.MapIndex(fromVersion, savedIndex); }
            catch { return -1; }
        }

        // ---------------------------------------------------------------- note map (docs/specs/daw-modes.md §8.9, NM1)

        readonly object noteMapGate = new();
        int noteMapVersion, noteMapSignature = int.MinValue;

        /// <summary>
        /// A Neo machine that plays sounds on notes says which keys do by overriding this: the playable keys now, each with its short name
        /// (and a group or colour if it has them), for a MIDI channel (0 to 15, or -1 for any). Null: no map (a machine whose manifest declares
        /// a fixed <c>note_map</c> needs no code). Called on the UI thread; read the machine's values, never take a lock the audio thread holds.
        /// </summary>
        internal virtual IReadOnlyList<NoteMapEntry> BuildNoteMap(int channel) => null;

        /// <summary>
        /// A number that changes whenever <see cref="BuildNoteMap"/> would answer differently. The default builds the map and hashes it;
        /// a machine whose map follows a few values can override it with a cheaper hash of those (<see cref="NoteMapHash"/>).
        /// </summary>
        internal virtual int NoteMapSignature() => NoteMapHash.Of(BuildNoteMap(-1));

        /// <summary>The machine tells the host its map changed (the host polls <see cref="NoteMapVersion"/> too, so this is optional).</summary>
        protected void RaiseNoteMapChanged() => NoteMapChanged?.Invoke();

        public event Action NoteMapChanged;

        public int NoteMapVersion
        {
            get
            {
                int signature;
                try { signature = NoteMapSignature(); }
                catch (Exception) { signature = noteMapSignature; }
                lock (noteMapGate)
                {
                    if (signature != noteMapSignature)
                    {
                        noteMapSignature = signature;
                        noteMapVersion++;
                    }
                    return noteMapVersion;
                }
            }
        }

        public IReadOnlyList<NoteMapEntry> ReadNoteMap(int channel)
        {
            try { return BuildNoteMap(channel); }
            catch (Exception) { return null; }
        }

        IReadOnlyDictionary<string, string> formerNames;

        /// <summary>The global parameters' former names (Params.def `was`) → their keys, for user presets saved before presets stored ids.</summary>
        public IReadOnlyDictionary<string, string> FormerParameterNames
        {
            get
            {
                if (formerNames != null) return formerNames;
                var d = new Dictionary<string, string>();
                foreach (var def in Table)
                    foreach (var name in def.FormerNames)
                        d[name] = def.Id;
                return formerNames = d;
            }
        }

        /// <summary>ReBuzz asks for the text of a value: ours for global parameters, its own otherwise.</summary>
        public string DescribeValue(IParameter parameter, int value)
        {
            try
            {
                if (parameter?.Group == null || parameter.Group.Type != ParameterGroupType.Global) return null;
                int i = parameter.IndexInGroup;
                return i >= 0 && i < Table.Length ? Table[i].Describe(value) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Whether the transport just stopped (polled once per block): ReBuzz pauses patterns
        /// without note-offs, so synths release their notes on this edge.
        /// </summary>
        protected bool TransportStopped()
        {
            bool playing;
            try
            {
                playing = host?.Machine?.Graph?.Buzz?.Playing ?? false;
            }
            catch
            {
                playing = wasPlaying;
            }
            bool stopped = wasPlaying && !playing;
            wasPlaying = playing;
            if (stopped) stoppedAt = Environment.TickCount64;
            return stopped;
        }

        long stoppedAt = long.MinValue / 2;

        /// <summary>The transport as a new machine has it (see NeoSynthBase.ResetForRender).</summary>
        protected void ResetTransport()
        {
            wasPlaying = false;
            stoppedAt = long.MinValue / 2;
        }

        /// <summary>The transport has been stopped for a while (as of the last <see cref="TransportStopped"/> poll).</summary>
        protected bool StoppedForAWhile => !wasPlaying && Environment.TickCount64 - stoppedAt > 400;

        /// <summary>Buzz samples (±32768) to two float channels (±1); a sample that is NaN or infinite becomes 0.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        protected static void Split(Sample[] input, float[] left, float[] right, int n) =>
            Split(input, 0, left, right, n);

        /// <summary>Buzz samples (±32768) starting at <paramref name="offset"/> to two float channels (±1); NaN or infinite becomes 0.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        protected static void Split(Sample[] input, int offset, float[] left, float[] right, int n)
        {
            const float InvBuzzScale = 1f / DspMath.BuzzScale;
            ReadOnlySpan<float> flat = MemoryMarshal.Cast<Sample, float>(input.AsSpan(offset, n));
            int i = 0;
            if (Vector128.IsHardwareAccelerated && n >= 4)
            {
                ref float srcRef = ref MemoryMarshal.GetReference(flat);
                ref float lRef = ref MemoryMarshal.GetArrayDataReference(left);
                ref float rRef = ref MemoryMarshal.GetArrayDataReference(right);
                var scale = Vector128.Create(InvBuzzScale);
                var expMask = Vector128.Create(0x7F800000u);
                for (; i + 4 <= n; i += 4)
                {
                    nuint si = (nuint)(2 * i), di = (nuint)i;
                    var v0 = Vector128.LoadUnsafe(ref srcRef, si) * scale;
                    var v1 = Vector128.LoadUnsafe(ref srcRef, si + 4) * scale;
                    v0 &= Vector128.LessThan(v0.AsUInt32() & expMask, expMask).AsSingle();
                    v1 &= Vector128.LessThan(v1.AsUInt32() & expMask, expMask).AsSingle();
                    var p0 = Vector128.Shuffle(v0, Vector128.Create(0, 2, 1, 3)).AsUInt64();
                    var p1 = Vector128.Shuffle(v1, Vector128.Create(0, 2, 1, 3)).AsUInt64();
                    var vl = Vector128.Create(p0.GetElement(0), p1.GetElement(0)).AsSingle();
                    var vr = Vector128.Create(p0.GetElement(1), p1.GetElement(1)).AsSingle();
                    vl.StoreUnsafe(ref lRef, di);
                    vr.StoreUnsafe(ref rRef, di);
                }
            }
            for (; i < n; i++)
            {
                float l = flat[2 * i] * InvBuzzScale, r = flat[2 * i + 1] * InvBuzzScale;
                // A NaN or Inf from the machine before would stay in this one's filters, delay lines and detectors until the song is reloaded.
                left[i] = float.IsFinite(l) ? l : 0f;
                right[i] = float.IsFinite(r) ? r : 0f;
            }
        }

        /// <summary>Two float channels to Buzz samples; whether anything is louder than −120 dB.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        protected static bool Join(float[] left, float[] right, Sample[] output, int n) =>
            Join(left, right, output, 0, n);

        /// <summary>Two float channels to Buzz samples starting at <paramref name="offset"/>; whether anything is louder than −120 dB.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        protected static bool Join(float[] left, float[] right, Sample[] output, int offset, int n)
        {
            const float s = DspMath.BuzzScale;
            Span<float> flat = MemoryMarshal.Cast<Sample, float>(output.AsSpan(offset, n));
            bool sound = false;
            int i = 0;
            if (Vector128.IsHardwareAccelerated && n >= 4)
            {
                ref float lRef = ref MemoryMarshal.GetArrayDataReference(left);
                ref float rRef = ref MemoryMarshal.GetArrayDataReference(right);
                ref float dstRef = ref MemoryMarshal.GetReference(flat);
                var scale = Vector128.Create(s);
                var expMask = Vector128.Create(0x7F800000u);
                var thr = Vector128.Create(1e-6f);
                Vector128<float> loud = default;
                for (; i + 4 <= n; i += 4)
                {
                    nuint si = (nuint)i, di = (nuint)(2 * i);
                    var vl = Vector128.LoadUnsafe(ref lRef, si);
                    var vr = Vector128.LoadUnsafe(ref rRef, si);
                    vl &= Vector128.LessThan(vl.AsUInt32() & expMask, expMask).AsSingle();
                    vr &= Vector128.LessThan(vr.AsUInt32() & expMask, expMask).AsSingle();
                    loud |= Vector128.GreaterThan(Vector128.Abs(vl), thr) | Vector128.GreaterThan(Vector128.Abs(vr), thr);
                    vl *= scale;
                    vr *= scale;
                    var ul = vl.AsUInt64();
                    var ur = vr.AsUInt64();
                    var lo = Vector128.Create(ul.GetElement(0), ur.GetElement(0)).AsSingle();
                    var hi = Vector128.Create(ul.GetElement(1), ur.GetElement(1)).AsSingle();
                    Vector128.Shuffle(lo, Vector128.Create(0, 2, 1, 3)).StoreUnsafe(ref dstRef, di);
                    Vector128.Shuffle(hi, Vector128.Create(0, 2, 1, 3)).StoreUnsafe(ref dstRef, di + 4);
                }
                if (loud != Vector128<float>.Zero) sound = true;
            }
            for (; i < n; i++)
            {
                float l = left[i], r = right[i];
                if (!float.IsFinite(l)) l = 0;
                if (!float.IsFinite(r)) r = 0;
                flat[2 * i] = l * s;
                flat[2 * i + 1] = r * s;
                if (!sound && (MathF.Abs(l) > 1e-6f || MathF.Abs(r) > 1e-6f)) sound = true;
            }
            return sound;
        }

        /// <summary>Whether a Buzz buffer holds anything louder than −120 dB.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        protected static bool HasSignal(Sample[] x, int n)
        {
            ReadOnlySpan<float> flat = MemoryMarshal.Cast<Sample, float>(x.AsSpan(0, n));
            int total = flat.Length, k = 0;
            if (Vector128.IsHardwareAccelerated && total >= 4)
            {
                ref float rf = ref MemoryMarshal.GetReference(flat);
                var thr = Vector128.Create(0.03f);
                for (; k + 4 <= total; k += 4)
                {
                    var v = Vector128.Abs(Vector128.LoadUnsafe(ref rf, (nuint)k));
                    if (Vector128.GreaterThanAny(v, thr)) return true;
                }
            }
            for (; k < total; k++)
                if (MathF.Abs(flat[k]) > 0.03f) return true;
            return false;
        }
    }
}

namespace NeoBuzz.Machine
{
    /// <summary>A hash of a note map (FNV-1a over the keys, names, groups and colours), for <see cref="NeoMachineBase.NoteMapSignature"/>.</summary>
    internal static class NoteMapHash
    {
        public const int Seed = unchecked((int)2166136261);

        public static int Add(int h, int v) => unchecked((h ^ v) * 16777619);

        public static int Add(int h, string s)
        {
            if (s == null) return Add(h, -1);
            foreach (char c in s) h = Add(h, c);
            return Add(h, s.Length);
        }

        public static int Of(IReadOnlyList<NoteMapEntry> entries)
        {
            if (entries == null) return 0;
            int h = Seed;
            foreach (var e in entries)
            {
                h = Add(h, e.Key);
                h = Add(h, e.Name);
                h = Add(h, e.Group);
                h = Add(h, (int)e.Color);
            }
            return Add(h, entries.Count);
        }
    }
}
