using NeoBuzz.Amp;
using NeoBuzz.Grain;
using NeoBuzz.Groove;
using NeoBuzz.Machine;
using NeoBuzz.Sampler;
using NeoBuzz.Space;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Fork (AUD2 CR21, MAC-27): the five machines read the song's waves through one SongWaveSource. A wave that throws is asked once per scan, not once per
    /// audio block; the copy is exact; a replaced wave is read again; each machine's class hands its product over as before.
    /// </summary>
    [TestFixture]
    public class SongWaveSourceTests
    {
        const int Block = SongWaveSource.FramesPerBlock;

        static SongWaveSource Source(FakeTable table, int channels = 1, Func<SongWaveSource.Load, object> make = null, Action<SongWaveSource.Channel, object> apply = null,
                                     bool allLayers = false, Func<SongWaveSource.Signature, int, int> limit = null, Action beforeScan = null) =>
            new SongWaveSource(() => table, channels, make ?? (load => load.Left[0]), apply, allLayers, limit, beforeScan, timerMs: Timeout.Infinite);

        /// <summary>One timer scan, then the audio thread's blocks until nothing is left to copy.</summary>
        static void ScanAndPump(SongWaveSource src, int blocks = 64)
        {
            src.Tick();
            for (int i = 0; i < blocks; i++) src.Pump(Block);
            src.Tick();
        }

        // ------------------------------------------------------------------ gate: a wave that throws

        [Test]
        public void ALayerThatThrowsIsAskedOncePerScanNotOncePerAudioBlock()
        {
            var layer = FakeLayer.Ramp(50000);
            layer.ThrowOnRead = true;
            var table = new FakeTable();
            table.Put(1, "boom", layer);
            using var src = Source(table);
            src.Want(0, 1);
            var reads = new List<int>();
            for (int scan = 1; scan <= 4; scan++)
            {
                src.Tick();                                             // a timer scan makes a new copy to fill
                for (int block = 0; block < 500; block++) src.Pump(Block);      // 500 audio blocks
                reads.Add(layer.Reads);
            }
            Assert.That(reads, Is.EqualTo(new[] { 1, 2, 3, 4 }), "GetDataAsFloat calls after each of 4 scans of 500 blocks: one per scan (it was one per block)");
            Assert.That(src.Probe(1, out var product), Is.Not.EqualTo(SongWaveSource.Ready), "nothing is published from a wave that cannot be read");
            Assert.That(product, Is.Null);
        }

        [Test]
        public void AWaveThatThrowsOnceIsReadAgainAndPublished()
        {
            var layer = FakeLayer.Ramp(40000, stereo: true);
            layer.ThrowOnRead = true;
            var table = new FakeTable();
            table.Put(1, "flaky", layer);
            using var src = Source(table, make: load => new[] { load.Left[0], load.Right[0] });
            src.Want(0, 1);
            ScanAndPump(src);                                           // throws, once
            Assert.That(layer.Reads, Is.EqualTo(1));
            layer.ThrowOnRead = false;
            ScanAndPump(src);
            Assert.That(src.Probe(1, out var product), Is.EqualTo(SongWaveSource.Ready), "the next scan reads it again");
            var both = (float[][])product;
            Assert.That(both[0], Is.EqualTo(layer.Left).AsCollection, "left");
            Assert.That(both[1], Is.EqualTo(layer.Right).AsCollection, "right");
            Assert.That(src.StateOf(0), Is.EqualTo(SongWaveSource.Ready));
        }

        [Test]
        public void AProductThatCannotBeBuiltIsAskedOncePerScan()
        {
            var table = new FakeTable();
            table.Put(1, "wave", FakeLayer.Ramp(1000));
            int makes = 0;
            using var src = Source(table, make: load => { makes++; throw new InvalidOperationException("injected"); });
            src.Want(0, 1);
            for (int scan = 1; scan <= 3; scan++)
            {
                ScanAndPump(src);
                for (int i = 0; i < 50; i++) src.Tick();                // more scans than copies: each scan that finds the failed copy makes a new one
            }
            Assert.That(src.Pending, Is.True, "a copy is waiting for the audio thread, not built");
            Assert.That(makes, Is.LessThanOrEqualTo(2 + 3 * 51), "builds are bounded by the scans");
            Assert.That(src.Probe(1, out _), Is.Not.EqualTo(SongWaveSource.Ready));
            // Between scans nothing is asked again.
            int before = makes;
            for (int i = 0; i < 100; i++) src.Pump(Block);
            Assert.That(makes, Is.EqualTo(before), "Pump builds nothing");
        }

        // ------------------------------------------------------------------ the copy

        [Test]
        public void ACopyHasEveryFrameOfEveryChannelAndAllLayersOnRequest()
        {
            var table = new FakeTable();
            var a = FakeLayer.Ramp(40000, stereo: true);
            var b = FakeLayer.Ramp(777, stereo: false, offset: 5);
            b.Root = 3;
            table.Put(1, "layers", a, b);
            using var all = Source(table, make: load => load, allLayers: true);
            using var first = Source(table, make: load => load);
            foreach (var src in new[] { all, first }) { src.Want(0, 1); ScanAndPump(src); }
            all.Probe(1, out var p);
            var load = (SongWaveSource.Load)p;
            Assert.That(load.Left.Length, Is.EqualTo(2), "all layers");
            Assert.That(load.Left[0], Is.EqualTo(a.Left).AsCollection);
            Assert.That(load.Right[0], Is.EqualTo(a.Right).AsCollection);
            Assert.That(load.Left[1], Is.EqualTo(b.Left).AsCollection);
            Assert.That(load.Right[1], Is.Null, "a mono layer has no right channel");
            Assert.That(load.Sig.Root[1], Is.EqualTo(3));
            first.Probe(1, out p);
            Assert.That(((SongWaveSource.Load)p).Left.Length, Is.EqualTo(1), "the first layer only");
        }

        [Test]
        public void TheLimitCutsTheCopyAndABlockIsAllThatPumpCopies()
        {
            var table = new FakeTable();
            table.Put(1, "long", FakeLayer.Ramp(100000));
            using var src = Source(table, limit: (sig, layer) => 30000);
            src.Want(0, 1);
            src.Tick();
            src.Pump(10);
            src.Tick();
            Assert.That(src.Probe(1, out _), Is.Not.EqualTo(SongWaveSource.Ready), "10 frames of 30 000 are not a copy");
            for (int i = 0; i < 5; i++) src.Pump(Block);
            src.Tick();
            src.Probe(1, out var p);
            var left = (float[])p;
            Assert.That(left.Length, Is.EqualTo(30000), "cut at the limit");
            Assert.That(left[29999], Is.EqualTo(29.999f));
        }

        [Test]
        public void PumpAllocatesNothing()
        {
            var table = new FakeTable();
            table.Put(1, "wave", FakeLayer.Ramp(1_000_000, stereo: true));
            using var src = Source(table);
            src.Want(0, 1);
            src.Tick();
            src.Pump(1);                                                // warm the path
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++) src.Pump(Block);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(bytes, Is.EqualTo(0), "bytes 40 blocks of Pump allocated");
            Assert.That(src.Pending, Is.True);
        }

        // ------------------------------------------------------------------ changes

        [Test]
        public void AWaveReplacedWhileCopiedIsReadAgain()
        {
            var table = new FakeTable();
            var old = FakeLayer.Ramp(50000);
            table.Put(1, "old", old);
            using var src = Source(table);
            src.Want(0, 1);
            src.Tick();
            src.Pump(Block);                                            // part way
            old.Raw = new IntPtr(99);                                   // ReBuzz freed the buffer and made another
            int reads = old.Reads;
            for (int i = 0; i < 20; i++) src.Pump(Block);
            Assert.That(old.Reads, Is.EqualTo(reads), "the copy was given up: a freed buffer is never read");
            var fresh = FakeLayer.Ramp(50000, offset: 7);
            table.Put(1, "new", fresh);
            ScanAndPump(src);
            src.Probe(1, out var p);
            Assert.That(((float[])p)[0], Is.EqualTo(0.007f), "the product is the new wave's");
            Assert.That(src.Name(0), Is.EqualTo("new"));
        }

        [Test]
        public void AWaveChangedEventReadsThatSlotAgainAndNoOther()
        {
            var table = new FakeTable();
            table.Put(1, "one", FakeLayer.Ramp(500));
            table.Put(2, "two", FakeLayer.Ramp(500));
            using var src = Source(table, channels: 2);
            src.Want(0, 1);
            src.Want(1, 2);
            ScanAndPump(src);
            Assert.That(src.Probe(1, out _) == SongWaveSource.Ready && src.Probe(2, out _) == SongWaveSource.Ready, "both read");
            Assert.That(src.Pending, Is.False);
            table.Raise(1);                                             // slot 2 changed
            src.Tick();
            Assert.That(src.Pending, Is.True, "slot 2 is read again");
            src.Pump(Block);
            src.Tick();
            table.Raise(5);                                             // some other slot
            src.Tick();
            Assert.That(src.Pending, Is.False, "an unrelated slot's change reads nothing");
        }

        [Test]
        public void AMissingWaveIsMissingAndALeftSlotLetsItsProductGo()
        {
            var table = new FakeTable();
            table.Put(1, "one", FakeLayer.Ramp(500));
            var applied = new List<object>();
            using var src = Source(table, apply: (c, p) => applied.Add(p));
            src.Want(0, 2);
            src.Tick();
            Assert.That(src.Probe(2, out _), Is.EqualTo(SongWaveSource.Missing));
            Assert.That(src.IsMissing(2));
            Assert.That(src.StateOf(0), Is.EqualTo(SongWaveSource.Missing));
            src.Want(0, 1);
            ScanAndPump(src);
            Assert.That(src.StateOf(0), Is.EqualTo(SongWaveSource.Ready));
            Assert.That(applied, Has.Count.EqualTo(1), "handed over once");
            table.Remove(1);
            table.Raise(0);
            src.Tick();
            Assert.That(applied, Has.Count.EqualTo(2), "the product is let go");
            Assert.That(applied[1], Is.Null);
            Assert.That(src.Probe(1, out var gone), Is.EqualTo(SongWaveSource.Missing));
            Assert.That(gone, Is.Null);
            src.Want(0, 0);
            src.Tick();
            Assert.That(src.StateOf(0), Is.EqualTo(SongWaveSource.NotWanted));
            Assert.That(src.Name(0), Is.Null);
        }

        [Test]
        public void ASlotsWantedByTheMachineAtEachScanAreRead()
        {
            var table = new FakeTable();
            table.Put(3, "three", FakeLayer.Ramp(300));
            table.Put(4, "four", FakeLayer.Ramp(300));
            int wanted = 3;
            SongWaveSource src = null;
            src = Source(table, channels: 200, beforeScan: () => { for (int i = 0; i < 200; i++) src[i].Wanted = i + 1 == wanted ? wanted : 0; });
            using (src)
            {
                ScanAndPump(src);
                Assert.That(src.Probe(3, out _), Is.EqualTo(SongWaveSource.Ready));
                wanted = 4;
                ScanAndPump(src);
                Assert.That(src.Probe(4, out _), Is.EqualTo(SongWaveSource.Ready));
                Assert.That(src.Probe(3, out _), Is.EqualTo(SongWaveSource.Loading), "the slot no zone plays any more is let go");
            }
        }

        [Test]
        public void SynchroniseCopiesAndPublishesEverythingWaitingAtOnce()
        {
            var table = new FakeTable();
            table.Put(1, "one", FakeLayer.Ramp(200000, stereo: true));
            using var src = Source(table);
            src.Want(0, 1);
            Assert.That(src.Synchronise(), Is.False, "nothing waits afterwards");
            Assert.That(src.Probe(1, out var p), Is.EqualTo(SongWaveSource.Ready));
            Assert.That(((float[])p).Length, Is.EqualTo(200000));
        }

        [Test]
        public void SynchroniseOnAWaveThatThrowsReadsItTwiceAtMost()
        {
            var layer = FakeLayer.Ramp(1000);
            layer.ThrowOnRead = true;
            var table = new FakeTable();
            table.Put(1, "boom", layer);
            using var src = Source(table);
            src.Want(0, 1);
            Assert.That(src.Synchronise(), Is.True, "the failed copy is still waiting (a render's Busy)");
            Assert.That(layer.Reads, Is.EqualTo(2), "one read per scan; Synchronise scans twice");
        }

        // ------------------------------------------------------------------ the five machines' classes

        [Test]
        public void NeoSpaceAndNeoAmpPublishTheClipWithAVersion()
        {
            var table = new FakeTable();
            var layer = FakeLayer.Ramp(60000, stereo: true);
            table.Put(2, "ir", layer);
            using var space = new SpaceWaves(() => table);
            space.Want(2);
            Assert.That(space.State(2), Is.EqualTo(SpaceWaveState.Loading));
            space.Synchronise();
            var clip = space.Get(2);
            Assert.That(space.State(2), Is.EqualTo(SpaceWaveState.Ready));
            Assert.That(clip.Name, Is.EqualTo("ir"));
            Assert.That(clip.Rate, Is.EqualTo(48000));
            Assert.That(clip.Left.Length, Is.EqualTo(60000));
            Assert.That(clip.Right, Is.EqualTo(layer.Right).AsCollection);
            Assert.That(space.Get(3), Is.Null);
            space.Want(3);
            space.Synchronise();
            Assert.That(space.State(3), Is.EqualTo(SpaceWaveState.Missing));
            Assert.That(space.Get(2), Is.Null, "one slot at a time");

            using var amp = new AmpWaves(() => table);
            table.Put(1, "cab", FakeLayer.Ramp(60000));
            amp.Want(1);
            amp.WantSecond(2);
            amp.Synchronise();
            Assert.That(amp.State(1) == AmpWaveState.Ready && amp.State(2) == AmpWaveState.Ready, "two slots, each on its own channel");
            Assert.That(amp.Get(1).Left.Length, Is.EqualTo(12000 + 64), "at most 250 ms of it (and a little for the margin)");
            Assert.That(amp.Get(2).Right.Length, Is.EqualTo(12000 + 64));
            Assert.That(amp.Get(2).Version, Is.Not.EqualTo(amp.Get(1).Version), "every clip has a version of its own");
            amp.Want(0);
            amp.Synchronise();
            Assert.That(amp.Get(1), Is.Null);
            Assert.That(amp.Get(2), Is.Not.Null);
        }

        [Test]
        public void NeoGrooveReadsTheWaveOnceAndHandsOnAMonoMixdown()
        {
            var table = new FakeTable();
            var layer = FakeLayer.Ramp(20000, stereo: true);
            table.Put(1, "loop", layer);
            var got = new List<GrooveClip>();
            using var groove = new GrooveWaves(() => table, clip => got.Add(clip));
            groove.Want(1);
            groove.Synchronise();
            Assert.That(got, Has.Count.EqualTo(1));
            Assert.That(got[0].Slot, Is.EqualTo(1));
            Assert.That(got[0].Samples.Length, Is.EqualTo(20000));
            Assert.That(got[0].Samples[10], Is.EqualTo(0f), "the mixdown of a layer and its negative");
            table.Raise(0);
            groove.Synchronise();
            Assert.That(got, Has.Count.EqualTo(1), "read once: a wave that changes later changes nothing");
            groove.Want(1);
            groove.Synchronise();
            Assert.That(got, Has.Count.EqualTo(2), "asked for again, it is read again");
            groove.Want(7);
            groove.Synchronise();
            Assert.That(groove.Missing(7));
        }

        [Test]
        public void NeoGrainBuildsASourceAndSaysWhyItIsSilent()
        {
            var table = new FakeTable();
            table.Put(1, "pad", FakeLayer.Ramp(30000));
            int slot = 0;
            GrainSource published = null;
            int publishes = 0;
            using var grain = new GrainWaveSource(() => table, () => slot, s => { published = s; publishes++; });
            grain.Synchronise();
            Assert.That(grain.Status, Is.EqualTo(GrainWaveSource.NotUsed));
            slot = 5;
            grain.Synchronise();
            Assert.That(grain.Status, Is.EqualTo(GrainWaveSource.Empty), "no wave there");
            Assert.That(published, Is.Null);
            slot = 1;
            grain.Synchronise();
            Assert.That(grain.Status, Is.EqualTo(GrainWaveSource.Ready));
            Assert.That(grain.Name, Is.EqualTo("pad"));
            Assert.That(published, Is.Not.Null);
            Assert.That(published.Length, Is.EqualTo(30000));
            slot = 0;
            grain.Synchronise();
            Assert.That(grain.Status, Is.EqualTo(GrainWaveSource.NotUsed));
            Assert.That(published, Is.Null, "the engine lets the wave go");
        }

        [Test]
        public void NeoSamplerFillsTheBankWithEveryLayerAndLetsAnUnplayedSlotGo()
        {
            var table = new FakeTable();
            var a = FakeLayer.Ramp(5000, stereo: true);
            var b = FakeLayer.Ramp(3000);
            var w = table.Put(1, "multi", a, b);
            w.Flags = BuzzGUI.Interfaces.WaveFlags.Loop;
            a.Start = 100; a.End = 4000;
            var bank = new SampleBank();
            int zone = 1;
            using var sampler = new WaveSource(() => table, bank, z => z == 0 ? zone : 0);
            sampler.Synchronise();
            var slot = bank.Get(1);
            Assert.That(slot, Is.Not.Null);
            Assert.That(slot.Layers.Length, Is.EqualTo(2));
            zone = 0;
            sampler.Synchronise();
            Assert.That(bank.Get(1), Is.Null, "a slot no zone plays is let go");
            Assert.That(sampler.NameOf(1), Is.EqualTo("multi"));
        }
    }
}
