// The effects and instruments whose engine needs more than a table, a tempo and a block (docs/specs/plugin-export.md §3 "adapter"): notes into an effect,
// the song position every block, several outputs, audio into an instrument, or data besides the parameters. Each does what the machine's own Work does.
using System;
using System.Threading;
using NeoBuzz.Dsp;

namespace NeoExport
{
    /// <summary>Neo Scope and Neo Analyzer: the audio passes bit for bit. The picture is drawn by the editor's own copy of the machine, from the tap.</summary>
    internal abstract class PassAdapter : ExportEngine
    {
        public override int MaxBlock => 256;
        public override int Latency => 0;
        public override void Create(ParamValues values) { }
        public override void SetSampleRate(float sr) { }
        public override void Reset() { }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) => true;
    }
    internal sealed class ScopeAdapter : PassAdapter { public override ParamDef[] Table => NeoBuzz.Scope.Params.Table; }
    internal sealed class AnalyzerAdapter : PassAdapter { public override ParamDef[] Table => NeoBuzz.Analyzer.Params.Table; }

    internal sealed class ChopAdapter : ExportEngine
    {
        NeoBuzz.Chop.ChopEngine e;
        public override ParamDef[] Table => NeoBuzz.Chop.Params.Table;
        public override int MaxBlock => NeoBuzz.Chop.ChopEngine.MaxBlock;
        public override int Latency => NeoBuzz.Chop.ChopEngine.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Chop.ChopEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.Reset();
        public override void SetClock(in SongClock c) => e.SetTransport(c.Playing, c.Beat, c.SamplesPerBeat);
        public override void NoteOn(int key, int note, float velocity) => e.QueueNote(0, true, note);
        public override void NoteOff(int key) => e.QueueNote(0, false, key - 1000);
        public override void AllNotesOff(bool hard) => e.ClearNotes();
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) { e.Process(l, r, n); return true; }
    }

    internal sealed class ShiftAdapter : ExportEngine
    {
        NeoBuzz.Shift.ShiftEngine e;
        public override ParamDef[] Table => NeoBuzz.Shift.Params.Table;
        public override int MaxBlock => NeoBuzz.Shift.ShiftEngine.MaxBlock;
        public override int Latency => e.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Shift.ShiftEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.Reset();
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(note);
        public override void NoteOff(int key) => e.NoteOff(key - 1000);
        public override void AllNotesOff(bool hard) => e.ClearNotes();
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) { e.Process(l, r, n); return true; }
    }

    internal sealed class PrismAdapter : ExportEngine
    {
        NeoBuzz.Prism.PrismEngine e;
        public override ParamDef[] Table => NeoBuzz.Prism.Params.Table;
        public override int MaxBlock => NeoBuzz.Prism.PrismEngine.MaxBlock;
        public override int Latency => e.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Prism.PrismEngine(values);
        public override void SetSampleRate(float sr) { e.SetSampleRate(sr); e.BuildAll(); }
        public override void Reset() => e.Reset();
        public override void SetClock(in SongClock c) => e.SetTransport(c.Playing, c.Beat, c.SamplesPerBeat);
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(note);
        public override void NoteOff(int key) => e.NoteOff(key - 1000);
        public override void AllNotesOff(bool hard) => e.ClearNotes();
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) { e.Process(l, r, n); return true; }
    }

    internal sealed class HarmonyAdapter : ExportEngine
    {
        NeoBuzz.Harmony.HarmonyEngine e;
        public override ParamDef[] Table => NeoBuzz.Harmony.Params.Table;
        public override int MaxBlock => NeoBuzz.Harmony.HarmonyEngine.MaxBlock;
        public override int Latency => e.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Harmony.HarmonyEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.Reset();
        public override bool TakesMidi => true;
        public override void Midi(NoteKind kind, int channel, int d1, int d2)
        {
            if (kind == NoteKind.On) e.MidiNote(channel, d1, Math.Max(1, d2));
            else if (kind == NoteKind.Off) e.MidiNote(channel, d1, 0);
            else if (kind == NoteKind.Controller && d1 == 64) e.Sustain(channel, d2);
            else if (kind == NoteKind.Controller && (d1 == 120 || d1 == 123)) e.AllNotesOff();
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) { e.Process(l, r, n); return true; }
    }

    internal sealed class TuneAdapter : ExportEngine
    {
        NeoBuzz.Tune.TuneEngine e;
        int write = int.MaxValue;
        double natural;
        public override ParamDef[] Table => NeoBuzz.Tune.Params.Table;
        public override int MaxBlock => NeoBuzz.Tune.TuneEngine.MaxBlock;
        public override int Latency => e.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Tune.TuneEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.Reset();
        public override bool TakesMidi => true;
        public override void Midi(NoteKind kind, int channel, int d1, int d2)
        {
            if (kind == NoteKind.On) e.MidiNote(d1, Math.Max(1, d2));
            else if (kind == NoteKind.Off) e.MidiNote(d1, 0);
            else if (kind == NoteKind.Controller && (d1 == 120 || d1 == 123)) e.AllNotesOff();
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            e.Process(l, r, n);
            if (e.TakeNaturalWrite(out double nat)) { natural = nat; write = 0; }
            return true;
        }

        /// <summary>Natural was moved alone: the engine already plays its six fine controls' new values; the knobs are made to show them.</summary>
        public override bool TakeParam(out int index, out int raw)
        {
            index = raw = 0;
            if (write >= NeoBuzz.Tune.TuneNatural.Controls.Length) return false;
            index = NeoBuzz.Tune.TuneNatural.Controls[write];
            raw = Table[index].Raw(NeoBuzz.Tune.TuneNatural.Value(write, natural));
            write++;
            return true;
        }
    }

    internal sealed class VocoderAdapter : ExportEngine
    {
        NeoBuzz.Vocoder.VocoderEngine e;
        bool carrierSeen;
        public override ParamDef[] Table => NeoBuzz.Vocoder.Params.Table;
        public override int MaxBlock => NeoBuzz.Vocoder.VocoderEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) => e = new NeoBuzz.Vocoder.VocoderEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() { e.Reset(); carrierSeen = false; }
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            for (int i = 0; kl != null && i < n && !carrierSeen; i++) carrierSeen = Math.Abs(kl[i]) > 9.2e-7f || Math.Abs(kr[i]) > 9.2e-7f;
            e.SidechainWired = carrierSeen;
            e.Process(l, r, kl, kr, n);
            return true;
        }
    }

    internal sealed class SplitAdapter : ExportEngine
    {
        NeoBuzz.Split.SplitEngine e;
        public override ParamDef[] Table => NeoBuzz.Split.Params.Table;
        public override int MaxBlock => NeoBuzz.Split.SplitEngine.MaxBlock;
        public override int Latency => e.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Split.SplitEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.Reset();
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            e.Poll();
            e.Process(l, r, n);
            Array.Copy(e.OutL[0], l, n); Array.Copy(e.OutR[0], r, n);
            return true;
        }
        public override void ExtraOutput(int o, out float[] l, out float[] r) { l = e.OutL[o]; r = e.OutR[o]; }
    }

    /// <summary>An effect that rests once its tail has been heard and starts clean at the next input (Neo Amp, Neo Space).</summary>
    internal abstract class RestingAdapter : ExportEngine
    {
        protected bool rated;      // the host's sample rate is known: a response asked for before that would be built for the wrong one, and play first
        long silent;
        protected abstract int Tail { get; }
        protected abstract void Rested();
        protected abstract void Run(float[] l, float[] r, int n);
        protected virtual bool Awake => false;
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            bool input = false;
            for (int i = 0; i < n && !input; i++) input = Math.Abs(l[i]) > 9.2e-7f || Math.Abs(r[i]) > 9.2e-7f;
            if (input) silent = 0;
            else
            {
                silent += n;
                if (silent > Tail && !Awake) { if (silent - n <= Tail) Rested(); return false; }
            }
            Run(l, r, n);
            return true;
        }
    }

    internal sealed class AmpAdapter : RestingAdapter
    {
        NeoBuzz.Amp.AmpEngine e; ParamValues v;
        readonly AmpWaveBank waves = new AmpWaveBank();
        public override ParamDef[] Table => NeoBuzz.Amp.Params.Table;
        public override int MaxBlock => NeoBuzz.Amp.AmpEngine.MaxBlock;
        public override int Latency => NeoBuzz.Amp.AmpEngine.Latency;
        public override void Create(ParamValues values) { v = values; e = new NeoBuzz.Amp.AmpEngine(values, waves); }
        public override void SetSampleRate(float sr) { e.SetSampleRate(sr); rated = true; }
        public override void Reset() => e.Reset();
        public override void Prepare() { if (rated) e.Poll(); }
        public override bool Preparing => e.Pending;
        public override void SetData(PluginData data) => waves.Set(data);
        protected override int Tail => e.TailSamples;
        protected override void Rested() => e.Skipped();
        protected override bool Awake => v.On(NeoBuzz.Amp.P.Tuner);
        protected override void Run(float[] l, float[] r, int n) => e.Process(l, r, n);

        sealed class AmpWaveBank : NeoBuzz.Amp.IAmpWaves
        {
            NeoBuzz.Amp.AmpClip[] clips = new NeoBuzz.Amp.AmpClip[PluginWave.Slots + 1];
            int version;
            public void Set(PluginData d)
            {
                var a = new NeoBuzz.Amp.AmpClip[PluginWave.Slots + 1];
                Waves.Each(d, (slot, w) => { int k = (int)Math.Min(w.Left.Length, (long)(NeoBuzz.Amp.AmpCabs.MaxWaveSeconds * w.Rate) + 64); a[slot] = new NeoBuzz.Amp.AmpClip(w.Name, w.Left[..k], w.Right?[..k], w.Rate, ++version); });
                Volatile.Write(ref clips, a);
            }
            public NeoBuzz.Amp.AmpClip Get(int slot) => (uint)slot <= PluginWave.Slots ? Volatile.Read(ref clips)[slot] : null;
            public NeoBuzz.Amp.AmpWaveState State(int slot) => Get(slot) != null ? NeoBuzz.Amp.AmpWaveState.Ready : NeoBuzz.Amp.AmpWaveState.Missing;
            public void Want(int slot) { }
            public void WantSecond(int slot) { }
        }
    }

    internal sealed class SpaceAdapter : RestingAdapter
    {
        NeoBuzz.Space.SpaceEngine e;
        readonly SpaceWaveBank waves = new SpaceWaveBank();
        public override ParamDef[] Table => NeoBuzz.Space.Params.Table;
        public override int MaxBlock => NeoBuzz.Space.SpaceEngine.MaxBlock;
        public override int Latency => NeoBuzz.Space.SpaceEngine.Latency;
        public override void Create(ParamValues values) => e = new NeoBuzz.Space.SpaceEngine(values, waves);
        public override void SetSampleRate(float sr) { e.SetSampleRate(sr); rated = true; }
        public override void Reset() => e.Reset();
        public override void Prepare() { if (rated) e.Poll(); }
        public override bool Preparing => e.Pending;
        public override void SetTransport(double tempo, bool playing, double beats, double rate) => e.Tempo = tempo;
        public override void SetData(PluginData data) => waves.Set(data);
        protected override int Tail => e.TailSamples;
        protected override void Rested() => e.Skipped();
        protected override void Run(float[] l, float[] r, int n) => e.Process(l, r, n);

        sealed class SpaceWaveBank : NeoBuzz.Space.ISpaceWaves
        {
            NeoBuzz.Space.SpaceClip[] clips = new NeoBuzz.Space.SpaceClip[PluginWave.Slots + 1];
            int version;
            public void Set(PluginData d)
            {
                var a = new NeoBuzz.Space.SpaceClip[PluginWave.Slots + 1];
                Waves.Each(d, (slot, w) => { int k = (int)Math.Min(w.Left.Length, (long)(NeoBuzz.Space.SpaceRooms.MaxSeconds * w.Rate) + 64); a[slot] = new NeoBuzz.Space.SpaceClip(w.Name, w.Left[..k], w.Right?[..k], w.Rate, ++version); });
                Volatile.Write(ref clips, a);
            }
            public NeoBuzz.Space.SpaceClip Get(int slot) => (uint)slot <= PluginWave.Slots ? Volatile.Read(ref clips)[slot] : null;
            public NeoBuzz.Space.SpaceWaveState State(int slot) => Get(slot) != null ? NeoBuzz.Space.SpaceWaveState.Ready : NeoBuzz.Space.SpaceWaveState.Missing;
            public void Want(int slot) { }
        }
    }

    /// <summary>Neo Looper: the loop is the engine's, so the engine outlives a restart of the host's audio, and the state saves what it holds.</summary>
    internal sealed class LooperAdapter : ExportEngine
    {
        NeoBuzz.Looper.LooperEngine e, next, old;
        ParamValues v;
        float rate = 48000;
        int savedRevision = -1;
        bool arm = true;
        NeoBuzz.Looper.LooperSaved saved;
        public override ParamDef[] Table => NeoBuzz.Looper.Params.Table;
        public override int MaxBlock => NeoBuzz.Looper.LooperEngine.MaxBlock;
        public override int Latency => NeoBuzz.Looper.LooperEngine.Latency;
        public override bool Outlives => true;
        public override void Create(ParamValues values) { v = values; e = Make(); }
        NeoBuzz.Looper.LooperEngine Make() { var x = new NeoBuzz.Looper.LooperEngine(v); x.SetSampleRate(rate); x.StartWorker(); return x; }
        public override void SetSampleRate(float sr) { if (sr == rate) return; rate = sr; e.SetSampleRate(sr); }
        /// <summary>
        /// The recording memory is made here, on the host's main thread. The engine's worker makes it when a recording starts, which is in time while the
        /// song plays, but not in a host's faster-than-real-time export: the take would be lost.
        /// </summary>
        public override void Prepare() { if (e.State == NeoBuzz.Looper.LooperState.Empty) e.ApplyLimitsNow(); }
        public override void Reset() { }                 // a host resets its plug-ins when the song stops: the loop stays
        public override void SetClock(in SongClock c) => e.SetTransport(c.Playing, c.Beat, c.SamplesPerBeat, c.BeatsPerBar);
        /// <summary>The trigger values a state holds are the resting state: they press nothing.</summary>
        public override void StateApplied() => Volatile.Write(ref arm, true);
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            if (Volatile.Read(ref next) != null) { Volatile.Write(ref old, e); e = Interlocked.Exchange(ref next, null); arm = true; }
            if (arm) { arm = false; e.ArmTriggers(); }
            e.Process(l, r, n);
            return true;
        }

        /// <summary>A saved loop goes into a new engine here, on the main thread; the audio thread takes it whole at its next block.</summary>
        public override void SetData(PluginData data)
        {
            Interlocked.Exchange(ref old, null)?.Dispose();
            var x = Make();
            var t = (data?.Text("loop") ?? "").Split('\n');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (t.Length == 5 && data["loop.audio"] is { } audio)
                try
                {
                    var s = new NeoBuzz.Looper.LooperSaved { Version = int.Parse(t[0], inv), Rate = int.Parse(t[1], inv), Frames = int.Parse(t[2], inv), LoopBeats = double.Parse(t[3], inv), Hash = t[4], Data = Convert.ToBase64String(audio) };
                    if (NeoBuzz.Looper.LooperCodec.TryDecode(s, out var l, out var r)) x.Load(l, r, s.Frames, s.LoopBeats);
                }
                catch (Exception) { }      // a damaged loop loads as no loop
            Interlocked.Exchange(ref next, x)?.Dispose();
        }

        public override bool GetData(PluginData data)
        {
            var x = Volatile.Read(ref next) ?? e;
            int rev = HashCode.Combine(x.Revision, x.GetHashCode());
            if (saved == null || rev != savedRevision)
            {
                saved = x.Snapshot(out var l, out var r, out int n, out double beats) ? NeoBuzz.Looper.LooperCodec.Encode(l, r, n, (int)rate, beats) : new NeoBuzz.Looper.LooperSaved();
                savedRevision = rev;
            }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            bool any = saved.Frames > 0;
            data.SetText("loop", any ? string.Join('\n', saved.Version.ToString(inv), saved.Rate.ToString(inv), saved.Frames.ToString(inv), saved.LoopBeats.ToString("R", inv), saved.Hash) : null);
            data["loop.audio"] = any ? Convert.FromBase64String(saved.Data) : null;
            return true;
        }
        public override void Close() { e?.Dispose(); next?.Dispose(); old?.Dispose(); }
    }

    // ---------------------------------------------------------------------------------------------------------------- instruments

    internal sealed class MalletAdapter : ExportEngine
    {
        NeoBuzz.Mallet.MalletEngine e;
        public override ParamDef[] Table => NeoBuzz.Mallet.Params.Table;
        public override int MaxBlock => NeoBuzz.Mallet.MalletEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) => e = new NeoBuzz.Mallet.MalletEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override void SetTransport(double tempo, bool playing, double beats, double rate) => e.Tempo = tempo;
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            bool input = e.WantsInput();       // Resonator: what comes in rings the bars and plates
            if (!input) { Array.Clear(l, 0, n); Array.Clear(r, 0, n); }
            return e.Process(l, r, n) || input;
        }
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
    }

    internal sealed class GrainAdapter : ExportEngine
    {
        NeoBuzz.Grain.GrainEngine e; ParamValues v;
        NeoBuzz.Grain.GrainSource[] waves = new NeoBuzz.Grain.GrainSource[PluginWave.Slots + 1];
        NeoBuzz.Grain.GrainSource given;
        public override ParamDef[] Table => NeoBuzz.Grain.Params.Table;
        public override int MaxBlock => NeoBuzz.Grain.GrainEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) { v = values; given = null; e = new NeoBuzz.Grain.GrainEngine(values); }
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override void SetClock(in SongClock c) => e.Playing = c.Playing;
        public override void SetData(PluginData data)
        {
            var a = new NeoBuzz.Grain.GrainSource[PluginWave.Slots + 1];
            Waves.Each(data, (slot, w) => a[slot] = NeoBuzz.Grain.GrainSource.FromWave(w.Name, w.Left, w.Right, w.Left.Length, w.Rate));
            Volatile.Write(ref waves, a);
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            int slot = v.Choice(NeoBuzz.Grain.P.Source) == 3 ? v[NeoBuzz.Grain.P.Wave] + 1 : 0;       // Source 3: Song wave
            var want = (uint)slot <= PluginWave.Slots ? Volatile.Read(ref waves)[slot] : null;
            if (want != given) { given = want; e.SetWave(want); }
            bool input = e.WantsInput();       // Live: the clouds are made of what comes in
            if (!input) { Array.Clear(l, 0, n); Array.Clear(r, 0, n); }
            return e.Process(l, r, n) || input;
        }
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float x) => e.ModWheel(x);
        public override void PitchBend(float x) => e.PitchBend(x);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float x) => e.Aftertouch(x);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
    }

    internal sealed class SamplerAdapter : ExportEngine
    {
        NeoBuzz.Sampler.SamplerEngine e;
        readonly NeoBuzz.Sampler.SampleBank bank = new NeoBuzz.Sampler.SampleBank();
        static SamplerAdapter() => NeoBuzz.Sampler.SamplerText.Install(NeoBuzz.Sampler.Params.Table);
        public override ParamDef[] Table => NeoBuzz.Sampler.Params.Table;
        public override int MaxBlock => NeoBuzz.Sampler.SamplerEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) => e = new NeoBuzz.Sampler.SamplerEngine(values, bank);
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override void Prepare() => NeoBuzz.Sampler.BuiltIns.StartBuilding();
        public override bool Preparing => !NeoBuzz.Sampler.BuiltIns.Ready;
        public override void SetData(PluginData data)
        {
            var a = new NeoBuzz.Sampler.SampleSlot[PluginWave.Slots + 1];
            Waves.Each(data, (slot, w) => a[slot] = new NeoBuzz.Sampler.SampleSlot(w.Name, new[] { NeoBuzz.Sampler.SampleLayer.Build(w.Name, w.Left, w.Right, w.Rate, w.Root) }));
            for (int s = 1; s <= PluginWave.Slots; s++) bank.Set(s, a[s]);
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) => e.Process(l, r, n);
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
    }

    internal sealed class WaveAdapter : ExportEngine
    {
        NeoBuzz.Wave.WaveEngine e;
        public override ParamDef[] Table => NeoBuzz.Wave.Params.Table;
        public override int MaxBlock => NeoBuzz.Wave.WaveEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values)
        {
            e = new NeoBuzz.Wave.WaveEngine(values);
            for (int i = 0; i < NeoBuzz.Wave.Tables.Names.Length; i++) NeoBuzz.Wave.Tables.Get(i);      // asked for here, so they build off the audio thread
        }
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override bool Preparing => e.TablesBuilding;
        public override void SetTransport(double tempo, bool playing, double beats, double rate) => e.Tempo = tempo;
        public override void SetData(PluginData data)
        {
            var pcm = data?["table.pcm"];
            Wavetable t = null;
            if (pcm != null && pcm.Length >= 64)
                try
                {
                    var x = new float[pcm.Length / 4];
                    Buffer.BlockCopy(pcm, 0, x, 0, x.Length * 4);
                    int.TryParse(data.Text("table.frame"), out int frame);
                    t = NeoBuzz.Wave.WavReader.ToTable(data.Text("table.name"), x, frame);
                }
                catch (Exception) { }
            e.SetUserTable(t);
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) => e.Process(l, r, n);
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
    }

    /// <summary>Neo FM6: the drawn envelopes ("envelope.1" … "envelope.6" the operators', "envelope.pitch"), as the text a song saves; none: nothing was drawn.</summary>
    internal sealed class Fm6Adapter : ExportEngine
    {
        NeoBuzz.Fm6.FmEngine e;
        public static string Block(int envelope) => envelope == NeoBuzz.Fm6.FmEngine.PitchEnvelope ? "envelope.pitch" : "envelope." + (char)('1' + envelope);
        public override ParamDef[] Table => NeoBuzz.Fm6.Params.Table;
        public override int MaxBlock => NeoBuzz.Fm6.FmEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) { e = new NeoBuzz.Fm6.FmEngine(values); }
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override void SetTransport(double tempo, bool playing, double beats, double rate) => e.Tempo = tempo;
        public override void SetData(PluginData data)
        {
            for (int i = 0; i < NeoBuzz.Fm6.FmEngine.Envelopes; i++)
            {
                string text = data?.Text(Block(i)) ?? "";
                e.SetDrawn(i, text.Length == 0 ? null : NeoBuzz.Fm6.DrawnEnvelope.Parse(text, i == NeoBuzz.Fm6.FmEngine.PitchEnvelope));
            }
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) => e.Process(l, r, n);
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
    }

    internal sealed class PatchAdapter : ExportEngine
    {
        NeoBuzz.Patch.PatchEngine e;
        public override ParamDef[] Table => NeoBuzz.Patch.Params.Table;
        public override int MaxBlock => NeoBuzz.Patch.PatchEngine.MaxBlock;
        public override int Latency => 0;
        public override void Create(ParamValues values) { e = new NeoBuzz.Patch.PatchEngine(values); e.SetGraph(NeoBuzz.Patch.PatchPresets.Build(0)); }
        public override void SetSampleRate(float sr) => e.SetSampleRate(sr);
        public override void Reset() => e.AllNotesOff(true);
        public override void Prepare() => e.Prepare();
        public override bool Preparing => e.Busy;
        public override void SetClock(in SongClock c) => e.SetTransport(c.Tempo, c.Playing, c.Beat);

        /// <summary>The patch, as the text a song saves, and the user's own sample.</summary>
        public override void SetData(PluginData data)
        {
            string text = data?.Text("patch") ?? "";
            try { if (text.Length == 0) e.SetGraph(NeoBuzz.Patch.PatchPresets.Build(0)); else e.SetPatch(text); }
            catch (Exception) { e.SetGraph(new NeoBuzz.Patch.PatchGraph()); }
            var w = PluginWave.FromBytes(data?["sample"]);
            e.Runtime.UserSample = w != null && w.Left.Length >= 16 ? NeoBuzz.DyeEssence.SampleSources.Layer(w.Name, w.Left, w.Right, w.Rate) : null;
        }
        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n) => e.Process(l, r, n);
        public override void NoteOn(int key, int note, float velocity) => e.NoteOn(key, note, velocity);
        public override void NoteOff(int key) => e.NoteOff(key);
        public override void ModWheel(float v) => e.ModWheel(v);
        public override void PitchBend(float v) => e.PitchBend(v);
        public override void Sustain(bool down) => e.Sustain(down);
        public override void Aftertouch(float v) => e.Aftertouch(v);
        public override void AllNotesOff(bool hard) => e.AllNotesOff(hard);
        public override void Close() => e.Dispose();
    }

    static class Waves
    {
        /// <summary>The samples loaded into the plug-in, by slot (1 to 200).</summary>
        public static void Each(PluginData d, Action<int, PluginWave> take)
        {
            if (d == null) return;
            for (int s = 1; s <= PluginWave.Slots; s++) if (PluginWave.FromBytes(d[PluginWave.Key(s)]) is { } w) take(s, w);
        }
    }
}
