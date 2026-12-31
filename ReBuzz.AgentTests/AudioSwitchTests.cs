using ReBuzz.Agent;
using ReBuzz.Agent.App;
using ReBuzz.Agent.Mcp;

namespace ReBuzz.AgentTests
{
    /// <summary>
    /// The way back audio_set has, shared with Preferences ▸ Audio on Windows (docs/specs/ux-overhaul.md P6, decision 3): a device that
    /// doesn't open or produces no audio is replaced by the one that worked, and the reason is told.
    /// </summary>
    [TestFixture]
    public class AudioSwitchTests
    {
        sealed class Rig : IAudioControl
        {
            public string Open = "ASIO Good";
            public HashSet<string> Silent = new(), Refuses = new();
            public List<string> Applied = new();
            public long Played;
            public AudioConfig Config = new("ASIO Good", 256, 0);
            public IReadOnlyList<int> Buffers { get; } = new[] { 256 };
            public IReadOnlyList<int> Rates { get; } = new[] { 0 };
            public AudioState Status()
            {
                if (!Silent.Contains(Open)) Played += 12000;
                return new AudioState(true, Open, null, 256, 48000, 5, 0, 0, Played, "test", false);
            }
            public IReadOnlyList<AudioDeviceInfo> Devices() => new List<AudioDeviceInfo>();
            public AudioConfig Current() => Config;
            public void Apply(AudioConfig config)
            {
                Applied.Add(config.Device);
                if (Refuses.Contains(config.Device)) throw new ToolError($"{config.Device} did not open.");
                Open = config.Device;
                Config = config;
            }
        }

        static Task<object?> Inline(Func<object?> work, CancellationToken ct) => Task.FromResult(work());

        [SetUp]
        public void Quick()
        {
            AudioSwitch.FlowTimeout = TimeSpan.FromMilliseconds(300);
            AudioSwitch.Settle = TimeSpan.FromMilliseconds(100);
            AudioSwitch.Poll = TimeSpan.FromMilliseconds(10);
        }

        [TearDown]
        public void Slow()
        {
            AudioSwitch.FlowTimeout = TimeSpan.FromSeconds(10);
            AudioSwitch.Settle = TimeSpan.FromSeconds(1.5);
            AudioSwitch.Poll = TimeSpan.FromMilliseconds(100);
        }

        [Test]
        public async Task ADeviceThatPlaysStays()
        {
            var rig = new Rig();
            var done = await AudioSwitch.Apply(rig, Inline, rig.Config, new AudioConfig("WASAPI: Shared", 256, 0), default);
            Assert.That(done.Applied, Is.True);
            Assert.That(done.Reverted, Is.False);
            Assert.That(rig.Open, Is.EqualTo("WASAPI: Shared"));
        }

        [Test]
        public async Task CancellingWhileTheNewSettingsAreWatchedPutsThePreviousOnesBack()
        {
            AudioSwitch.Settle = TimeSpan.FromSeconds(30);      // the watch is still running when the cancel comes
            var rig = new Rig();
            var previous = rig.Config;
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(TimeSpan.FromMilliseconds(80));
            Assert.ThrowsAsync<TaskCanceledException>(async () =>
                await AudioSwitch.Apply(rig, Inline, previous, new AudioConfig("WASAPI: Shared", 256, 0), cts.Token));
            Assert.That(rig.Applied, Is.EqualTo(new[] { "WASAPI: Shared", "ASIO Good" }), "the new settings, then Apply(previous)");
            Assert.That(rig.Open, Is.EqualTo("ASIO Good"));
        }

        [Test]
        public async Task ADeviceThatProducesNoAudioIsReplacedByThePreviousOneAndTheReasonIsTold()
        {
            var rig = new Rig { Silent = { "WASAPI: Exclusive (other apps go silent)" } };
            var previous = rig.Config;
            var done = await AudioSwitch.Apply(rig, Inline, previous, new AudioConfig("WASAPI: Exclusive (other apps go silent)", 256, 0), default);
            Assert.That(done.Applied, Is.False);
            Assert.That(done.Reverted, Is.True);
            Assert.That(done.Reason, Does.Contain("No audio flowed"));
            Assert.That(rig.Open, Is.EqualTo("ASIO Good"), "the one that worked is back");
            Assert.That(rig.Applied, Is.EqualTo(new[] { "WASAPI: Exclusive (other apps go silent)", "ASIO Good" }));
        }

