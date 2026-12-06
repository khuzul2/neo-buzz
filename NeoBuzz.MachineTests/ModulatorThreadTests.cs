using System.Diagnostics;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// CR7 (MAC-4): a canvas modulator's audio thread never waits for the UI. The bank's gate, held by the UI or the timer,
    /// costs the audio thread nothing.
    /// </summary>
    [TestFixture]
    public class ModulatorThreadTests
    {
        sealed class Port : IModPort
        {
            public int Min => 0;
            public int Max => 1000;
            public int SafeMin => 0;
            public int SafeMax => 1000;
            public int Value;
            public int Get() => Value;
            public void Put(int raw) => Value = raw;
        }

        const double Dt = 64 / 44100.0;

        static ModBank BankWith(Port port, double glide = 0)
        {
            var bank = new ModBank { GlideSeconds = glide };
            var s = bank.Slots[0];
            s.Used = true;
            s.Port = port;
            s.Depth = 50;
            return bank;
        }

        /// <summary>Holds <paramref name="gate"/> on another thread for <paramref name="ms"/> milliseconds; returns once it is held.</summary>
        static Thread Hold(object gate, int ms)
        {
            var held = new ManualResetEventSlim();
            var t = new Thread(() => { lock (gate) { held.Set(); Thread.Sleep(ms); } }) { IsBackground = true };
            t.Start();
            Assert.That(held.Wait(5000), Is.True);
            return t;
        }

        [Test]
        public void TheAudioThreadDoesNotWaitWhenTheUiHoldsTheGate()
        {
            var port = new Port();
            var bank = BankWith(port);
            for (int i = 0; i < 4; i++) bank.Update(1.0, Dt);   // warm: the JIT is not the gate's

            var t = Hold(bank.Gate, 50);
            double worst = 0;
            int writes = 0, calls = 0;
            var held = Stopwatch.StartNew();
            while (held.ElapsedMilliseconds < 40)
            {
                long a = Stopwatch.GetTimestamp();
                writes += bank.Update(0.5, Dt);
                double ms = (Stopwatch.GetTimestamp() - a) * 1000.0 / Stopwatch.Frequency;
                if (ms > worst) worst = ms;
                calls++;
            }
            t.Join();
            TestContext.Out.WriteLine($"CR7 gate held 50 ms: {calls} Update calls, slowest {worst:F4} ms, writes while held {writes}");
            Assert.That(worst, Is.LessThan(1.0), "Update returns in under 1 ms with the gate held");
            Assert.That(writes, Is.EqualTo(0), "a block that finds the gate held writes nothing");
        }

        [Test]
        public void ABlockSkippedForTheGateIsMadeUpByTheNext()
        {
            // Glide 0.1 s over the span: one block alone moves 14.5 of the span 1000; the three skipped blocks and this one move four times that (58).
            var plain = new Port();
            var once = BankWith(plain, 0.1);
            once.Update(1.0, Dt);
            int single = plain.Value;

            var port = new Port();
            var bank = BankWith(port, 0.1);
            var t = Hold(bank.Gate, 60);
            for (int i = 0; i < 3; i++) Assert.That(bank.Update(1.0, Dt), Is.EqualTo(0));
            t.Join();
            Assert.That(bank.Update(1.0, Dt), Is.EqualTo(1));
            TestContext.Out.WriteLine($"CR7 glide after 3 skipped blocks: {port.Value} (one block alone: {single})");
            Assert.That(port.Value, Is.EqualTo(1000 * 4 * Dt / 0.1).Within(1), "the skipped time was not lost");
        }

        [Test]
        public void AnUpdateWithTheGateFreeAllocatesNothing()
        {
            var port = new Port();
            var bank = BankWith(port, 0.03);
            for (int i = 0; i < 64; i++) bank.Update(i % 2, Dt);
            long a = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) bank.Update(i % 2, Dt);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - a;
            TestContext.Out.WriteLine($"CR7 1000 Updates: {bytes} B");
            Assert.That(bytes, Is.EqualTo(0));
        }
    }
}
