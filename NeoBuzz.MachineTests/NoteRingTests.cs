using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BuzzGUI.Interfaces;
using NeoBuzz.Drums;
using NeoBuzz.Dsp;
using NeoBuzz.Harmony;
using NeoBuzz.Machine;
using NeoBuzz.Tune;
using TuneP = NeoBuzz.Tune.P;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// CR20 (MAC-18, MAC-23): the one lock-free note ring every note queue uses. The ring itself; each old lock site (the synths' NoteInput, Neo Drums'
    /// pending hits, Neo Tune's and Neo Harmony's engines) no longer waits for a lock another thread holds, and the machines the tests cannot build
    /// (Neo Arp, Notes and Chord) have no lock left in their source; a flood of note-ons never leaves a note held; and the notes through all of them
    /// come out as they did with the locks (a null render).
    /// </summary>
    [TestFixture]
    public class NoteRingTests
    {
        // ---- the ring

        [Test]
        public void TheRingGivesBackWhatWasPushedInOrderAndWrapsAroundManyTimes()
        {
            var ring = new NoteRing<int>(8, 2);
            int next = 0, expect = 0;
            for (int lap = 0; lap < 1000; lap++)
            {
                for (int i = 0; i < 5; i++) Assert.That(ring.TryPush(next++, false), Is.True);
                for (int i = 0; i < 5; i++) { Assert.That(ring.TryPop(out int v), Is.True); Assert.That(v, Is.EqualTo(expect++)); }
                Assert.That(ring.TryPop(out _), Is.False);
                Assert.That(ring.IsEmpty, Is.True);
            }
            Assert.That(ring.Dropped, Is.EqualTo(0));
        }

        [Test]
        public void TheLastPlacesAreForReleasesAndEveryDropIsCounted()
        {
            var ring = new NoteRing<int>(16, 4);
            for (int i = 0; i < 12; i++) Assert.That(ring.TryPush(i, false), Is.True, "the first 12 places take anything");
            Assert.That(ring.TryPush(100, false), Is.False, "a note-on does not take a reserved place");
            for (int i = 0; i < 4; i++) Assert.That(ring.TryPush(200 + i, true), Is.True, "a release takes the reserve");
            Assert.That(ring.TryPush(300, true), Is.False, "completely full");
            Assert.That(ring.Dropped, Is.EqualTo(2));
            for (int i = 0; i < 16; i++) Assert.That(ring.TryPop(out _), Is.True);
            Assert.That(ring.TryPop(out _), Is.False);
            Assert.That(ring.TryPush(1, false), Is.True, "room again after the pops");
            ring.Clear();
            Assert.That(ring.IsEmpty, Is.True);
        }

        [Test]
        public void FourProducersAndOneConsumerLoseNothingAndKeepEachProducersOrder()
        {
            const int Producers = 4, Each = 50000;
            var ring = new NoteRing<long>(1024, 0);
            var producers = new Thread[Producers];
            for (int p = 0; p < Producers; p++)
            {
                int id = p;
                producers[p] = new Thread(() =>
                {
                    for (int i = 0; i < Each; i++)
                    {
                        long v = ((long)id << 32) | (uint)i;
                        var spin = new SpinWait();
                        while (!ring.TryPush(v, true)) spin.SpinOnce();   // a full ring: wait for the consumer (the test's producers only)
                    }
                }) { IsBackground = true };
            }
            foreach (var t in producers) t.Start();
            var last = new long[Producers];
            Array.Fill(last, -1);
            int got = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (got < Producers * Each && watch.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (!ring.TryPop(out long v)) { Thread.Yield(); continue; }
                int id = (int)(v >> 32);
                long i = v & 0xFFFFFFFFL;
                Assert.That(i, Is.EqualTo(last[id] + 1), $"producer {id}'s events arrive in the order they were pushed");
                last[id] = i;
                got++;
            }
            foreach (var t in producers) t.Join();
            Assert.That(got, Is.EqualTo(Producers * Each));
            Say($"{Producers} producers x {Each} events through a 1024-place ring: {got} taken, in order");
        }

        // ---- no lock to wait for

        /// <summary>Holds (Monitor) the object and every object it keeps in a field, on a thread of its own, until disposed: whatever lock the code under test could take.</summary>
        sealed class Holder : IDisposable
        {
            readonly ManualResetEventSlim held = new(), release = new();
            readonly Thread thread;
            public readonly int Count;

            public Holder(object target)
            {
                var targets = new List<object> { target };
                foreach (var f in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                {
                    if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
                    var v = f.GetValue(target);
                    if (v != null && !targets.Contains(v)) targets.Add(v);
                }
                Count = targets.Count;
                thread = new Thread(() =>
                {
                    foreach (var t in targets) Monitor.Enter(t);
                    held.Set();
                    release.Wait();
                    foreach (var t in targets) Monitor.Exit(t);
                }) { IsBackground = true };
                thread.Start();
                Assert.That(held.Wait(5000), Is.True, "the holder thread took its locks");
            }

            public void Dispose() { release.Set(); thread.Join(); }
        }

        /// <summary>Runs <paramref name="work"/> on a thread of its own while <paramref name="target"/> and everything in its fields is locked by another thread.</summary>
        internal static int DoesNotWait(object target, Action work, string what)
        {
            using var holder = new Holder(target);
            var audio = Task.Run(work);
            Assert.That(audio.Wait(5000), Is.True, what + " finished while another thread held every lock it could take");
            audio.GetAwaiter().GetResult();
            return holder.Count;
        }

        sealed class Log : INoteSink, ITrackNoteSink, IChannelNoteSink, ISlideNoteSink
        {
            public readonly StringBuilder Text = new();
            public int Ons, Offs;
            public readonly HashSet<int> Held = new();
            static string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            public void NoteOn(int key, int note, float velocity) { Ons++; Held.Add(key); Text.Append($"on {key} {note} {F(velocity)}\n"); }
            public void NoteOff(int key) { Offs++; Held.Remove(key); Text.Append($"off {key}\n"); }
            public void ModWheel(float value) => Text.Append($"mod {F(value)}\n");
            public void PitchBend(float value) => Text.Append($"bend {F(value)}\n");
            public void Sustain(bool down) => Text.Append($"sus {down}\n");
            public void Aftertouch(float value) => Text.Append($"at {F(value)}\n");
            public void AllNotesOff(bool hard) { Held.Clear(); Text.Append($"all {hard}\n"); }
            public void NoteOnSample(int key, int note, float velocity, int sample, int offset, int tuneCents) { Ons++; Held.Add(key); Text.Append($"ons {key} {note} {F(velocity)} {sample} {offset} {tuneCents}\n"); }
            public void NoteOn(int key, int note, float velocity, int channel) { Ons++; Held.Add(key); Text.Append($"onc {key} {note} {F(velocity)} {channel}\n"); }
            public void NoteOff(int key, int note, int channel) { Offs++; Held.Remove(key); Text.Append($"offc {key} {note} {channel}\n"); }
            public bool Control(int channel, int ctrl, int value) { Text.Append($"ctl {channel} {ctrl} {value}\n"); return ctrl == 74; }
            public void SlideNextNote() => Text.Append("slide\n");
        }

        [Test]
        public void TheSynthsNoteInputNeverWaitsForALockAnotherThreadHolds()
        {
            var input = new NoteInput(4);
            var sink = new Log();
            int held = DoesNotWait(input, () =>
            {
                // Every way notes reach it: a pattern row (the setters), MIDI (the MIDI thread), a preview (the UI), a wire (the audio thread), then the block.
                input.SetNote(0, 65); input.SetVelocity(0, 90); input.SetExtra(1, NoteInput.ExtraSample, 2); input.SetNote(1, 66);
                input.MidiNote(0, 60, 100); input.MidiNote(0, 60, 0); input.MidiControl(1, 0, 64); input.SlideNext(); input.PreviewSample(3, true);
                input.Receive(new[] { NoteMessage.On(10, 0, 62, 100), NoteMessage.Off(30, 0, 62) });
                input.Drain(sink, true);
                input.DrainWire(sink, int.MaxValue);
                input.Clear();
            }, "NoteInput");
            Assert.That(sink.Ons, Is.GreaterThanOrEqualTo(4));
            Say($"NoteInput: {held} objects held by another thread while a row, MIDI, a preview and a wire were queued and drained");
        }

        [Test]
        public void NeoDrumsPendingHitsNeverWaitForALockAnotherThreadHolds()
        {
            var (e, _) = DrumsTests.Make();
            var pending = new PendingHits(4);
            DoesNotWait(pending, () =>
            {
                pending.Set(0, 0, 100); pending.Set(1, 4, 64); pending.Accent();
                bool accent = pending.TakeAccent();
                pending.Drain(e, accent);
            }, "PendingHits");
        }

        [Test]
        public void NeoTunesMidiTargetNeverWaitsForALockAnotherThreadHolds()
        {
            var v = new ParamValues(NeoBuzz.Tune.Params.Table);
            v.Set(TuneP.Target, 1);
            var e = new TuneEngine(v);
            e.SetSampleRate(48000);
            var l = new float[TuneEngine.MaxBlock]; var r = new float[TuneEngine.MaxBlock];
            DoesNotWait(e, () =>
            {
                e.MidiNote(60, 100); e.MidiNote(64, 100); e.MidiNote(60, 0); e.AllNotesOff();
                e.Process(l, r, l.Length);
            }, "TuneEngine");
        }

        [Test]
        public void NeoHarmonysNoteInputNeverWaitsForALockAnotherThreadHolds()
        {
            var e = new HarmonyEngine(HarmonyRig.Values(x => HarmonyRig.SetRaw(x, "Mode", 1)));
            e.SetSampleRate(48000);
            var l = new float[256]; var r = new float[256];
            DoesNotWait(e, () =>
            {
                e.MidiNote(0, 60, 100); e.MidiNote(0, 64, 100); e.Sustain(0, 127); e.MidiNote(0, 60, 0); e.AllNotesOff();
                e.Process(l, r, l.Length);
            }, "HarmonyEngine");
        }

        [Test]
        public void NeoArpNotesAndChordKeepNoLockInTheirSourceAndNeoTuneAndHarmonyAndDrumsNeitherDo()
        {
            // The three machine classes need the Buzz kits and are not built by these tests: the lock sites of MAC-18 are gone from their source, and from the other four.
            string root = NeoChipPack.RepoRoot();
            var files = new[]
            {
                "Machines/NeoBuzz.Machine/NoteInput.cs", "Machines/NeoDrums/Engine/PendingHits.cs", "Machines/NeoArp/NeoArp.cs", "Machines/NeoNotes/NeoNotes.cs",
                "Machines/NeoChord/NeoChord.cs", "Machines/NeoTune/Engine/TuneEngine.cs", "Machines/NeoHarmony/Engine/HarmonyEngine.cs",
            };
            foreach (var f in files)
            {
                string text = File.ReadAllText(Path.Combine(root, f));
                Assert.That(System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![A-Za-z])lock\s*\("), Is.False, f + " takes no lock");
                Assert.That(text, Does.Not.Contain("Monitor."), f + " takes no monitor");
                Assert.That(text, Does.Not.Contain("new object()"), f + " keeps no lock object");
            }
            foreach (var f in new[] { "Machines/NeoArp/NeoArp.cs", "Machines/NeoNotes/NeoNotes.cs", "Machines/NeoChord/NeoChord.cs", "Machines/NeoTune/Engine/TuneEngine.cs", "Machines/NeoHarmony/Engine/HarmonyEngine.cs", "Machines/NeoBuzz.Machine/NoteInput.cs" })
                Assert.That(File.ReadAllText(Path.Combine(root, f)), Does.Contain("NoteRing<"), f + " queues in the shared ring");
        }

        // ---- a flood of note-ons never leaves a note held (MAC-23)

        [Test]
        public void ThreeHundredNoteOnsThenTheOffsLeaveNeoTuneHoldingNothing()
        {
            foreach (int ons in new[] { 300, 5000 })
            {
                var v = new ParamValues(NeoBuzz.Tune.Params.Table);
                v.Set(TuneP.Target, 1);
                var e = new TuneEngine(v);
                e.SetSampleRate(48000);
                for (int i = 0; i < ons; i++) e.MidiNote(i % 128, 100);
                for (int n = 0; n < 128; n++) e.MidiNote(n, 0);
                var l = new float[TuneEngine.MaxBlock]; var r = new float[TuneEngine.MaxBlock];
                e.Process(l, r, l.Length);
                Assert.That(HeldNotes(e), Is.EqualTo(0), $"{ons} note-ons then every note's off, in one block");
                Say($"Neo Tune: {ons} note-ons then 128 offs in one block: heldCount {HeldNotes(e)}");
            }
            // An all-notes-off after a flood still arrives.
            var v2 = new ParamValues(NeoBuzz.Tune.Params.Table);
            v2.Set(TuneP.Target, 1);
            var e2 = new TuneEngine(v2);
            e2.SetSampleRate(48000);
            for (int i = 0; i < 5000; i++) e2.MidiNote(i % 128, 100);
            e2.AllNotesOff();
            e2.Process(new float[TuneEngine.MaxBlock], new float[TuneEngine.MaxBlock], TuneEngine.MaxBlock);
            Assert.That(HeldNotes(e2), Is.EqualTo(0));
        }

        [Test]
        public void ThreeHundredNoteOnsThenTheOffsLeaveNeoHarmonyHoldingNothing()
        {
            foreach (int ons in new[] { 300, 5000 })
            {
                var e = new HarmonyEngine(HarmonyRig.Values(x => HarmonyRig.SetRaw(x, "Mode", 1)));
                e.SetSampleRate(48000);
                for (int i = 0; i < ons; i++) e.MidiNote(0, i % 128, 100);
                for (int n = 0; n < 128; n++) e.MidiNote(0, n, 0);
                e.Process(new float[256], new float[256], 256);
                Assert.That(e.HeldCount, Is.EqualTo(0), $"{ons} note-ons then every note's off, in one block");
                Say($"Neo Harmony: {ons} note-ons then 128 offs in one block: held {e.HeldCount}");
            }
        }

        [Test]
        public void ThreeHundredNoteOnsThenTheOffsLeaveTheSynthsNoteInputHoldingNothing()
        {
            var input = new NoteInput(1);
            var sink = new Log();
            for (int i = 0; i < 300; i++) input.MidiNote(0, i % 128, 100);
            for (int n = 0; n < 128; n++) input.MidiNote(0, n, 0);
            input.Drain(sink);
            Assert.That(sink.Held, Is.Empty);
            Assert.That(input.Dropped, Is.EqualTo(0));
            Say($"NoteInput: 300 note-ons then 128 offs: {sink.Ons} on, {sink.Offs} off, held {sink.Held.Count}");
        }

        // ---- a null render: what the machines do with notes is what they did with the locks

        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        static string Hash(float[] x)
        {
            var bytes = new byte[x.Length * 4];
            Buffer.BlockCopy(x, 0, bytes, 0, bytes.Length);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }

        sealed class Counter : IBlockRender
        {
            public readonly StringBuilder Text;
            public Counter(StringBuilder text) { Text = text; }
            public bool Render(float[] left, float[] right, int n) { Text.Append($"render {n}\n"); return true; }
        }

        /// <summary>A fixed script of every kind of note input, drained block by block (half the blocks the way a machine that splits its block does).</summary>
        static string NoteInputScript()
        {
            var input = new NoteInput(4);
            var sink = new Log();
            var rng = new SynthRng(20);
            var left = new float[256]; var right = new float[256];
            for (int block = 0; block < 400; block++)
            {
                int actions = 1 + (int)(rng.Next() * 5);
                for (int a = 0; a < actions; a++)
                {
                    int what = (int)(rng.Next() * 12);
                    int track = (int)(rng.Next() * 4), note = 24 + (int)(rng.Next() * 60), vel = 1 + (int)(rng.Next() * 127);
                    switch (what)
                    {
                        case 0: case 1: input.SetNote(track, (byte)(((2 + (int)(rng.Next() * 5)) << 4) | (1 + (int)(rng.Next() * 12)))); break;
                        case 2: input.SetVelocity(track, vel); break;
                        case 3: input.SetExtra(track, (int)(rng.Next() * NoteInput.ExtraCount), (int)(rng.Next() * 4000)); break;
                        case 4: input.SetNote(track, 255); break;
                        case 5: case 6: input.MidiNote((int)(rng.Next() * 16), note, vel); break;
                        case 7: input.MidiNote((int)(rng.Next() * 16), note, 0); break;
                        case 8: input.MidiControl(new[] { 1, 64, 74, 120, 123, 0xE0, 0xD0 }[(int)(rng.Next() * 7)], (int)(rng.Next() * 16), (int)(rng.Next() * 16000)); break;
                        case 9: input.SlideNext(); break;
                        case 10: input.PreviewSample(1 + (int)(rng.Next() * 3), rng.Next() < 0.5); break;
                        case 11:
                            input.Receive(new[] { NoteMessage.On((int)(rng.Next() * 256), 0, note, vel), NoteMessage.Off((int)(rng.Next() * 256), 1, note) }.OrderBy(m => m.Offset).ToArray());
                            break;
                    }
                }
                sink.Text.Append($"-- block {block}\n");
                if (block % 2 == 0) input.Drain(sink);
                else { input.Drain(sink, true); input.ProcessBlock(sink, new Counter(sink.Text), left, right, 256); }
                if (block == 399) input.Clear();
            }
            return sink.Text.ToString();
        }

        /// <summary>Neo Tune with a held MIDI target over a sawtooth voice: the corrected audio.</summary>
        static string TuneScript()
        {
            var v = new ParamValues(NeoBuzz.Tune.Params.Table);
            v.Set(TuneP.Target, 1);
            var e = new TuneEngine(v);
            e.SetSampleRate(48000);
            var o = new List<float>();
            var l = new float[256]; var r = new float[256];
            for (int b = 0; b < 400; b++)
            {
                if (b == 5) { e.MidiNote(57, 100); e.MidiNote(61, 100); }
                if (b == 150) { e.MidiNote(57, 0); e.MidiNote(64, 100); }
                if (b == 250) e.AllNotesOff();
                if (b == 300) e.MidiNote(60, 100);
                for (int i = 0; i < 256; i++) { l[i] = r[i] = (((b * 256 + i) % 200) - 100) / 300f; }
                e.Process(l, r, 256);
                o.AddRange(l);
            }
            return Hash(o.ToArray()) + " " + HeldNotes(e);
        }

        /// <summary>Neo Harmony in Chords mode, notes held and released with the pedal, over a sawtooth voice.</summary>
        static string HarmonyScript()
        {
            var e = new HarmonyEngine(HarmonyRig.Values(x => HarmonyRig.SetRaw(x, "Mode", 1)));
            e.SetSampleRate(48000);
            var o = new List<float>();
            var l = new float[256]; var r = new float[256];
            for (int b = 0; b < 400; b++)
            {
                if (b == 5) { e.MidiNote(0, 48, 90); e.MidiNote(0, 52, 90); e.MidiNote(0, 55, 90); }
                if (b == 100) { e.Sustain(0, 127); e.MidiNote(0, 48, 0); e.MidiNote(0, 52, 0); e.MidiNote(0, 55, 0); }
                if (b == 200) e.Sustain(0, 0);
                if (b == 250) { e.MidiNote(0, 53, 90); e.MidiNote(0, 57, 90); e.MidiNote(0, 60, 90); }
                if (b == 330) e.AllNotesOff();
                for (int i = 0; i < 256; i++) { l[i] = r[i] = (((b * 256 + i) % 200) - 100) / 300f; }
                e.Process(l, r, 256);
                o.AddRange(l); o.AddRange(r);
            }
            return Hash(o.ToArray()) + " " + e.HeldCount;
        }

        /// <summary>Neo Drums' hit columns, tick by tick, into the drums.</summary>
        static string DrumsScript()
        {
            var (e, _) = DrumsTests.Make(velocity: true);
            var pending = new PendingHits(4);
            var rng = new SynthRng(7);
            var o = new List<float>();
            var l = new float[DrumsEngine.MaxBlock]; var r = new float[DrumsEngine.MaxBlock];
            for (int b = 0; b < 300; b++)
            {
                if (b % 6 == 0)
                {
                    int hits = (int)(rng.Next() * 4);
                    for (int h = 0; h < hits; h++) pending.Set((int)(rng.Next() * 4), (int)(rng.Next() * 12), 1 + (int)(rng.Next() * 127));
                    if (rng.Next() < 0.3) pending.Accent();
                    pending.Drain(e, pending.TakeAccent());
                }
                e.Process(l, r, DrumsEngine.MaxBlock);
                o.AddRange(l); o.AddRange(r);
            }
            return Hash(o.ToArray());
        }

        // What the same scripts gave with the locks (the code of CR19's head, run before the change): the ring changes none of it.
        const string NoteInputBefore = "B6891EF55D3C486A7A7AC4048B6548879010386E62E8910A7715D11F7B341122", TuneBefore = "973DD216139F8E34C347DF7D95B2CFEDCCA367D62ECA31DAB2F618C293EBE92C 1", HarmonyBefore = "B8CCE197B27EC4C42B50CCC32D359EE5B6FF7CE2BFAD2E455D6C1BC1C5672421 0", DrumsBefore = "2467C68398240701D8CA1177A7F55E8B7C23A14E0B67662F1CB73F21241D466A";

        [Test]
        public void NullRenderTheNoteMachinesDoWhatTheyDidWithTheLocks()
        {
            string ni = Hash(NoteInputScript()), tu = TuneScript(), ha = HarmonyScript(), dr = DrumsScript();
            string dump = Environment.GetEnvironmentVariable("CR20_DUMP");
            if (!string.IsNullOrEmpty(dump)) File.WriteAllText(dump, $"NoteInput {ni}\nTune {tu}\nHarmony {ha}\nDrums {dr}\n");
            Say($"null render: NoteInput {ni[..16]}, Tune {tu[..16]}, Harmony {ha[..16]}, Drums {dr[..16]}");
            Assert.That(ni, Is.EqualTo(NoteInputBefore), "the notes NoteInput hands the synths: 400 blocks of every kind of note input");
            Assert.That(tu, Is.EqualTo(TuneBefore), "Neo Tune's corrected audio with a MIDI target");
            Assert.That(ha, Is.EqualTo(HarmonyBefore), "Neo Harmony's audio in Chords mode");
            Assert.That(dr, Is.EqualTo(DrumsBefore), "Neo Drums' audio from its hit columns");
        }

        /// <summary>Neo Tune's count of the notes held on its MIDI target (private: read the way the null render reads it, in the code before the ring too).</summary>
        static int HeldNotes(TuneEngine e) => (int)typeof(TuneEngine).GetField("heldCount", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(e);

        static void Say(string s) => TestContext.Out.WriteLine(s);
    }
}