        [Test]
        public async Task ADeviceThatDoesNotOpenIsReplacedByThePreviousOne()
        {
            var rig = new Rig { Refuses = { "ASIO Broken" } };
            var done = await AudioSwitch.Apply(rig, Inline, rig.Config, new AudioConfig("ASIO Broken", 256, 0), default);
            Assert.That(done.Reverted, Is.True);
            Assert.That(done.Reason, Does.Contain("ASIO Broken did not open"));
            Assert.That(rig.Open, Is.EqualTo("ASIO Good"));
        }

        [Test]
        public async Task ConcurrentAppliesCancelSupersededAttemptsWithoutInterleavingOrWaitingFullTimeout()
        {
            // Simulate a 10 s silent timeout on the first plug event so any non-cancelling queue would stall for 10 s.
            AudioSwitch.FlowTimeout = TimeSpan.FromSeconds(10);
            AudioSwitch.Settle = TimeSpan.FromMilliseconds(60);
            AudioSwitch.Poll = TimeSpan.FromMilliseconds(10);

            int activeCalls = 0, maxConcurrentEngineCalls = 0;
            var firstWatching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rig = new Rig { Silent = { "WASAPI: Silent 1", "WASAPI: Silent 2" } };
            var initial = rig.Config;

            Task<object?> TrackedRun(Func<object?> work, CancellationToken ct)
            {
                int now = Interlocked.Increment(ref activeCalls);
                int prevMax;
                while ((prevMax = maxConcurrentEngineCalls) < now && Interlocked.CompareExchange(ref maxConcurrentEngineCalls, now, prevMax) != prevMax) { }
                try
                {
                    var res = work();
                    if (rig.Open == "WASAPI: Silent 1")
                        firstWatching.TrySetResult();
                    return Task.FromResult(res);
                }
                finally
                {
                    Interlocked.Decrement(ref activeCalls);
                }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var t1 = AudioSwitch.Apply(rig, TrackedRun, initial, new AudioConfig("WASAPI: Silent 1", 256, 0), default);
            await firstWatching.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(25); // let t1 enter its Poll wait

            // Rapid burst: t2 (also silent, passing unverified Current()) immediately followed by t3 (working device).
            var t2 = AudioSwitch.Apply(rig, TrackedRun, rig.Current(), new AudioConfig("WASAPI: Silent 2", 256, 0), default);
            var t3 = AudioSwitch.Apply(rig, TrackedRun, rig.Current(), new AudioConfig("WASAPI: Headphones", 256, 0), default);

            var results = await Task.WhenAll(t1, t2, t3).WaitAsync(TimeSpan.FromSeconds(5));
            sw.Stop();

            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "superseded 10 s silent switch was canceled promptly");
            Assert.That(maxConcurrentEngineCalls, Is.EqualTo(1), "engine calls never overlapped");
            Assert.That(results[0].Applied, Is.False);
            Assert.That(results[2].Applied, Is.True);
            Assert.That(results[2].Reverted, Is.False);
            Assert.That(rig.Open, Is.EqualTo("WASAPI: Headphones"));
        }

        [Test]
        public async Task SupersededChainThatEndsInFailureRevertsToLastVerifiedDevice()
        {
            AudioSwitch.FlowTimeout = TimeSpan.FromSeconds(10);
            AudioSwitch.Settle = TimeSpan.FromMilliseconds(50);
            AudioSwitch.Poll = TimeSpan.FromMilliseconds(10);

            var firstWatching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rig = new Rig
            {
                Silent = { "WASAPI: Unverified" },
                Refuses = { "ASIO Broken" },
            };
            var verifiedGood = rig.Config; // "ASIO Good"

            Task<object?> Run(Func<object?> work, CancellationToken ct)
            {
                var res = work();
                if (rig.Open == "WASAPI: Unverified")
                    firstWatching.TrySetResult();
                return Task.FromResult(res);
            }

            var t1 = Task.Run(() => AudioSwitch.Apply(rig, Run, verifiedGood, new AudioConfig("WASAPI: Unverified", 256, 0), default));
            await firstWatching.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(25);

            // Second caller reads rig.Current() while "WASAPI: Unverified" is open, then tries "ASIO Broken".
            var unverifiedCurrent = rig.Current();
            Assert.That(unverifiedCurrent.Device, Is.EqualTo("WASAPI: Unverified"));
            var t2 = Task.Run(() => AudioSwitch.Apply(rig, Run, unverifiedCurrent, new AudioConfig("ASIO Broken", 256, 0), default));

            var results = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(results[1].Applied, Is.False);
            Assert.That(results[1].Reverted, Is.True);
            Assert.That(rig.Open, Is.EqualTo("ASIO Good"), "reverted all the way back to the verified working device, not the unverified intermediate one");
        }
    }
}
