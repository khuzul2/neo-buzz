// Fork (docs/specs/studio-mvp.md S7): Preferences, headless. Each page renders (a screenshot each)
// and its settings round-trip: chosen on the page, written to the settings, shown again when the
// window opens anew. The audio device choice writes the registry and reopens the device; MIDI
// devices open and follow plugging (a stand-in MIDI backend); sync and the generic [BuzzSetting]
// pages change the engine's settings.

using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using ReBuzz.Audio;
using ReBuzz.Audio.Engine;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Midi;
using ReBuzz.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;

namespace ReBuzz.Studio.Tests
{
    public class PreferencesTests
    {
        static StudioHost Host => Studio.Host;

        static void Settle(Window window = null)
        {
            Dispatcher.UIThread.RunJobs();
            window?.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        [AvaloniaTest]
        public void TheAutoWarpPreferenceIsThreeWayAndShowsTheDefaultsForToGrid()
        {
            var was = ReBuzz.Core.Clips.AutoWarpPolicy.Mode;
            try
            {
                var prefs = Open("Audio");
                var page = prefs.Page<AudioPage>();
                Assert.That(page.AutoWarpButtons.Select(b => (string)b.Content), Is.EqualTo(new[] { "Off", "Follow the beat", "To grid" }));
                Assert.That(page.AutoWarpButtons.Select(b => b.IsChecked == true).Count(x => x), Is.EqualTo(1), "one mode is on");
                page.AutoWarpButtons[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Primitives.ToggleButton.ClickEvent));
                Assert.That(ReBuzz.Core.Clips.AutoWarpPolicy.Mode, Is.EqualTo(ReBuzz.Core.Clips.AutoWarpMode.Grid));
                Assert.That(page.AutoWarpButtons.Select(b => b.IsChecked == true), Is.EqualTo(new[] { false, false, true }));
                page.AutoWarpButtons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Primitives.ToggleButton.ClickEvent));
                Assert.That(ReBuzz.Core.Clips.AutoWarpPolicy.Mode, Is.EqualTo(ReBuzz.Core.Clips.AutoWarpMode.Off));
                Close(prefs);
            }
            finally { ReBuzz.Core.Clips.AutoWarpPolicy.Mode = was; ReBuzz.Core.Clips.AutoWarpPolicy.Save(); }
        }

        [AvaloniaTest]
        public void EveryPageTitleIsItsSidebarNameAndTheRestoreButtonNamesThePage()
        {
            var prefs = Open("General");
            try
            {
                var sidebar = prefs.GetVisualDescendants().OfType<TabItem>().Select(t => ((TextBlock)t.Header!).Text).ToList();
                Assert.That(sidebar, Is.EqualTo(prefs.Pages.Select(p => p.Title).ToList()), "the sidebar lists the pages by their titles");
                foreach (var page in prefs.Pages)
                {
                    prefs.ShowPage(page.Title);
                    Settle(prefs);
                    Assert.That(page.TitleBlock, Is.Not.Null, page.Title + " has a title");
                    Assert.That(page.TitleBlock.Text, Is.EqualTo(page.Title), "the page's title is its sidebar name");
                    Assert.That(page.GetVisualDescendants().OfType<TextBlock>().First().Text, Is.EqualTo(page.Title), page.Title + ": the title is the first thing on the page");
                    Assert.That(prefs.RestoreButton.Content, Is.EqualTo("Restore " + page.Title + " Defaults"));
                }
            }
            finally { Close(prefs); }
        }

        static PreferencesWindow Open(string page)
        {
            var prefs = PreferencesWindow.Open(Host, page);
            Assert.That(prefs, Is.Not.Null);
            Assert.That(prefs.Selected?.Title, Is.EqualTo(page));
            Settle(prefs);
            return prefs;
        }

        static void Close(PreferencesWindow prefs)
        {
            prefs.Close();
            Settle();
            Assert.That(PreferencesWindow.Current, Is.Null);
        }

        // Not a [TearDown]: each test runs it when it ends, failed or not (Studio.AfterTest).
        public void CloseWhatIsOpen()
        {
            PreferencesWindow.Current?.Close();
            AudioPage.OutputSource = null;
            AudioPage.InputSource = null;
            AudioPage.ReopenHook = null;
            Settle();
        }

        // ------------------------------------------------------------------ Audio

        [AvaloniaTest]
        public void AudioChoicesWriteTheRegistryAndReopenTheDevice()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var registry = Host.Registry;
            const string monitors = "PortAudio: Studio Monitors (Core Audio)", mic = "PortAudio: Studio Mic (Core Audio)";
            AudioPage.OutputSource = () => new[] { "PortAudio: default", monitors };
            AudioPage.InputSource = () => new[] { mic };
            var reopened = new List<string>();
            AudioPage.ReopenHook = reopened.Add;
            try
            {
                var prefs = Open("Audio");
                var page = prefs.Page<AudioPage>();
                Assert.That(page.OutputBox.ItemCount, Is.EqualTo(2));
                Assert.That(page.OutputBox.SelectedIndex, Is.EqualTo(0), "nothing saved: the first device, as the engine falls back to");
                Studio.Screenshot(prefs, "prefs-audio");

                page.OutputBox.SelectedIndex = 1;
                Assert.That(registry.Read("AudioDriver", "", "Settings"), Is.EqualTo(monitors));
                Assert.That(reopened, Is.EqualTo(new[] { monitors }), "the chosen device opens");
                page.InputBox.SelectedIndex = 2;            // None, Default input, then the devices
                Assert.That(registry.Read("Input", "", PortAudioDriver.Section), Is.EqualTo(mic));
                page.RateBox.SelectedIndex = 2;
                Assert.That(registry.Read("SampleRate", 0, PortAudioDriver.Section), Is.EqualTo(48000));
                page.BufferBox.SelectedIndex = 2;
                Assert.That(registry.Read("BufferSize", 0, PortAudioDriver.Section), Is.EqualTo(128));
                page.ThreadsBox.SelectedIndex = 1;
                Assert.That(registry.Read("AudioThreads", 0, "Settings"), Is.EqualTo(2));
                page.AlgorithmBox.SelectedIndex = 2;
                Assert.That(registry.Read("WorkAlgorithm", 0, "Settings"), Is.EqualTo(2));
                Assert.That(reopened.Count, Is.EqualTo(6), "each choice opens the device again, which then reads it");
                Assert.That(reopened.Distinct(), Is.EqualTo(new[] { monitors }));
                Close(prefs);

                // Opened again, the page shows what was saved.
                prefs = Open("Audio");
                page = prefs.Page<AudioPage>();
                Assert.That(page.OutputBox.SelectedIndex, Is.EqualTo(1));
                Assert.That(page.InputBox.SelectedItem, Is.EqualTo("Studio Mic"), "the device only: no driver prefix, no host API");
                Assert.That(page.RateBox.SelectedItem, Is.EqualTo("48000 Hz"));
                Assert.That((string)page.BufferBox.SelectedItem, Does.StartWith("128 frames"));
                Assert.That(page.ThreadsBox.SelectedItem, Is.EqualTo("2"));
                Assert.That(page.AlgorithmBox.SelectedItem, Is.EqualTo("Threads"));
                Assert.That(reopened.Count, Is.EqualTo(6), "showing the page changes nothing");

                // A saved device that isn't there now is still shown, as not connected.
                registry.Write("AudioDriver", "PortAudio: Unplugged (Core Audio)", "Settings");
                page.Show();
                Assert.That(page.OutputBox.SelectedItem, Is.EqualTo("Unplugged (offline)"));
                Studio.Screenshot(prefs, "prefs-audio-chosen");
            }
            finally
            {
                foreach (var key in new[] { "AudioDriver", "AudioThreads", "WorkAlgorithm" }) registry.DeleteCurrentUserValue(key, "Settings");
                foreach (var key in new[] { "Input", "SampleRate", "BufferSize" }) registry.DeleteCurrentUserValue(key, PortAudioDriver.Section);
            }
        }

        /// <summary>Where PortAudio is (Linux CI has a null sink, the Mac job a device): the device really opens.</summary>
        [AvaloniaTest]
        public void RestartAudioOpensTheDeviceForReal()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            Assume.That(PortAudio.Available, "PortAudio isn't installed here");
            var core = Host.Core;
            // What opening a device changes in the shared engine, put back after: the rate, and the
            // output latency launches and takes are timed by (the Session View's tests expect none).
            int rate = core.SelectedAudioDriverSampleRate;
            int latency = core.OutputLatencySamples;
            var window = new MainWindow(Host) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                var prefs = Open("Audio");
                var page = prefs.Page<AudioPage>();
                Assume.That(page.OutputBox.ItemCount, Is.GreaterThan(0), "no PortAudio output device here");
                page.Reopen();
                Settle(prefs);
                // A listed device that doesn't open (in use, or a sink with no sound card) fails here only where it must open (CI);
                // anywhere else the test says so and stops (AUD2 CR11, AGT-34).
                Assume.That(core.AudioEngine.SelectedOutDevice != null || !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("CI")),
                    "the listed output device didn't open here");
                Assert.That(core.AudioEngine.SelectedOutDevice, Is.Not.Null, "the device opened");
                page.Show();
                Assert.That(page.StatusText, Does.StartWith("Playing through ").And.Not.Contain("PortAudio"));
                Studio.Screenshot(prefs, "prefs-audio-open");
                Close(prefs);

                // The status line names the device; the engine's load shows from the second measure, once the
                // device has played between the two (its time is real time): measured until it shows, up to 30 s.
                for (var until = System.DateTime.UtcNow.AddSeconds(30); window.CpuLoad == null && System.DateTime.UtcNow < until;)
                {
                    for (int t = 0; t < 10; t++) window.RefreshNow();     // a measure every tenth refresh, as the window's timer
                    System.Threading.Thread.Sleep(50);
                }
                window.RefreshNow();
                Assert.That(window.StatusText, Does.Not.Contain("PortAudio"), "the status line shows the device, not the driver");
                Assert.That(window.CpuLoad, Is.Not.Null);
                Assert.That(window.StatusText, Does.Contain("CPU "));
            }
            finally
            {
                core.AudioEngine.FinalStop();
                core.AudioEngine.ReleaseAudioDriver();
                core.SelectedAudioDriverSampleRate = rate;
                core.OutputLatencySamples = latency;
                Host.Registry.DeleteCurrentUserValue("AudioDriver", "Settings");
                window.Close();
                Settle();
            }
        }

        // ------------------------------------------------------------------ Reopening can't hang (AUD2 CR11, #315)

        /// <summary>Reopens per work algorithm: 200 on the Mac, where the Studio tests have a job of their own (CR31, #335) and a device opens fast; 30 elsewhere (a Linux device takes about 2 s to open).</summary>
        static readonly int ReopenCount = System.OperatingSystem.IsMacOS() ? 200 : 30;

        /// <summary>ENG-8: <see cref="ReopenCount"/> reopens of the playing device with each work algorithm (0, 1 and 2, one test each); none hangs.</summary>
        [AvaloniaTest]
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ReopensWhilePlayingNeverHang(int alg)
        {
            int reopens = ReopenCount;
            Assume.That(PortAudio.Available, "PortAudio isn't installed here");
            var core = Host.Core;
            var engine = core.AudioEngine;
            var registry = Host.Registry;
            int rate = core.SelectedAudioDriverSampleRate, latency = core.OutputLatencySamples;
            bool playing = core.Playing;
            int algorithm = registry.Read("WorkAlgorithm", 1, "Settings");
            using var restore = Studio.AfterTest(() =>
            {
                engine.FinalStop();
                engine.ReleaseAudioDriver();
                lock (ReBuzzCore.AudioLock) core.Playing = playing;
                registry.Write("WorkAlgorithm", algorithm, "Settings");
                core.SelectedAudioDriverSampleRate = rate;
                core.OutputLatencySamples = latency;
                registry.DeleteCurrentUserValue("AudioDriver", "Settings");
            });
            var devices = engine.AudioDevices().Where(d => d.Type == AudioEngine.AudioOutType.PortAudio).ToList();
            Assume.That(devices.Count, Is.GreaterThan(0), "no PortAudio output device here");
            string device = devices[0].Name;
            engine.CreateAudioOut(device, play: true);
            Assume.That(engine.SelectedOutDevice != null || !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("CI")),
                "the listed output device didn't open here");
            Assert.That(engine.SelectedOutDevice, Is.Not.Null, "the device opened");
            lock (ReBuzzCore.AudioLock) core.Playing = true;

            {
                registry.Write("WorkAlgorithm", alg, "Settings");
                int opened = 0;
                var work = System.Threading.Tasks.Task.Run(() =>
                {
                    for (int i = 0; i < reopens; i++)
                    {
                        engine.CreateAudioOut(device, play: true);
                        if (engine.SelectedOutDevice != null) opened++;
                    }
                });
                // The engine reopens on a thread of its own and the UI thread is kept free (CreateAudioOut asks it to stop the driver).
                var until = System.DateTime.UtcNow.AddMinutes(10);
                while (!work.IsCompleted && System.DateTime.UtcNow < until) { Settle(); System.Threading.Thread.Sleep(5); }
                Assert.That(work.IsCompleted, Is.True, $"{reopens} reopens with algorithm {alg} finished (none hangs)");
                work.GetAwaiter().GetResult();
                Assert.That(opened, Is.EqualTo(reopens), $"algorithm {alg}: the device opened every time");
                TestContext.Progress.WriteLine($"CR11 reopen gate: algorithm {alg}: {reopens} reopens, {opened} opened");
            }
        }

        /// <summary>ENG-19: a render loop (BeginBlock under AudioLock) while the device's input is rebuilt, with and without input, doesn't throw.</summary>
        [AvaloniaTest]
        public void ARenderLoopWhileTheInputIsReconfiguredDoesNotThrow()
        {
            var input = new EngineInput { ConfigureGate = ReBuzzCore.AudioLock };   // as the engine sets it
            input.Configure(2, new[] { "L", "R" }, 48000, 0);
            Exception thrown = null;
            long blocks = 0;
            using var stop = new System.Threading.CancellationTokenSource();
            var render = new System.Threading.Thread(() =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        lock (ReBuzzCore.AudioLock)
                        {
                            input.BeginBlock(256);
                            for (int c = 0; c < 4; c++) _ = input.Channel(c)[0];
                        }
                        System.Threading.Interlocked.Increment(ref blocks);
                    }
                }
                catch (Exception e) { thrown = e; }
            }) { IsBackground = true };
            render.Start();
            var samples = new float[512];
            for (int i = 0; i < 20000 && thrown == null; i++)
            {
                input.Configure(i % 3 == 0 ? 0 : 2 + i % 2, new[] { "L", "R", "C" }, 48000, 0);     // reopened: with input, without it, and with another count
                if (i % 7 == 0) input.Push(samples, 256, 2);
            }
            stop.Cancel();
            Assert.That(render.Join(10000), Is.True, "the render loop ended");
            Assert.That(thrown, Is.Null, "no exception in the render: " + thrown);
            TestContext.Progress.WriteLine($"CR11 render-during-reopen gate: 20000 reconfigurations, {blocks} blocks rendered, 0 exceptions");
        }

        /// <summary>ENG-8: a reopen that waits for another one that never ends gives up with a logged fallback instead of hanging.</summary>
        [AvaloniaTest]
        public void AReopenWaitingForAnotherOneGivesUpInsteadOfHanging()
        {
            var engine = Host.Core.AudioEngine;
            var gate = typeof(AudioEngine).GetField("reopenLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(engine);
            var wait = AudioEngine.ReopenWait;
            AudioEngine.ReopenWait = System.TimeSpan.FromMilliseconds(200);
            using var restore = Studio.AfterTest(() => AudioEngine.ReopenWait = wait);
            using var held = new System.Threading.ManualResetEventSlim();
            using var release = new System.Threading.ManualResetEventSlim();
            var holder = new System.Threading.Thread(() => { lock (gate) { held.Set(); release.Wait(10000); } }) { IsBackground = true };
            holder.Start();
            Assert.That(held.Wait(5000), Is.True);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                engine.CreateAudioOut("PortAudio: none", play: true);
                engine.ReleaseAudioDriver();
                Assert.That(clock.Elapsed, Is.LessThan(System.TimeSpan.FromSeconds(5)), "both gave up");
                TestContext.Progress.WriteLine($"CR11 timeout gate: CreateAudioOut + ReleaseAudioDriver gave up in {clock.ElapsedMilliseconds} ms (wait 200 ms each)");
            }
            finally { release.Set(); holder.Join(); }
        }

        // ------------------------------------------------------------------ MIDI

        /// <summary>MIDI devices that come and go when a test says.</summary>
        sealed class StandInMidi : IMidiBackend
        {
            public readonly List<string> Ins = new List<string> { "Keys" }, Outs = new List<string> { "Synth" };
            public readonly HashSet<string> Opened = new HashSet<string>();
            System.Action<MidiDeviceChange> changed;

            sealed class Port : IMidiInput, IMidiOutput
            {
                readonly StandInMidi owner;
                public Port(StandInMidi owner, string name) { this.owner = owner; ProductName = name; owner.Opened.Add(name); }
                public string ProductName { get; }
                public void Close() => owner.Opened.Remove(ProductName);
                public void Dispose() => Close();
                public void Send(int message) { }
                public void Send(byte[] message) { }
            }

            public int InputCount => Ins.Count;
            public string InputName(int index) => Ins[index];
            public int OutputCount => Outs.Count;
            public string OutputName(int index) => Outs[index];
            public IMidiInput OpenInput(int index) => new Port(this, Ins[index]);
            public IMidiOutput OpenOutput(int index) => new Port(this, Outs[index]);
            public IControllerPort OpenControllerPort(int inputIndex, int outputIndex) => throw new System.NotSupportedException();
            public void StartWatching(System.Action<MidiDeviceChange> changed) => this.changed = changed;
            public void StopWatching() => changed = null;
            public bool CreateMidi2Endpoint() => false;
            public void ReleaseMidi2() { }

            public void Plug(string name)
            {
                Ins.Add(name);
                changed?.Invoke(new MidiDeviceChange(name, true, Ins.Count, Outs.Count));
            }
        }

        [AvaloniaTest]
        public void MidiDevicesOpenAndFollowPlugging()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var core = Host.Core;
            var registry = Host.Registry;
            var backend = new StandInMidi();
            var saved = ReBuzzCore.DefaultMidiBackend;
            ReBuzzCore.DefaultMidiBackend = c => backend;
            var midi = new MidiEngine(core, registry);
            ReBuzzCore.DefaultMidiBackend = saved;
            var window = new Window { Width = 760, Height = 600 };
            try
            {
                // Pads is remembered from an earlier session, and isn't plugged in.
                midi.SetMidiInputDevices(new Dictionary<string, int> { ["Pads"] = 1 });
                var page = new MidiPage(midi, registry, null);
                window.Content = page;
                window.Show();
                page.Show();
                Settle(window);
                Assert.That(page.Inputs.Select(r => (r.Name, r.Connected, r.Box.IsChecked)), Is.EqualTo(new[] { ("Keys", true, (bool?)false), ("Pads", false, (bool?)true) }));
                Assert.That(page.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text), Does.Contain("State").And.Contain("Device"), "the devices are a table with a header");
                Assert.That(page.Outputs.Select(r => r.Name), Is.EqualTo(new[] { "Synth" }));

                page.Inputs[0].Box.IsChecked = true;
                Settle(window);
                Assert.That(registry.ReadDictionary("MIDI In List")["Keys"], Is.EqualTo(1), "kept by name");
                Assert.That(backend.Opened, Does.Contain("Keys"));
                Assert.That(page.Inputs.Single(r => r.Name == "Keys").Open, Is.True);
                page.Outputs[0].Box.IsChecked = true;
                Settle(window);
                Assert.That(registry.ReadDictionary("MIDI Out List")["Synth"], Is.EqualTo(1));
                Assert.That(midi.GetMidiOuts().Select(o => o.Item2), Is.EqualTo(new[] { "Synth" }));

                // Plugged in: the engine opens the remembered device, and the page follows.
                backend.Plug("Pads");
                page.Refresh();
                Assert.That(backend.Opened, Does.Contain("Pads"));
                var pads = page.Inputs.Single(r => r.Name == "Pads");
                Assert.That((pads.Connected, pads.Open), Is.EqualTo((true, true)));
                Studio.Screenshot(window, "prefs-midi-devices");

                page.Inputs.Single(r => r.Name == "Keys").Box.IsChecked = false;
                Settle(window);
                Assert.That(registry.ReadDictionary("MIDI In List")["Keys"], Is.EqualTo(0));
                Assert.That(backend.Opened, Does.Not.Contain("Keys"), "closed");
                Assert.That(backend.Opened, Does.Contain("Pads"), "the others open again");

                // A page anew shows what was saved.
                var again = new MidiPage(midi, registry, null);
                again.Show();
                Assert.That(again.Inputs.Select(r => (r.Name, r.Box.IsChecked)), Is.EqualTo(new[] { ("Keys", (bool?)false), ("Pads", (bool?)true) }));
                Assert.That(again.Outputs.Single().Box.IsChecked, Is.True);
            }
            finally
            {
                window.Close();
                midi.ReleaseAll();
                midi.DisposeWatcher();
                registry.DeleteCurrentUserSubKey(Global.RegistryRoot + "MIDI In List");
                registry.DeleteCurrentUserSubKey(Global.RegistryRoot + "MIDI Out List");
            }
        }

        [AvaloniaTest]
        public void MidiPageRendersWithTheEnginesDevicesAndItsSettings()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var prefs = Open("MIDI");
            var page = prefs.Page<MidiPage>();
            var core = Host.Core;
            Assert.That(page.Inputs.Count, Is.EqualTo(core.MidiInOutEngine.Backend.InputCount));
            Studio.Screenshot(prefs, "prefs-midi");

            // MIDISettings, generically: MIDI filtering off and on again.
            var filtering = (CheckBox)page.SettingControl("midi.MIDIFiltering");
            Assert.That(filtering.IsChecked, Is.EqualTo(Global.MIDISettings.MIDIFiltering));
            bool was = Global.MIDISettings.MIDIFiltering;
            try
            {
                filtering.IsChecked = !was;
                Assert.That(Global.MIDISettings.MIDIFiltering, Is.EqualTo(!was));
                Assert.That(new MIDISettings().MIDIFiltering, Is.EqualTo(!was), "saved: a new instance loads it");
            }
            finally
            {
                filtering.IsChecked = was;
            }
            Assert.That(new MIDISettings().MIDIFiltering, Is.EqualTo(was));
            Close(prefs);
        }

        // ------------------------------------------------------------------ Sync

        [AvaloniaTest]
        public void SyncChoicesRoundTrip()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var sync = Host.Core.SessionSync;
            var registry = Host.Registry;
            var prefs = Open("Sync");
            var page = prefs.Page<SyncPage>();
            Studio.Screenshot(prefs, "prefs-sync");
            try
            {
                page.ClockInBox.IsChecked = true;
                Assert.That(sync.FollowMidiClock, Is.True);
                Assert.That(registry.Read("MidiClockIn", 0, "Session"), Is.EqualTo(1), "kept in the settings");
                Assert.That(sync.Status, Is.Not.Empty);

                // Clock out to a device that isn't open: listed so, and off again.
                sync.SetClockOut("Ghost Port", true);
                Settle(prefs);
                page.Refresh();
                var ghost = page.ClockOutRows.Single(r => r.Name == "Ghost Port");
                Assert.That(ghost.Box.IsChecked, Is.True);
                Assert.That(ghost.Box.Content, Is.EqualTo("Ghost Port (not open)"));
                Studio.Screenshot(prefs, "prefs-sync-on");
                ghost.Box.IsChecked = false;
                Assert.That(sync.ClockOutNames, Does.Not.Contain("Ghost Port"));
                Assert.That(registry.Read("MidiClockOut", "x", "Session"), Is.EqualTo(""));

                // Link: on (with the helper beside the tests) or the reason why not; MIDI clock in goes off.
                page.LinkBox.IsChecked = true;
                Assert.That(sync.LinkEnabled || page.LinkBox.IsChecked == false, Is.True, "Link is on, or the box went back (the row says why not)");
                Assert.That(sync.FollowMidiClock, Is.False, "one or the other");
                page.LinkBox.IsChecked = false;
                Assert.That(sync.LinkEnabled, Is.False);
                Close(prefs);

                prefs = Open("Sync");
                page = prefs.Page<SyncPage>();
                Assert.That(page.ClockInBox.IsChecked, Is.False);
                Assert.That(page.LinkBox.IsChecked, Is.False);
            }
            finally
            {
                sync.SetLink(false);
                sync.SetFollowMidiClock(false);
                sync.SetClockOut("Ghost Port", false);
            }
        }

        // ------------------------------------------------------------------ General

        [AvaloniaTest]
        public void GeneralSettingsShowFromTheirAttributesAndRoundTrip()
        {
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var prefs = Open("General");
            var page = prefs.Page<GeneralPage>();
            Studio.Screenshot(prefs, "prefs-general");
            Assert.That(page.SettingControl("general.WPFSoftwareRendering"), Is.Null, "WPF's own aren't shown");
            var advanced = prefs.Page<AdvancedPage>();
            prefs.ShowPage("Advanced");         // a page shows its settings when it is shown
            Settle(prefs);
            Assert.That(advanced.SettingControl("advanced.AudioBufferFillThread"), Is.Null);

            var engine = Global.EngineSettings;
            var general = Global.GeneralSettings;
            bool panning = engine.EqualPowerPanning;
            var wait = general.SongLoadWait;
            var panningBox = (CheckBox)advanced.SettingControl("advanced.EqualPowerPanning");
            var waitBox = (ComboBox)page.SettingControl("general.SongLoadWait");
            Assert.That(panningBox.Content, Is.EqualTo("Equal-Power Panning"));
            try
            {
                panningBox.IsChecked = !panning;
                Assert.That(engine.EqualPowerPanning, Is.EqualTo(!panning), "the engine's setting");
                Assert.That(new EngineSettings().EqualPowerPanning, Is.EqualTo(!panning), "saved");

                int index = System.Array.IndexOf(general.List.Single(s => s.Name == "SongLoadWait").Options, "Minutes_1");
                Assert.That(((ComboBoxItem)waitBox.Items[index]!).Content, Is.EqualTo("1 minute"));
                waitBox.SelectedIndex = index;
                Assert.That(general.SongLoadWait, Is.EqualTo(SongLoadWaitTime.Minutes_1));
                Assert.That(new GeneralSettings().SongLoadWait, Is.EqualTo(SongLoadWaitTime.Minutes_1));
                Close(prefs);

                prefs = Open("General");
                page = prefs.Page<GeneralPage>();
                advanced = prefs.Page<AdvancedPage>();
                prefs.ShowPage("Advanced");
                Settle(prefs);
                Assert.That(((CheckBox)advanced.SettingControl("advanced.EqualPowerPanning")).IsChecked, Is.EqualTo(!panning));
                Assert.That(((ComboBox)page.SettingControl("general.SongLoadWait")).SelectedIndex, Is.EqualTo(index));
            }
            finally
            {
                engine.Set("EqualPowerPanning", panning);
                general.Set("SongLoadWait", wait.ToString());
                engine.Save();
                general.Save();
            }
            Assert.That(PrefsPage.Pretty("LowLatencyGC"), Is.EqualTo("Low latency GC"));
            Assert.That(PrefsPage.Pretty("MIDIFiltering"), Is.EqualTo("MIDI filtering"));
        }

        [AvaloniaTest]
        public void NoteNamesAreOneSettingThatEveryNoteDisplayReads()
        {
            // Fork (ux-overhaul.md §3.5): MIDI 60 was "C-5" in the clip editor, "C3" in the piano roll and "C4" on the
            // machine keyboards. One setting now names notes for each of them (and MIDI mappings): Buzz, C3 = 60 (the
            // default) or scientific. A new key, display only.
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            var general = Global.GeneralSettings;
            var saved = general.NoteNames;
            var prefs = Open("General");
            var page = prefs.Page<GeneralPage>();
            var box = (ComboBox)page.SettingControl("general.NoteNames");
            var octaveBox = (ComboBox)page.SettingControl("general.DefaultMachineBaseOctave");
            try
            {
                Assert.That(box, Is.Not.Null, "General ▸ Note names");
                Assert.That(box.Items.Cast<ComboBoxItem>().Select(i => i.Content), Is.EqualTo(new[] { "Buzz: C-5 = MIDI 60", "C3 = MIDI 60", "Scientific: C4 = MIDI 60" }));
                Assert.That(general.List.Single(s => s.Name == "NoteNames").Default, Is.EqualTo("C3"), "C3 = 60 by default");
                Assert.That(((ComboBoxItem)box.Items[1]!).FontWeight, Is.EqualTo(Avalonia.Media.FontWeight.Bold), "the default in bold");
                Assert.That(PrefsPage.Pretty("NoteNames"), Is.EqualTo("Note names"));
                foreach (var (index, naming, tracker, name) in new[]
                {
                    (2, NoteNaming.Scientific, "C-4", "C4"),
                    (0, NoteNaming.Buzz, "C-5", "C-5"),
                    (1, NoteNaming.C3, "C-3", "C3"),
                })
                {
                    box.SelectedIndex = index;
                    Settle(prefs);
                    Assert.That(NoteNames.Naming, Is.EqualTo(naming), "the displays' naming");
                    Assert.That(new GeneralSettings().NoteNames, Is.EqualTo(naming), "saved");
                    const int C5 = (5 << 4) + 1;        // Buzz's C-5: MIDI 60
                    Assert.That(NoteNames.TryTracker(C5), Is.EqualTo(tracker), $"{naming}: the clip editor, three characters");
                    Assert.That(ReBuzz.Core.Session.ClipNotes.Name(60), Is.EqualTo(name), $"{naming}: the piano roll");
                    Assert.That(NeoBuzz.Editor.KeyboardFace.NoteName(60), Is.EqualTo(name), $"{naming}: the machine keyboards");
                    Assert.That(((ComboBoxItem)octaveBox.SelectedItem!).Content, Is.EqualTo(NoteNames.Octave(general.DefaultMachineBaseOctave, naming).ToString()),
                        $"{naming}: the default base octave named as the notes are (Buzz's 4 is 2 when C3 is 60)");
                }
                Assert.That(BuzzNote.TryToString((5 << 4) + 1), Is.EqualTo("C-5"), "the editors' own names (what they parse and save) stay");
            }
            finally
            {
                general.Set("NoteNames", saved.ToString());
                general.Save();
            }
        }

        [AvaloniaTest]
        public void LongPagesScrollVisiblyToTheirLastSetting()
        {
            // Fork (UX review): the Audio and General pages ran past the window, their last setting cut off, with nothing to
            // show there was more: a page (a ScrollViewer's subclass) had no template, so it didn't scroll at all. Each
            // page scrolls when it is longer than the window, its bar shown, to its last setting whole.
            using var restore = Studio.AfterTest(CloseWhatIsOpen);
            AudioPage.OutputSource = () => new[] { "PortAudio: default", "PortAudio: Test Speakers (Core Audio)" };
            AudioPage.InputSource = () => new[] { "PortAudio: Test Microphone (Core Audio)" };
            var prefs = Open(PreferencesWindow.AudioPageName);
            prefs.Height = 420;
            Settle(prefs);
            int longPages = 0;
            foreach (var page in prefs.Pages.ToList())
            {
                prefs.ShowPage(page.Title);
                Settle(prefs);
                Settle(prefs);
                var body = (Avalonia.Controls.Control)page.Content!;
                if (page.Extent.Height <= page.Viewport.Height + 1) continue;
                longPages++;
                Assert.That(page.AllowAutoHide, Is.False, page.Title + ": its scroll bar stays shown");
                var bar = page.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().FirstOrDefault(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.TemplatedParent == page);
                Assert.That(bar?.IsEffectivelyVisible, Is.True, page.Title + ": its vertical scroll bar");
                page.ScrollToEnd();
                Settle(prefs);
                Dispatcher.UIThread.RunJobs();
                var last = ((Panel)body).Children.Last(c => c.IsVisible);
                var bottom = last.TranslatePoint(new Avalonia.Point(0, last.Bounds.Height), page)!.Value.Y;
                Assert.That(bottom, Is.LessThanOrEqualTo(page.Bounds.Height + 0.5), page.Title + ": the last setting whole at the end");
            }
            Assert.That(longPages, Is.GreaterThanOrEqualTo(2), "pages longer than a 420-point window (Audio among them)");
            Close(prefs);
        }
    }
}
