// Fork (docs/specs/studio-mvp.md §3.7): the engine the tests share (one per process, as its
// globals are), started headless in a settings folder of its own, and screenshots.

using System.IO;
using Avalonia.Controls;
using Avalonia.Headless;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    internal static class Studio
    {
        static StudioHost host;

        /// <summary>How many work managers listened for topology changes when the engine had started: the count every test leaves behind.</summary>
        static int baselineListeners;

        /// <summary>The started engine (call on the UI thread, inside an [AvaloniaTest]).</summary>
        public static StudioHost Host
        {
            get
            {
                Next();
                if (host != null) return host;
                string settings = TestTemp.Path("rebuzz-studio-tests-" + System.Environment.ProcessId);
                host = StudioHost.Create(settings, openAudio: false);
                host.Start(_ => { });
                baselineListeners = Listeners(host.Core);
                return host;
            }
        }

        /// <summary>
        /// The browser and the detail panel closed again (P3a): their open state is a setting, kept across windows, and a test
        /// that opened one would start the next test's window with it open.
        /// </summary>
        public static void ResetPanels()
        {
            if (host?.Registry is not { } registry) return;
            registry.Write("DetailOpen", false, "Studio");
            registry.Write(Views.Detail.DetailPanel.HeightKey, Views.Detail.DetailPanel.DefaultHeight, Views.Detail.DetailPanel.RegistrySection);
            registry.Write("DetailPianoRoll", false, "Studio");
            registry.Write("DetailDevice", false, "Studio");
            registry.Write(Views.Detail.DetailPanel.BothKey, false, "Studio");
            registry.Write(Views.Detail.DetailPanel.DeviceHeightKey, Views.Detail.DetailPanel.DefaultDeviceHeight, "Studio");
            registry.Write("ClockMinutes", false, "Studio");
            registry.Write("DetailAudio", false, "Studio");
            registry.Write("DeviceEditor", false, "Studio");
            registry.Write("BrowserOpen", false, "Studio");
        }

        // ------------------------------------------------------------------ work managers and the guard (AUD2 CR12, ENG-14, AGT-19)

        static readonly List<WorkManager> owned = new();
        static readonly List<string> leaks = new();
        static string lastTest;

        /// <summary>A new test asks for the engine: the test before it is checked (see <see cref="StudioGuard"/>).</summary>
        static void Next()
        {
            string id = NUnit.Framework.TestContext.CurrentContext?.Test?.FullName;
            if (id == null || id == lastTest) return;
            string before = lastTest;
            lastTest = id;
            if (before == null || host?.Core == null) return;
            var found = StudioGuard.Check(host.Core, before);
            lock (leaks) leaks.AddRange(found);
            foreach (var l in found) NUnit.Framework.TestContext.Progress.WriteLine("[studio-guard] " + l);
        }

        /// <summary>The end of the run: the last test checked, and everything the tests left.</summary>
        internal static List<string> FinishRun()
        {
            lock (leaks)
            {
                if (host?.Core != null && lastTest != null) leaks.AddRange(StudioGuard.Check(host.Core, lastTest));
                lastTest = null;
                return new List<string>(leaks);
            }
        }

        /// <summary>The guard on the test running now: what it has left so far (put back), for the guard's own test.</summary>
        internal static List<string> CheckNow() => StudioGuard.Check(Host.Core, "this test");

        /// <summary>
        /// A work manager a test made: let go (stopped, so it no longer listens to the engine's PrebuildWorkOrder) when the test ends, by
        /// <see cref="StudioGuard"/>. Every <c>new WorkManager</c> in these tests goes through here (or <see cref="Live"/>): one left subscribed
        /// stays alive with its cached order and every machine in it, and each later topology change rebuilds it.
        /// </summary>
        public static WorkManager Own(WorkManager manager)
        {
            lock (owned) owned.Add(manager);
            return manager;
        }

        /// <summary>A manager a fixture keeps between calls (a static): <paramref name="current"/> while it is running, else a new one that is owned.</summary>
        public static WorkManager Live(WorkManager current, System.Func<WorkManager> make) => current is { IsStopped: false } ? current : Own(make());

        /// <summary>How many work managers listen for topology changes.</summary>
        internal static int Listeners(ReBuzzCore core) => core.PrebuildWorkOrder?.GetInvocationList().Length ?? 0;

        /// <summary>The count of listeners at the engine's start (the guard's expectation after every test), or -1 before the engine has started.</summary>
        internal static int BaselineListeners => host == null ? -1 : baselineListeners;

        /// <summary>The engine, if a test has started it; null before (the guard has nothing to check then).</summary>
        internal static ReBuzzCore StartedCore => host?.Core;

        /// <summary>Stops the work managers the tests made, and says how many it let go.</summary>
        internal static int ReleaseManagers()
        {
            WorkManager[] all;
            lock (owned) { all = owned.ToArray(); owned.Clear(); }
            foreach (var m in all) m.Dispose();
            return all.Length;
        }

        /// <summary>Where screenshots go: SCREENSHOTS_DIR, else beside the tests.</summary>
        public static string ScreenshotFolder
        {
            get
            {
                string dir = System.Environment.GetEnvironmentVariable("SCREENSHOTS_DIR") ?? Path.Combine(System.AppContext.BaseDirectory, "screenshots");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>
        /// Runs <paramref name="putBack"/> when the test ends, passed or failed: <c>using var restore = Studio.AfterTest(PutBack);</c>
        /// as the test's first statement, where a fixture would have had a [TearDown] put back the global state its tests
        /// change (pickers, responders, hooks, the transport, the safety settings). Avalonia.Headless.NUnit (12.1.4) runs
        /// an [AvaloniaTest]'s TearDown only after the test method returns, so a failed test skipped it, and the next tests
        /// started from what it left (AudioHygieneTests' Looping in ExitTests, PR #94). It runs after the test's own
        /// finally blocks, as the TearDown did.
        /// </summary>
        public static System.IDisposable AfterTest(System.Action putBack) => new PutBack(putBack);

        sealed class PutBack(System.Action action) : System.IDisposable
        {
            bool done;

            public void Dispose()
            {
                if (done) return;
                done = true;
                action();
            }
        }

        /// <summary>
        /// A new song when the test ends, passed or failed: <c>using var _ = Studio.NewSongAfter();</c> as the first statement of a test that
        /// opens or saves a song (its name, its tempo and its transport stay otherwise: <see cref="StudioGuard"/> names such a test).
        /// </summary>
        public static System.IDisposable NewSongAfter() => AfterTest(() =>
        {
            var core = Host.Core;
            core.Modified = false;
            core.ExecuteCommand(BuzzGUI.Interfaces.BuzzCommand.NewFile);
        });

        /// <summary>Draws the window and saves it as name.png; returns the path.</summary>
        public static string Screenshot(TopLevel window, string name)
        {
            var frame = window.CaptureRenderedFrame();
            Assert.That(frame, Is.Not.Null, "the window drew");
            string path = Path.Combine(ScreenshotFolder, name + ".png");
            frame!.Save(path);
            return path;
        }
    }
}
