// The host of the machine a plug-in's editor is about (docs/specs/plugin-export.md §5 "The editor's own machine"). An editor draws from its machine: meters, a
// scope's picture, a loop, the grains, the keys held. In the plug-in the sound is made in the other library, so the editor has its own copy of
// the machine, and the ones that show such things (descriptor: "live") run: Drive feeds the copy what the plug-in hears, from the tap in Shared, through the
// machine's own Work. This file is the song that copy believes in: a tempo, a position, the samples the user loaded. Everything here is on the host's main thread.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoExport
{
    /// <summary>One loaded sample as the song's wavetable shows it.</summary>
    internal sealed class FakeLayer : WaveLayerStub
    {
        static int next = 1;
        readonly PluginWave w;
        readonly IntPtr id = (IntPtr)Interlocked.Increment(ref next);      // SongWaveSource tells waves apart by their buffer; nothing reads it
        int root;
        public FakeLayer(PluginWave w) { this.w = w; root = (w.Root / 12) << 4 | w.Root % 12 + 1; }
        public override string Path => "";
        public override IntPtr RawSamples => id;
        public override WaveFormat Format => WaveFormat.Float32;
        public override int SampleCount => w.Left.Length;
        public override int RootNote { get => root; set { } }
        public override int SampleRate { get => w.Rate; set { } }
        public override int ChannelCount => w.Right != null ? 2 : 1;
        public override void GetDataAsFloat(float[] output, int outoffset, int outstride, int channel, int offset, int count)
        {
            var x = channel == 1 && w.Right != null ? w.Right : w.Left;
            for (int i = 0; i < count; i++) output[outoffset + i * outstride] = (uint)(offset + i) < (uint)x.Length ? x[offset + i] : 0;
        }
    }

    internal sealed class FakeWave : WaveStub
    {
        readonly int index;
        public readonly PluginWave Wave;
        public FakeWave(int index, PluginWave w) { this.index = index; Wave = w; Layers = new ReadOnlyCollection<IWaveLayer>(new IWaveLayer[] { new FakeLayer(w) }); }
        public override int Index => index;
        public override string Name => Wave.Name;
        public override float Volume { get => 1; set { } }
        public override ReadOnlyCollection<IWaveLayer> Layers { get; }
    }

    /// <summary>The samples loaded into this plug-in: 200 slots, like a song's wavetable.</summary>
    internal sealed class FakeWavetable : WavetableStub
    {
        readonly IWave[] waves = new IWave[PluginWave.Slots];
        public FakeWavetable() { Waves = new ReadOnlyCollection<IWave>(waves); }
        public override ReadOnlyCollection<IWave> Waves { get; }
        /// <summary>Moves when the user loads or clears a slot (not when a state brings its samples).</summary>
        public int Version { get; private set; }

        public PluginWave this[int slot] => slot >= 1 && slot <= waves.Length ? (waves[slot - 1] as FakeWave)?.Wave : null;
        public void Put(int slot, PluginWave w) => waves[slot - 1] = w == null ? null : new FakeWave(slot - 1, w);
        public void Changed() => Version++;
        public int FirstEmpty() { int i = Array.IndexOf(waves, null); return i < 0 ? -1 : i + 1; }

        /// <summary>Neo Sampler's Load… calls this, as in the studio.</summary>
        public override void LoadWave(int index, string path, string name, bool add)
        {
            Put(index + 1, Read(path, name));
            Changed();
        }

        public static PluginWave Read(string path, string name = null)
        {
            var (l, r, rate) = NeoBuzz.DyeEssence.SampleSources.ReadWav(File.ReadAllBytes(path));
            if (l == null || l.Length < 1) throw new InvalidDataException("the file holds no audio; the plug-ins read WAV files");
            if (l.Length > PluginWave.MaxFrames) { Array.Resize(ref l, PluginWave.MaxFrames); if (r != null) Array.Resize(ref r, PluginWave.MaxFrames); }
            return new PluginWave { Name = name ?? Path.GetFileNameWithoutExtension(path), Rate = rate, Left = l, Right = r };
        }
    }

    internal sealed class FakeSong : SongStub
    {
        readonly IBuzz buzz;
        readonly ReadOnlyCollection<IMachine> none = new ReadOnlyCollection<IMachine>(Array.Empty<IMachine>());
        readonly Dictionary<string, object> associations = new Dictionary<string, object>();
        public readonly FakeWavetable Table = new FakeWavetable();
        public int Position;
        public FakeSong(IBuzz buzz) { this.buzz = buzz; }
        public override IBuzz Buzz => buzz;
        public override ReadOnlyCollection<IMachine> Machines => none;
        public override IWavetable Wavetable => Table;
        public override int PlayPosition { get => Position; set { } }
        public override IDictionary<string, object> Associations => associations;
        /// <summary>An edit's undo step: done, and forgotten (the plug-in's host has its own undo for parameters).</summary>
        public override void Do(IAction a) => a?.Do();
    }

    internal sealed class FakeBuzz : BuzzStub
    {
        public readonly FakeSong FSong;
        public bool IsPlaying; public int Tempo = 120;
        public FakeBuzz() { FSong = new FakeSong(this); }
        public override ISong Song => FSong;
        public override bool Playing { get => IsPlaying; set { } }
        public override int BPM { get => Tempo; set { } }
        public override int TPB { get => EditorHost.TicksPerBeat; set { } }
        public override IEnumerable<Tuple<int, string>> GetMidiOuts() => Array.Empty<Tuple<int, string>>();
    }

    internal sealed unsafe class EditorHost : IBuzzMachineHost
    {
        public const int TicksPerBeat = 4;
        const int Block = 256;
        readonly MasterInfo info = new MasterInfo { BeatsPerMin = 120, TicksPerBeat = TicksPerBeat, SamplesPerSec = 48000, SamplesPerTick = 6000, TicksPerSec = 8 };
        readonly SubTickInfo sub = new SubTickInfo();
        readonly Sample[] input = new Sample[Block], key = new Sample[Block], output = new Sample[Block];
        readonly FakeBuzz buzz = new FakeBuzz();
        long events, frame;
        bool playing; double beat, tempo = 120;
        /// <summary>When the sidechain was last louder than -80 dB (Environment.TickCount64); 0: not since the editor opened.</summary>
        public long KeyHeard { get; private set; }

        /// <summary>The machine as the kit sees it; its Graph is this song.</summary>
        public FakeMachine Fake;
        public FakeSong Song => buzz.FSong;
        public FakeWavetable Table => buzz.FSong.Table;

        IMachine IBuzzMachineHost.Machine => Fake;
        MasterInfo IBuzzMachineHost.MasterInfo => info;
        SubTickInfo IBuzzMachineHost.SubTickInfo => sub;
        int IBuzzMachineHost.MsToSamples(float t) => (int)(t * info.SamplesPerSec / 1000);
        int IBuzzMachineHost.OutputChannelCount { get; set; } = 1;
        int IBuzzMachineHost.InputChannelCount { get; set; } = 1;

        public void Rate(double sr) { if (sr > 0) { info.SamplesPerSec = (int)Math.Round(sr); Clock(); } }

        void Clock()
        {
            double spt = info.SamplesPerSec * 60.0 / (tempo * TicksPerBeat);
            info.BeatsPerMin = buzz.Tempo = Math.Max(1, (int)Math.Round(tempo));
            info.SamplesPerTick = Math.Max(1, (int)Math.Round(spt));
            info.TicksPerSec = (float)(info.SamplesPerSec / spt);
            double ticks = Math.Max(0, beat) * TicksPerBeat, whole = Math.Floor(ticks);
            buzz.IsPlaying = playing;
            buzz.FSong.Position = (int)whole;
            info.PosInTick = Math.Min(info.SamplesPerTick - 1, (int)((ticks - whole) * info.SamplesPerTick));
        }

        /// <summary>Starts from what comes in from now on.</summary>
        public void Begin(Shared* sh)
        {
            events = Volatile.Read(ref sh->TapEventHead);
            frame = Volatile.Read(ref sh->TapHead);
            Volatile.Write(ref sh->TapOn, 1);
        }

        /// <summary>
        /// Runs the machine over everything the plug-in heard since the last call. When the editor fell behind (a dialog was open, the window was hidden) it goes on from
        /// the newest audio: a meter wants now, not then.
        /// </summary>
        public void Drive(Shared* sh, NeoMachineBase machine, Action<object, Sample[], Sample[], Sample[], int> work)
        {
            Rate(sh->Rate);
            long done = Volatile.Read(ref sh->TapHead), head = Volatile.Read(ref sh->TapEventHead);
            if (head - events > Shared.TapEventCount / 2) events = head - Shared.TapEventCount / 2;
            for (; events < head; events++)
            {
                var e = sh->TapEvents[events & (Shared.TapEventCount - 1)];
                if (e.Kind == 1) { Midi(machine, e); continue; }
                if (e.Kind == 2) { if ((uint)e.A < (uint)machine.Table.Length) machine.Values.Set(e.A, e.B); continue; }
                if (e.Frame + e.Frames > done) break;                          // the block is still being made
                if (done - e.Frame > Shared.TapFrames / 2) continue;           // too old: it may be overwritten while it is read
                playing = e.Playing != 0; tempo = e.Tempo > 0 ? e.Tempo : 120;
                for (int at = 0; at < e.Frames; at += Block)
                {
                    int n = Math.Min(Block, e.Frames - at);
                    beat = e.Beat + at * tempo / (60.0 * info.SamplesPerSec);
                    Clock();
                    const float s = 32768f;
                    bool loud = false;
                    for (int i = 0; i < n; i++)
                    {
                        float* f = sh->TapAudio + ((e.Frame + at + i) & (Shared.TapFrames - 1)) * 4;
                        input[i].L = f[0] * s; input[i].R = f[1] * s; key[i].L = f[2] * s; key[i].R = f[3] * s;
                        loud |= Math.Abs(f[2]) > 1e-4f || Math.Abs(f[3]) > 1e-4f;
                    }
                    if (loud) KeyHeard = Environment.TickCount64;
                    work(machine, output, input, key, n);
                }
            }
        }

        static void Midi(NeoMachineBase m, in TapEvent e)
        {
            int kind = e.A & 0xF0, ch = e.A & 15;
            if (kind == 0x90 || kind == 0x80) NoteSink.Note(m, ch, e.B, kind == 0x90 ? e.C : 0);
        }

        /// <summary>The machine rests for a moment without a plug-in host processing (nothing plays): slots just picked are still read in.</summary>
        public void Idle(NeoMachineBase machine, Action<object, Sample[], Sample[], Sample[], int> work)
        {
            Array.Clear(input); Array.Clear(key);
            playing = false; Clock();
            work(machine, output, input, key, Block);
        }
    }

    static class NoteSink
    {
        /// <summary>A played key, to the machines that take notes (the same call the studio's MIDI input makes).</summary>
        public static void Note(NeoMachineBase m, int channel, int note, int velocity) => EditorRegistry.Note(m, channel, note, velocity);
    }
}
