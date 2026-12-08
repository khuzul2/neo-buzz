// Fork (docs/specs/instrument-input.md, AI1b #229): Neo Mallet's Resonator and Neo Grain's Live input, end to end against the real engine. A Neo Drums loop
// wired into Neo Mallet in Resonator mode rings at the pitches of the notes held on it; a source wired into Neo Grain in Live mode is heard; the wires
// and the settings are saved in a .nbl song and come back sounding the same sample for sample; in Mallet and Wave mode the wire changes nothing.

using System;
using System.IO;
using System.Linq;
using Avalonia.Headless.NUnit;
using BuzzGUI.Interfaces;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class InstrumentInputResonatorTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static SongCore Song => Core.SongCore;

        static void NewSong() => AudioHygieneTests.NewSong();

        static void Pump() => AudioHygieneTests.Pump();

        static MachineCore Master => Song.MachinesList[0];

        /// <summary>A machine added on its own: its default wire to Master taken out, then wired to <paramref name="to"/> (Master when null and <paramref name="toMaster"/>).</summary>
        static MachineCore Add(string gear, string name, IMachine to = null)
        {
            Song.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var m = Song.MachinesList.Last(x => x.Name == name);
            foreach (var w in m.Outputs.ToList()) Song.DisconnectMachines(w);
            if (to != null) Song.ConnectMachines(m, to, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            return m;
        }

        static IParameter Param(MachineCore m, string name) => m.ParameterGroupsList[1].ParametersList.First(p => p.Name == name);

        static void Set(MachineCore m, string name, int raw) => Param(m, name).SetValue(0, raw);

        const int Blocks = 560;                 // about 3 s
        const int On = 16, Off = 440;           // the notes are held from block 16 to 440

        /// <summary>Blocks of 256 frames as the device's thread reads them: the left channel; <paramref name="onBlock"/> runs before each block.</summary>
        static float[] Render(int blocks, Action<int> onBlock)
        {
            lock (ReBuzzCore.AudioLock)
            {
                ReBuzzCore.masterInfo.PosInTick = 0;
                var sub = ReBuzzCore.subTickInfo;
                sub.PosInSubTick = 0;
                sub.CurrentSubTick = 0;
                sub.SubTickReminderCounter = 0;
            }
            Core.MasterVolume = 1;
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            var buffer = new float[512];
            var y = new float[blocks * 256];
            for (int b = 0; b < blocks; b++)
            {
                onBlock?.Invoke(b);
                work.MainAudioFillBuffer(buffer, 0, 512);
                for (int i = 0; i < 256; i++) y[b * 256 + i] = buffer[2 * i];
            }
            work.Stop();
            return y;
        }

        /// <summary>A drum loop: a kick every 24 blocks and a snare between, a hat on every 6th block.</summary>
        static void DrumLoop(MachineCore drums, int b)
        {
            if (b % 24 == 0) drums.SendMIDINote(0, 36, 110);
            if (b % 24 == 12) drums.SendMIDINote(1, 38, 100);
            if (b % 6 == 3) drums.SendMIDINote(2, 42, 80);
        }

        static double Power(float[] x, int from, int n, double hz)
        {
            double w = 2 * Math.PI * hz / ReBuzzCore.masterInfo.SamplesPerSec, c = 2 * Math.Cos(w), s1 = 0, s2 = 0;
            for (int i = 0; i < n; i++)
            {
                double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / n);
                double s = x[from + i] * win + c * s1 - s2;
                s2 = s1; s1 = s;
            }
            return s1 * s1 + s2 * s2 - c * s1 * s2;
        }

        /// <summary>The detune in cents, within plus or minus 100, at which the spectrum around <paramref name="hz"/> is strongest.</summary>
        static int StrongestCents(float[] x, int from, int n, double hz)
        {
            int best = 0; double top = -1;
            for (int c = -100; c <= 100; c += 4)
            {
                double p = Power(x, from, n, hz * Math.Pow(2, c / 1200.0));
                if (p > top) { top = p; best = c; }
            }
            return best;
        }

        // ------------------------------------------------------------------ Neo Mallet, Source = Resonator

        [AvaloniaTest]
        public void ADrumLoopWiredIntoNeoMalletRingsAtThePitchesOfTheHeldNotes()
        {
            using var restore = Studio.AfterTest(NewSong);
            NewSong();
            var mallet = Add("Neo Mallet", "Mallet", Master);
            var drums = Add("Neo Drums", "Drums", mallet);
            Assert.That(mallet.InputChannelCount, Is.EqualTo(1), "Neo Mallet declares one audio input");
            Assert.That(SongCore.TakesAudio(mallet), Is.True);
            Assert.That(mallet.Inputs.Single().Source, Is.EqualTo(drums), "the loop is wired into it");
            Set(mallet, "Source", 1);                     // Resonator; Mix 100 %, Amount 100 % (the defaults)
            Set(mallet, "Mix", 1000);
            Pump();

            // A4 (440 Hz) held: the drums ring at that pitch.
            var y = Render(Blocks, b =>
            {
                DrumLoop(drums, b);
                if (b == On) mallet.SendMIDINote(0, 69, 100);
                if (b == Off) mallet.SendMIDINote(0, 69, 0);
            });
            int from = 100 * 256, n = 1 << 16;
            double rms = Math.Sqrt(Enumerable.Range(from, n).Sum(i => (double)y[i] * y[i]) / n);
            Assert.That(rms, Is.GreaterThan(1e-3), "the held notes ring");
            Assert.That(y.Take(On * 256).Max(Math.Abs), Is.EqualTo(0f), "before the notes are held there is nothing to ring (Mix 100 %: no dry)");
            // A loop that repeats every 24 blocks gives a comb of lines 7 Hz apart (about 28 cents at 440 Hz) under the body's resonance: the strongest line
            // sits within a comb tooth of the pitch, and the band around the pitch stands out from the bands a semitone either side.
            int a = StrongestCents(y, from, n, 440);
            double Band(int lo, int hi) { double top = 0; for (int c = lo; c <= hi; c += 4) top = Math.Max(top, Power(y, from, n, 440 * Math.Pow(2, c / 1200.0))); return top; }
            double centre = Band(-20, 20), below = Band(-150, -60), above = Band(60, 150);
            TestContext.Out.WriteLine($"[notice] Resonator: A4 held, strongest line {a:+0;-0} cents from 440 Hz; RMS {20 * Math.Log10(rms):0.0} dB; the band at the pitch is {10 * Math.Log10(centre / Math.Max(below, above)):0.0} dB over the bands a semitone off");
            Assert.That(Math.Abs(a), Is.LessThanOrEqualTo(20), "the strongest line near A4 is A4's");
            Assert.That(10 * Math.Log10(centre / Math.Max(below, above)), Is.GreaterThan(10), "and the pitch stands 10 dB over the neighbouring semitones");
            // After the release the ringing falls away.
            double tail = Math.Sqrt(Enumerable.Range((Blocks - 20) * 256, 20 * 256).Sum(i => (double)y[i] * y[i]) / (20 * 256));
            Assert.That(tail, Is.LessThan(rms * 0.1), "released: the ringing dies with Release");
        }

        [AvaloniaTest]
        public void NeoMalletInMalletModeIgnoresTheWire()
        {
            using var restore = Studio.AfterTest(NewSong);
            float[] Play(bool wired)
            {
                NewSong();
                var mallet = Add("Neo Mallet", "Mallet", Master);
                if (wired) { var drums = Add("Neo Drums", "Drums", mallet); Pump(); return Render(240, b => { DrumLoop(drums, b); if (b == 8) mallet.SendMIDINote(0, 60, 100); }); }
                Pump();
                return Render(240, b => { if (b == 8) mallet.SendMIDINote(0, 60, 100); });
            }
            var alone = Play(false);
            var withWire = Play(true);
            Assert.That(alone.Max(Math.Abs), Is.GreaterThan(0.01f), "a struck bar sounds");
            int differ = Enumerable.Range(0, alone.Length).Count(i => alone[i] != withWire[i]);
            TestContext.Out.WriteLine($"[notice] Mallet mode, wired and not: {alone.Length} samples, {differ} differ");
            Assert.That(differ, Is.EqualTo(0), "in Mallet mode the wire is not heard and changes nothing, bit for bit");
        }

        [AvaloniaTest]
        public void TheResonatorWireAndSettingsSurviveSaveAndLoad()
        {
            using var restore = Studio.AfterTest(NewSong);
            NewSong();
            var mallet = Add("Neo Mallet", "Mallet", Master);
            var drums = Add("Neo Drums", "Drums", mallet);
            Set(mallet, "Source", 1); Set(mallet, "Mix", 800); Set(mallet, "Amount", 600);
            Pump();
            float[] Play(MachineCore m, MachineCore d) => Render(Blocks, b =>
            {
                DrumLoop(d, b);
                if (b == On) m.SendMIDINote(0, 62, 100);
                if (b == Off) m.SendMIDINote(0, 62, 0);
            });
            var before = Play(mallet, drums);
            Assert.That(before.Skip(100 * 256).Take(20000).Max(Math.Abs), Is.GreaterThan(1e-3f), "it rings");
            string graph = MachineViewTests.Graph();

            string path = Path.Combine(Path.GetTempPath(), "resonator-" + Guid.NewGuid().ToString("N") + ".nbl");
            Dialogs.Responder = (mm, c, b) => UserAnswer.No;
            try
            {
                Core.SaveSongCopy(path);
                NewSong();
                Assert.That(Core.TryOpenSongFile(path), Is.True, "reopened");
                var m2 = Song.MachinesList.Single(x => x.Name == "Mallet");
                var d2 = Song.MachinesList.Single(x => x.Name == "Drums");
                Assert.That(m2.Inputs.Single().Source, Is.EqualTo(d2), "the wire from the drums comes back");
                Assert.That(Param(m2, "Source").GetValue(0), Is.EqualTo(1), "Source is Resonator");
                Assert.That(Param(m2, "Mix").GetValue(0), Is.EqualTo(800));
                Assert.That(Param(m2, "Amount").GetValue(0), Is.EqualTo(600));
                Assert.That(MachineViewTests.Graph(), Is.EqualTo(graph), "the graph is as it was");
                var after = Play(m2, d2);
                int differ = Enumerable.Range(0, after.Length).Count(i => after[i] != before[i]);
                TestContext.Out.WriteLine($"[notice] Save and load, Resonator: {after.Length} samples rendered, {differ} differ from before the save");
                Assert.That(differ, Is.EqualTo(0), "the song sounds as it did, sample for sample");
            }
            finally
            {
                Dialogs.Responder = null;
                File.Delete(path);
            }
        }

        // ------------------------------------------------------------------ Neo Grain, Grains from = Live

        static void LiveGrain(MachineCore grain)
        {
            Set(grain, "Grains from", 1);
            Set(grain, "Position", 0);
            Set(grain, "Spray", 0);
            Set(grain, "Pan spread", 0);
            Set(grain, "Reverse chance", 0);
            Set(grain, "Mix", 1000);
        }

        static float[] PlayGrain(MachineCore g) => Render(Blocks, b =>
        {
            if (b == On) g.SendMIDINote(0, 60, 100);
            if (b == Off) g.SendMIDINote(0, 60, 0);
        });

        [AvaloniaTest]
        public void ASourceWiredIntoNeoGrainInLiveModeIsHeardAndInWaveModeIsNot()
        {
            using var restore = Studio.AfterTest(NewSong);
            NewSong();
            var grain = Add("Neo Grain", "Grain", Master);
            var noise = Add("Noise Test", "Noise", grain);
            Assert.That(grain.InputChannelCount, Is.EqualTo(1), "Neo Grain declares one audio input");
            Assert.That(SongCore.TakesAudio(grain), Is.True);
            LiveGrain(grain);
            Pump();
            var live = PlayGrain(grain);
            double rms = Math.Sqrt(Enumerable.Range(100 * 256, 40000).Sum(i => (double)live[i] * live[i]) / 40000);
            TestContext.Out.WriteLine($"[notice] Live: the noise wired in, a note held: RMS {20 * Math.Log10(rms):0.0} dB");
            Assert.That(rms, Is.GreaterThan(1e-3), "the cloud of the wired source is heard");
            Assert.That(live.Take(On * 256).Max(Math.Abs), Is.EqualTo(0f), "and only while a note is held");

            // With Wave (the default) the wire is not heard: the built-in source plays, so another noise on the wire changes nothing.
            NewSong();
            float[] Wave(int seed)
            {
                NewSong();
                var g = Add("Neo Grain", "Grain", Master);
                var n = Add("Noise Test", "Noise", g);
                Set(n, "Seed", seed);
                Pump();
                return PlayGrain(g);
            }
            var w1 = Wave(1);
            var w2 = Wave(7);
            Assert.That(w1.Skip(100 * 256).Take(40000).Max(Math.Abs), Is.GreaterThan(1e-3f), "the built-in source plays");
            Assert.That(w2, Is.EqualTo(w1), "in Wave mode another source on the wire sounds the same, bit for bit");
        }

        [AvaloniaTest]
        public void TheLiveWireAndSettingsSurviveSaveAndLoadAndSoundTheSame()
        {
            using var restore = Studio.AfterTest(NewSong);
            NewSong();
            var grain = Add("Neo Grain", "Grain", Master);
            Add("Noise Test", "Noise", grain);
            LiveGrain(grain);
            Set(grain, "Mix", 700);
            Pump();
            string graph = MachineViewTests.Graph();
            string path = Path.Combine(Path.GetTempPath(), "live-" + Guid.NewGuid().ToString("N") + ".nbl");
            Dialogs.Responder = (mm, c, b) => UserAnswer.No;
            try
            {
                Core.SaveSongCopy(path);                       // before any block was rendered: both renders start from a fresh engine
                var before = PlayGrain(grain);
                Assert.That(before.Skip(100 * 256).Take(40000).Max(Math.Abs), Is.GreaterThan(1e-3f), "it is heard");
                NewSong();
                Assert.That(Core.TryOpenSongFile(path), Is.True, "reopened");
                var g2 = Song.MachinesList.Single(x => x.Name == "Grain");
                Assert.That(g2.Inputs.Single().Source.Name, Is.EqualTo("Noise"), "the wire comes back");
                Assert.That(Param(g2, "Grains from").GetValue(0), Is.EqualTo(1), "Grains from is Live");
                Assert.That(Param(g2, "Mix").GetValue(0), Is.EqualTo(700));
                Assert.That(MachineViewTests.Graph(), Is.EqualTo(graph), "the graph is as it was");
                var after = PlayGrain(g2);
                int differ = Enumerable.Range(0, after.Length).Count(i => after[i] != before[i]);
                TestContext.Out.WriteLine($"[notice] Save and load, Live: {after.Length} samples rendered, {differ} differ from before the save");
                Assert.That(differ, Is.EqualTo(0), "the song sounds as it did, sample for sample");
            }
            finally
            {
                Dialogs.Responder = null;
                File.Delete(path);
            }
        }
    }
}
