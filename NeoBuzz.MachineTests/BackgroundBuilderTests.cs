using System.Threading;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Fork (AUD2 CR21, MAC-27): Neo Amp's, Neo Space's and Dye Essence's background threads are one BackgroundBuilder: a kick runs the work of every live
    /// engine on one thread, a failing engine leaves the others and the thread alone, an engine nobody holds is dropped, and a kick allocates nothing.
    /// </summary>
    [TestFixture]
    public class BackgroundBuilderTests
    {
        sealed class Engine
        {
            public int Runs, Threads;
            public int ThreadId;
            public bool Throw;
        }

        static bool WaitFor(Func<bool> done)
        {
            var end = DateTime.UtcNow.AddSeconds(20);
            while (!done()) { if (DateTime.UtcNow > end) return false; Thread.Sleep(2); }
            return true;
        }

        static BackgroundBuilder<Engine> Make() => new BackgroundBuilder<Engine>("test builder", e =>
        {
            e.ThreadId = Environment.CurrentManagedThreadId;
            Interlocked.Increment(ref e.Runs);
            if (e.Throw) throw new InvalidOperationException("injected");
        });

        [Test]
        public void AKickRunsTheWorkOfEveryRegisteredEngineOnOneThreadOfItsOwn()
        {
            var builder = Make();
            var a = new Engine();
            var b = new Engine();
            builder.Register(a);
            builder.Register(b);
            builder.Kick();
            Assert.That(WaitFor(() => Volatile.Read(ref a.Runs) >= 1 && Volatile.Read(ref b.Runs) >= 1), "both engines' work ran");
            Assert.That(a.ThreadId, Is.EqualTo(b.ThreadId), "on one thread");
            Assert.That(a.ThreadId, Is.Not.EqualTo(Environment.CurrentManagedThreadId), "not the caller's");
            int before = a.Runs;
            builder.Kick();
            Assert.That(WaitFor(() => Volatile.Read(ref a.Runs) > before), "every kick runs it again");
        }

        [Test]
        public void AnEngineThatThrowsLeavesTheOthersAndTheThreadAlone()
        {
            var builder = Make();
            var bad = new Engine { Throw = true };
            var good = new Engine();
            builder.Register(bad);
            builder.Register(good);
            for (int i = 1; i <= 3; i++)
            {
                builder.Kick();
                int want = i;
                Assert.That(WaitFor(() => Volatile.Read(ref good.Runs) >= want), $"kick {i} reached the good engine after the bad one threw");
            }
            Assert.That(bad.Runs, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void AnEngineNobodyHoldsIsDropped()
        {
            var builder = Make();
            var weak = Register(builder);
            var keeper = new Engine();
            builder.Register(keeper);
            for (int i = 0; i < 3 && weak.TryGetTarget(out _); i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            Assert.That(weak.TryGetTarget(out _), Is.False, "the builder holds engines weakly");
            builder.Kick();
            Assert.That(WaitFor(() => Volatile.Read(ref keeper.Runs) >= 1), "the others still run");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference<Engine> Register(BackgroundBuilder<Engine> builder)
        {
            var e = new Engine();
            builder.Register(e);
            return new WeakReference<Engine>(e);
        }

        [Test]
        public void AKickAllocatesNothing()
        {
            var builder = Make();
            builder.Register(new Engine());
            builder.Kick();                                              // warm the path
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) builder.Kick();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(bytes, Is.EqualTo(0), "bytes 1000 kicks allocated");
        }

        [Test]
        public void TheThreeBuildersAreTheSharedOne()
        {
            // The builders are one class: the engines' own files hold no thread, lock or wake-up of their own.
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "Machines", "NeoAmp"))) root = Path.GetDirectoryName(root);
            foreach (var file in new[] { "NeoAmp/Engine/AmpEngine.cs", "NeoSpace/Engine/SpaceEngine.cs", "DyeEssence/Engine/FxRack.cs" })
            {
                var text = File.ReadAllText(Path.Combine(root, "Machines", file));
                Assert.That(text, Does.Contain("BackgroundBuilder<"), file);
                Assert.That(text, Does.Not.Contain("new Thread("), file + " starts no thread of its own");
                Assert.That(text, Does.Not.Contain("ManualResetEventSlim"), file + " holds no wake-up of its own");
            }
        }
    }
}
