using System.Reflection;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Wire notes keep their sample offset (CR19, docs/specs/note-wires.md): a note a wire carries at sample 200 of a block sounds 200 samples after one at
    /// sample 0, not at the block's start; the events go in at their offsets, in order; a block with no wire notes renders as it always did.
    /// </summary>
    [TestFixture]
    public class NoteWireOffsetTests
    {
        const int Rate = 48000, Block = 256;

        /// <summary>A synth engine as the machine's Work drives it: <c>Drain(sink, true)</c> at the block's start, then <c>ProcessBlock</c>.</summary>
        sealed class Voice : IBlockRender
        {
            public readonly INoteSink Sink;
            readonly Func<float[], float[], int, bool> process;
            public Voice(INoteSink sink, Func<float[], float[], int, bool> process) { Sink = sink; this.process = process; }
            public bool Render(float[] left, float[] right, int n)
            {
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
                return process(left, right, n);
            }
        }

        static Voice Keys()
        {
            var e = new NeoBuzz.Keys.KeysEngine(new ParamValues(NeoBuzz.Keys.Params.Table));
            e.SetSampleRate(Rate);
            return new Voice(e, e.Process);
        }

        static Voice Poly()
        {
            var e = new NeoBuzz.Poly.PolyEngine(new ParamValues(NeoBuzz.Poly.Params.Table));
            e.SetSampleRate(Rate);
            return new Voice(e, e.Process);
        }

        static Voice Make(string synth) => synth == "Keys" ? Keys() : Poly();

        /// <summary>Renders blocks the way a split-capable Work does: the queued events at the block's start, then the pieces.</summary>
        static float[] Render(Voice v, NoteInput input, int blocks, Action<int> beforeBlock = null)
        {
            var all = new float[blocks * Block];
            var l = new float[Block];
            var r = new float[Block];
            for (int b = 0; b < blocks; b++)
            {
                beforeBlock?.Invoke(b);
                input.Drain(v.Sink, true);
                input.ProcessBlock(v.Sink, v, l, r, Block);
                for (int i = 0; i < Block; i++) all[b * Block + i] = 0.5f * (l[i] + r[i]);
            }
            return all;
        }

        static int Onset(float[] x, float threshold = 1e-5f)
        {
            for (int i = 0; i < x.Length; i++) if (Math.Abs(x[i]) > threshold) return i;
            return -1;
        }

        static int OnsetOfNoteAt(string synth, int offset)
        {
            var v = Make(synth);
            var input = new NoteInput(1);
            var x = Render(v, input, 4, b => { if (b == 0) input.Receive(new[] { NoteMessage.On(offset, 0, 60, 100) }); });
            return Onset(x);
        }

        [TestCase("Keys")]
        [TestCase("Poly")]
        public void NoteOnsAtOffsetsZeroAndTwoHundredSoundTwoHundredSamplesApart(string synth)
        {
            int at0 = OnsetOfNoteAt(synth, 0);
            int at200 = OnsetOfNoteAt(synth, 200);
            Measure.Report($"wire note-ons in one {Block}-sample block: onset at offset 0 = sample {at0}, at offset 200 = sample {at200}, apart {at200 - at0}");
            Assert.That(at0, Is.GreaterThanOrEqualTo(0), "the note at offset 0 sounds");
            Assert.That(at200, Is.GreaterThanOrEqualTo(0), "the note at offset 200 sounds");
            Assert.That(at200 - at0, Is.EqualTo(200).Within(1));
        }

        [TestCase("Keys")]
        [TestCase("Poly")]
        public void ASecondNoteInTheSameBlockChangesNothingBeforeItsOffset(string synth)
        {
            // Both notes in the one block, as an Arp or a Chord sends them: the second one starts where it was sent, not at the block's start.
            var alone = Render(Make(synth), Single(60), 4);
            var input = new NoteInput(1);
            input.Receive(new[] { NoteMessage.On(0, 0, 60, 100), NoteMessage.On(200, 0, 67, 100) });
            var both = Render(Make(synth), input, 4);
            // (An engine that updates its modulation every 16 samples re-chunks at the cut, so the last few samples before it move by rounding only.)
            for (int i = 0; i < 200; i++) Assert.That(both[i], Is.EqualTo(alone[i]).Within(1e-4), $"sample {i}: the first note alone");
            double after = 0;
            for (int i = 200; i < 256; i++) after += Math.Abs(both[i] - alone[i]);
            Assert.That(after, Is.GreaterThan(0), "from sample 200 the second note adds to it");
        }

        static NoteInput Single(int note)
        {
            var input = new NoteInput(1);
            input.Receive(new[] { NoteMessage.On(0, 0, note, 100) });
            return input;
        }

        sealed class Spy : INoteSink, IBlockRender
        {
            public int Position;
            public readonly List<(int At, string What)> Seen = new();
            public void NoteOn(int key, int note, float velocity) => Seen.Add((Position, $"on {note}"));
            public void NoteOff(int key) => Seen.Add((Position, $"off {key - NoteInput.MidiKeyBase}"));
            public void ModWheel(float value) => Seen.Add((Position, $"mod {value:F2}"));
            public void PitchBend(float value) => Seen.Add((Position, $"bend {value:F2}"));
            public void Sustain(bool down) { }
            public void Aftertouch(float value) { }
            public void AllNotesOff(bool hard) { }
            public int Rendered;
            public bool Render(float[] left, float[] right, int n) { Position += n; Rendered += n; return true; }
        }

        [Test]
        public void EventsGoInAtTheirOffsetsInOrderAndTheBlockIsRenderedWholeAcrossTheCuts()
        {
            var spy = new Spy();
            var input = new NoteInput(1);
            input.Receive(new[]
            {
                NoteMessage.On(0, 0, 60, 100),
                NoteMessage.On(37, 0, 64, 100),
                NoteMessage.Off(37, 0, 60),
                new NoteMessage { Offset = 100, Kind = NoteMessageKind.PitchBend, Data2 = 16383 },
                NoteMessage.On(255, 0, 67, 100),
                NoteMessage.On(900, 0, 72, 100),    // past the block's end: with the next block's start, never lost
            });
            var l = new float[Block]; var r = new float[Block];
            input.Drain(spy, true);
            input.ProcessBlock(spy, spy, l, r, Block);
            Assert.That(spy.Rendered, Is.EqualTo(Block), "every sample of the block rendered once");
            Assert.That(spy.Seen.Select(s => (s.At, s.What)), Is.EqualTo(new[]
            {
                (0, "on 60"), (37, "on 64"), (37, "off 60"), (100, "bend 1.00"), (255, "on 67"), (Block, "on 72"),
            }));
        }

        [Test]
        public void WithoutTheSplitEveryWireEventStillGoesInAtTheBlocksStart()
        {
            // A machine that does not split (an effect that plays notes) takes the wire's events as it always did.
            var spy = new Spy();
            var input = new NoteInput(1);
            input.Receive(new[] { NoteMessage.On(0, 0, 60, 100), NoteMessage.On(200, 0, 64, 100) });
            input.Drain(spy);
            Assert.That(spy.Seen.Select(s => s.At), Is.EqualTo(new[] { 0, 0 }));
            Assert.That(input.NextWireOffset, Is.EqualTo(-1), "nothing left over");
        }

        [TestCase("Keys")]
        [TestCase("Poly")]
        public void ABlockWithNoWireNotesRendersBitIdenticalWhateverTheMidiAndTrackNotesDo(string synth)
        {
            // MIDI notes (and everything else but the wire) never split a block: the render is the engine's own, sample for sample.
            var plain = Make(synth);
            var viaInput = Make(synth);
            var input = new NoteInput(2);
            var direct = new float[8 * Block];
            var l = new float[Block]; var r = new float[Block];
            for (int b = 0; b < 8; b++)
            {
                if (b == 0) plain.Sink.NoteOn(NoteInput.MidiKeyBase + 60, 60, 100 / 127f);
                if (b == 3) plain.Sink.NoteOff(NoteInput.MidiKeyBase + 60);
                plain.Render(l, r, Block);
                for (int i = 0; i < Block; i++) direct[b * Block + i] = 0.5f * (l[i] + r[i]);
            }
            var got = Render(viaInput, input, 8, b =>
            {
                if (b == 0) input.MidiNote(0, 60, 100);
                if (b == 3) input.MidiNote(0, 60, 0);
            });
            Assert.That(Onset(direct), Is.GreaterThanOrEqualTo(0), "the control render sounds");
            Assert.That(got, Is.EqualTo(direct), "bit-identical");
        }

        [TestCase("Keys")]
        [TestCase("Poly")]
        public void WireNotesAtOffsetZeroRenderBitIdenticalToTheSameMidiNotes(string synth)
        {
            var viaMidi = Make(synth);
            var inputA = new NoteInput(1);
            var a = Render(viaMidi, inputA, 8, b => { if (b == 0) inputA.MidiNote(0, 60, 100); if (b == 3) inputA.MidiNote(0, 60, 0); });
            var viaWire = Make(synth);
            var inputB = new NoteInput(1);
            var w = Render(viaWire, inputB, 8, b =>
            {
                if (b == 0) inputB.Receive(new[] { NoteMessage.On(0, 0, 60, 100) });
                if (b == 3) inputB.Receive(new[] { NoteMessage.Off(0, 0, 60) });
            });
            Assert.That(w, Is.EqualTo(a), "a wire note at the block's first sample is a MIDI note");
        }

        [Test]
        public void ReceiveNeverWaitsForALockAUiCallerHolds()
        {
            var input = new NoteInput(1);
            var lockField = typeof(NoteInput).GetField("midiLock", BindingFlags.NonPublic | BindingFlags.Instance);
            var gate = lockField.GetValue(input);
            var held = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var ui = new Thread(() => { lock (gate) { held.Set(); release.Wait(); } }) { IsBackground = true };
            ui.Start();
            Assert.That(held.Wait(5000), Is.True);
            try
            {
                var audio = Task.Run(() => input.Receive(new[] { NoteMessage.On(10, 0, 60, 100), NoteMessage.Off(20, 0, 60) }));
                Assert.That(audio.Wait(2000), Is.True, "Receive finished while the UI held the MIDI lock");
            }
            finally { release.Set(); ui.Join(); }
            Assert.That(input.NextWireOffset, Is.EqualTo(10));
        }

        [Test]
        public void AFloodOfWireNotesKeepsEveryNoteOffAndCountsTheDrops()
        {
            var input = new NoteInput(1);
            var spy = new Spy();
            var flood = new NoteMessage[3000];
            for (int i = 0; i < flood.Length; i++) flood[i] = NoteMessage.On(i % 200, 0, i % 128, 100);
            input.Receive(flood);
            Assert.That(input.Dropped, Is.GreaterThan(0), "the flood did not fit");
            var offs = Enumerable.Range(0, 128).Select(n => NoteMessage.Off(250, 0, n)).ToArray();
            long before = input.Dropped;
            input.Receive(offs);
            Assert.That(input.Dropped, Is.EqualTo(before), "every note-off found a place");
            input.Drain(spy);
            Assert.That(spy.Seen.Count(s => s.What.StartsWith("off")), Is.EqualTo(128));
        }
    }
}
