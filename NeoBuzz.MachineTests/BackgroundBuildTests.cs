using System.Threading;
using NeoBuzz.Wave;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Fork (AUD2 CR18, MAC-19 and MAC-24): the built-in tables, samples and spectral models are requested without allocating on the
    /// audio thread, a build that throws can't hold "Busy" up for good, and an analysis that ends late leaves a newer one's progress alone.
    /// </summary>
    [TestFixture]
    public class BackgroundBuildTests
    {
        static bool WaitFor(Func<bool> done)
        {
            var end = DateTime.UtcNow.AddSeconds(20);
            while (!done()) { if (DateTime.UtcNow > end) return false; Thread.Sleep(5); }
            return true;
        }

        [Test]
        public void TheFirstRequestOfAnUnbuiltTableAllocatesNothing()
        {
            using var hold = new ManualResetEventSlim(false);
            var builds = new BackgroundBuilds(4, i => hold.Wait());   // builds that stay unfinished through the measurement
            builds.Request(3);                                       // warm the request path itself
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool queued = builds.Request(0);
            bool again = builds.Request(0);
            builds.Request(1);
            builds.Request(2);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            hold.Set();
            Assert.That(queued && !again, "the first request queues the build, the second doesn't");
            Assert.That(bytes, Is.EqualTo(0), "bytes the first requests of unbuilt tables allocated");
            Assert.That(WaitFor(() => builds.Settled(0) && builds.Settled(1) && builds.Settled(2)), "the builds finish");
        }

        [Test]
        public void TheBanksGetAllocatesNothingOnTheFirstUseOfATable()
        {
            // Type initialisation and the first request happen on the first call (a machine's constructor makes it, off the audio thread); then every index's first Get.
            NeoBuzz.Wave.Tables.Get(0); NeoBuzz.DyeEssence.TableBank.Get(0); NeoBuzz.DyeEssence.SampleSources.Get(0); NeoBuzz.DyeEssence.SpectralSources.Get(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i < NeoBuzz.Wave.Tables.Names.Length; i++) { NeoBuzz.Wave.Tables.Get(i); NeoBuzz.DyeEssence.TableBank.Get(i); }
            for (int i = 1; i < NeoBuzz.DyeEssence.SampleSources.Count; i++) { NeoBuzz.DyeEssence.SampleSources.Get(i); NeoBuzz.DyeEssence.SpectralSources.Get(i); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(bytes, Is.EqualTo(0), "bytes the first Get of every table, sample and model allocated");
        }

        [Test]
        public void AFailingBuildIsSettledAndLeavesNothingWaiting()
        {
            var builds = new BackgroundBuilds(3, i => { if (i == 1) throw new InvalidOperationException("injected"); });
            for (int i = 0; i < 3; i++) builds.Request(i);
            Assert.That(WaitFor(() => builds.Settled(0) && builds.Settled(1) && builds.Settled(2)),
                "a failing build leaves the others built and itself settled, so a Busy that waits for 'all settled' ends");
            Assert.That(builds.HasFailed(1) && !builds.HasFailed(0) && !builds.HasFailed(2), "only the failing build is marked failed");
            Assert.That(builds.Request(1), Is.False, "a failed build is not retried on every block");
        }

        [Test]
        public void ABuiltBankReportsAllBuilt()
        {
            for (int i = 0; i < Tables.Names.Length; i++) Tables.GetNow(i);
            Assert.That(Tables.AllBuilt(), "Neo Wave's tables");
            for (int i = 0; i < NeoBuzz.DyeEssence.TableBank.Count; i++) NeoBuzz.DyeEssence.TableBank.GetNow(i);
            Assert.That(NeoBuzz.DyeEssence.TableBank.AllBuilt(), "Dye Essence's tables");
        }

        [Test]
        public void ACancelledAnalysisEndingLateKeepsTheNewerOnesProgress()
        {
            CancellationTokenSource field = null;
            float progress = -1f;
            var a = new CancellationTokenSource();
            field = a; progress = 0f;                 // analysis A starts
            var b = new CancellationTokenSource();
            Interlocked.Exchange(ref field, null)?.Cancel();
            field = b; progress = 0.4f;               // analysis B takes over
            NeoBuzz.DyeEssence.SpectralSources.EndAnalysis(ref field, a, ref progress);   // A finishes late
            Assert.That(progress, Is.GreaterThanOrEqualTo(0f), "A's end leaves B's progress");
            Assert.That(field, Is.SameAs(b), "and B stays the current analysis");
            NeoBuzz.DyeEssence.SpectralSources.EndAnalysis(ref field, b, ref progress);   // B ends
            Assert.That(progress, Is.EqualTo(-1f), "B's own end resets the progress");
            Assert.That(field, Is.Null);
        }

        [Test]
        public void AnAnalysisCancelledWithNoReplacementResetsProgress()
        {
            CancellationTokenSource field = null;
            float progress = 0.7f;
            var a = new CancellationTokenSource();
            field = a;
            Interlocked.Exchange(ref field, null)?.Cancel();   // the slot was cleared
            NeoBuzz.DyeEssence.SpectralSources.EndAnalysis(ref field, a, ref progress);
            Assert.That(progress, Is.EqualTo(-1f));
        }
    }
}
