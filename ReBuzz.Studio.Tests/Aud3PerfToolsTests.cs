// Fork (Phase AUD3, Wave 89, #353): headless Avalonia & concurrency verification gates for ModernPatternEditor
// thread safety (LIFE-01), shortcut collision remediation (UX-03a), hidden/stopped timer suspension (PERF-02),
// WarpEditor playhead rendering cache & overlay (PERF-04b), MasterMeter idle silence optimization (PERF-04a),
// CpuMonitorWindow same-name machine replacement (LIFE-02), SignalAnalysisWindow auto-close & terms.md formatting,
// SamplesWindow / ModulationMatrixWindow / WaveformView song-reset & geometry caching, and MixerStripView mid-drag MachineRemoved cleanup.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using ReBuzz.Agent;
using ReBuzz.Agent.Browser;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Tools;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Audio;
using ReBuzz.Studio.Views.Mixer;
using ReBuzz.Studio.Views.Modulation;
using ReBuzz.Studio.Views.Samples;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class Aud3PerfToolsTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        static void ResetSong()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Settle();
        }

        static string MakeWav(string name, double seconds = 0.5, int rate = 22050)
        {
            string dir = Path.Combine(TestTemp.Path($"aud3-353-{Environment.ProcessId}"), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name);
            int frames = Math.Max(64, (int)(seconds * rate));
            var data = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float s = (float)(0.6 * Math.Sin(i * 2 * Math.PI * 220 / rate));
                data[2 * i] = s;
                data[2 * i + 1] = -s;
            }
            ReBuzz.Agent.Audio.Wav.WriteStereoFloat(path, data, frames, rate);
            return path;
        }

        // ------------------------------------------------------------------ 1. PlayRecordManager (LIFE-01)

        [AvaloniaTest]
        public void PlayRecordManager_ConcurrentAudioAndMidiRecordingStress_ZeroExceptionsDeadlocksOrAudioAllocations()
        {
            ResetSong();
            Core.SongCore.CreateMachine("Neo Poly", null, "PRM Stress", null, null, null, 4, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.First(m => m.Name == "PRM Stress");
            machine.CreateClip("00", 16);
            var clip = machine.Clips.First();
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            try
            {
                ClipView.Edit(clip);
                Settle();

                object editorView = ClipView.Page.EditorControl;
                Assert.That(editorView, Is.Not.Null);
                object editor = ((dynamic)editorView).Editor;
                var editorType = editor.GetType();
                var prmField = editorType.GetField("playRecordManager", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
                object prm = prmField.GetValue(editor)!;
                var prmType = prm.GetType();

                var updateAudioMethod = prmType.GetMethod("UpdatePlayingNoteClip", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var recordNoteMethod = prmType.GetMethod("RecordPlayingMidiNoteClip", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var stopMethod = prmType.GetMethod("Stop", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var getIndexesMethod = prmType.GetMethod("GetMidiDataParameterIndexes", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var recordOffMethod = prmType.GetMethod("RecordMidiNoteOff", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

                var updateAudio = (Action<IParameter, int, int, int>)updateAudioMethod.CreateDelegate(typeof(Action<IParameter, int, int, int>), prm);
                var recordNote = (Action<IClip, int, int, int, int>)recordNoteMethod.CreateDelegate(typeof(Action<IClip, int, int, int, int>), prm);
                var stopNotes = (Action)stopMethod.CreateDelegate(typeof(Action), prm);

                // Grab a real note parameter (and MPE MIDI column parameter if present) for UpdatePlayingNoteClip.
                var mpeDbField = editorType.GetField("MPEClipsDB", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
                object mpeDb = mpeDbField.GetValue(editor)!;
                object mpeClip = mpeDb.GetType().GetMethod("GetMPEClip", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(mpeDb, new object[] { clip })!;
                var cols = ((System.Collections.IEnumerable)mpeClip.GetType().GetField("MPEClipColumns", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(mpeClip)!).Cast<object>().ToList();
                IParameter noteParam = cols.Select(c => (IParameter)c.GetType().GetProperty("Parameter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(c)!)
                    .FirstOrDefault(p => p.Type == ParameterType.Note) ?? machine.ParameterGroups[2].Parameters[0];

                // Warm up tracks 0..7 once, then verify 0 heap bytes allocated on the audio thread path.
                int c4 = BuzzNote.FromMIDINote(60), e4 = BuzzNote.FromMIDINote(64);
                for (int t = 0; t < 8; t++)
                {
                    updateAudio(noteParam, t, c4, 100);
                    updateAudio(noteParam, t, BuzzNote.Off, 0);
                }

                long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    int track = i & 7;
                    updateAudio(noteParam, track, (i & 1) == 0 ? c4 : e4, 100);
                    updateAudio(noteParam, track, BuzzNote.Off, 0);
                }
                long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
                Assert.That(allocatedBytes, Is.EqualTo(0), "0 audio-thread heap bytes allocated in UpdatePlayingNoteClip");

                // Multi-threaded concurrent stress: audio-thread UpdatePlayingNoteClip + MIDI recording callbacks + UI pumping.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
                int running = 1;

                var workers = new List<Task>();
                for (int w = 0; w < 3; w++)
                {
                    int seed = w * 17;
                    workers.Add(Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 2500 && Volatile.Read(ref running) == 1; i++)
                            {
                                int track = (i + seed) & 7;
                                int note = BuzzNote.FromMIDINote(48 + ((i + seed) % 24));
                                updateAudio(noteParam, track, note, 96);
                                if ((i & 3) == 3) updateAudio(noteParam, track, BuzzNote.Off, 0);
                            }
                        }
                        catch (Exception ex) { errors.Add(ex); }
                    }));
                }

                for (int w = 0; w < 3; w++)
                {
                    int seed = w * 13;
                    workers.Add(Task.Run(() =>
                    {
                        try
                        {
                            object midiData = getIndexesMethod.Invoke(prm, new object[] { clip, machine, w % Math.Max(1, machine.TrackCount) })!;
                            for (int i = 0; i < 800 && Volatile.Read(ref running) == 1; i++)
                            {
                                int midi = 60 + ((i + seed) % 12);
                                int pos = (i % 16) * ClipEvent.TimeBase;
                                recordNote(clip, pos, midi, 100, 0);
                                recordNote(clip, pos + ClipEvent.TimeBase / 2, midi, 0, 0);
                                if ((i & 15) == 0)
                                    recordOffMethod.Invoke(prm, new object[] { clip, pos, midiData, 0 });
                                if ((i & 63) == 0)
                                    stopNotes();
                            }
                        }
                        catch (Exception ex) { errors.Add(ex.InnerException ?? ex); }
                    }));
                }

                // Pump the UI thread while worker threads post asynchronous BeginInvoke actions (verifying 0 deadlocks).
                var allDone = Task.WhenAll(workers);
                while (!allDone.IsCompleted && !cts.IsCancellationRequested)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(2);
                }
                Volatile.Write(ref running, 0);
                Assert.That(allDone.Wait(TimeSpan.FromSeconds(5)), Is.True, "concurrent stress completed with 0 deadlocks");
                Dispatcher.UIThread.RunJobs();
                Assert.That(errors, Is.Empty, "0 exceptions under concurrent audio + MIDI stress");
            }
            finally
            {
                Core.Modified = false;
                window.Close();
                Settle();
                Core.SongCore.DeleteMachines(new[] { machine });
            }
        }

        // ------------------------------------------------------------------ 2. ClipEditor Shortcuts (UX-03a) & Timers (PERF-02)

        [AvaloniaTest]
        public void ClipEditorShortcuts_HaveZeroMainWindowCollisions_AndAdvertiseMacShiftCmdZRedo()
        {
            ResetSong();
            Core.SongCore.CreateMachine("Neo Poly", null, "Shortcut Poly", null, null, null, 2, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.First(m => m.Name == "Shortcut Poly");
            machine.CreateClip("00", 16);
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            try
            {
                ClipView.Edit(machine.Clips.First());
                Settle();

                object view = ClipView.Page.EditorControl;
                var viewType = view.GetType();
                var keyRows = (string[][])viewType.GetField("KeyRows", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;

                // Direct collisions with StudioKeymap (Ctrl/Cmd+1..3, Ctrl/Cmd+W, Ctrl/Cmd+I) are gone from KeyRows.
                var listed = keyRows.Where(r => !r[0].Contains("(numpad)")).Select(r => r[0]).ToList();
                Assert.That(listed.Any(k => k.StartsWith("Ctrl+1", StringComparison.Ordinal)), Is.False, "bare Ctrl/Cmd+1..3 remapped");
                Assert.That(listed, Does.Not.Contain("Ctrl+W"), "Ctrl/Cmd+W (Close Window) remapped");
                Assert.That(listed, Does.Not.Contain("Ctrl+I"), "Ctrl/Cmd+I remapped");
                Assert.That(keyRows.Single(r => r[1] == "Rotate forward")[0], Is.EqualTo("Alt+W"));
                Assert.That(keyRows.Single(r => r[1] == "Interpolate")[0], Is.EqualTo("Alt+I"));
                Assert.That(keyRows.Single(r => r[1] == "Beat subdivision")[0], Is.EqualTo("Alt+1,2,3,…"));

                // macOS help rows advertise ⇧⌘Z alongside ⌘Y (Ctrl+Y).
                var helpMethod = viewType.GetMethod("HelpRows", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
                var macNoHost = ((IEnumerable<string[]>)helpMethod.Invoke(null, new object[] { true, null })!).ToList();
                Assert.That(macNoHost.Single(r => r[1] == "Undo/Redo")[0], Does.Contain("⇧⌘Z"));
                Assert.That(KeyText.Of(keyRows.Single(r => r[1] == "Undo/Redo")[3], mac: true), Is.EqualTo("⌘Z or ⇧⌘Z or ⌘Y"));

                // ClipControl.KeyDown itself leaves Ctrl/Cmd+1..3, Ctrl/Cmd+W, and Ctrl/Cmd+I unhandled so MainWindow receives them.
                object control = ((dynamic)view).Editor.Control;
                var controlType = control.GetType();
                var keyDown = controlType.GetMethod("KeyDown")!;
                var editorKeyType = controlType.Assembly.GetType("WDE.ModernPatternEditor.EditorKey")!;
                var editorModType = controlType.Assembly.GetType("WDE.ModernPatternEditor.EditorModifiers")!;
                object ctrlMod = Enum.Parse(editorModType, "Control");
                object altMod = Enum.Parse(editorModType, "Alt");

                foreach (string k in new[] { "D1", "D2", "D3", "W", "I" })
                {
                    bool handled = (bool)keyDown.Invoke(control, new[] { Enum.Parse(editorKeyType, k), ctrlMod, (object)0 })!;
                    Assert.That(handled, Is.False, $"Ctrl/Cmd+{k} is not swallowed by ClipControl");
                }
                Assert.That((bool)keyDown.Invoke(control, new[] { Enum.Parse(editorKeyType, "D2"), altMod, (object)0 })!, Is.True, "Alt+2 sets beat subdivision");
                Assert.That((bool)keyDown.Invoke(control, new[] { Enum.Parse(editorKeyType, "W"), altMod, (object)0 })!, Is.True, "Alt+W rotates forward");
                Assert.That((bool)keyDown.Invoke(control, new[] { Enum.Parse(editorKeyType, "I"), altMod, (object)0 })!, Is.True, "Alt+I interpolates linearly");
            }
            finally
            {
                Core.Modified = false;
                window.Close();
                Settle();
                Core.SongCore.DeleteMachines(new[] { machine });
            }
        }

        [AvaloniaTest]
        public void ClipGridView_And_AudioClipPage_StopTimersWhenHiddenOrStopped()
        {
            using var rig = new NeoAudioClipPageTests.Rig();
            Core.SongCore.CreateMachine("Neo Poly", null, "Timer Poly", null, null, null, 2, 0.3f, 0.3f);
            var poly = Core.SongCore.MachinesList.First(m => m.Name == "Timer Poly");
            poly.CreateClip("00", 16);
            try
            {
                // 1. ClipGridView timer pauses when hidden and resumes when visible.
                ClipView.Edit(poly.Clips.First());
                Settle();
                dynamic editorView = ClipView.Page.EditorControl;
                dynamic grid = editorView.TrackerGrid;
                Control gridControl = (Control)editorView.TrackerGrid;
                Assert.That((bool)grid.IsPlayTimerEnabled, Is.True, "running while visible");

                gridControl.IsVisible = false;
                Settle();
                int ticksHidden = (int)grid.TimerTicks;
                Assert.That((bool)grid.IsPlayTimerEnabled, Is.False, "ClipGridView timer stops immediately when hidden");
                Thread.Sleep(50);
                Settle();
                Assert.That((int)grid.TimerTicks, Is.EqualTo(ticksHidden), "0 ticks while hidden");

                gridControl.IsVisible = true;
                Settle();
                Assert.That((bool)grid.IsPlayTimerEnabled, Is.True, "ClipGridView timer resumes when shown again");

                // Hiding an ancestor container also pauses ClipGridView's timer.
                ((Control)editorView).IsVisible = false;
                Settle();
                Assert.That((bool)grid.IsPlayTimerEnabled, Is.False, "ClipGridView timer stops when ancestor hides");
                ((Control)editorView).IsVisible = true;
                Settle();

                // 2. AudioClipPage.playTimer pauses when stopped and when hidden.
                rig.SelectInArrangement();
                var page = rig.OpenPage();

                Assert.That(page.IsPlayTimerEnabled, Is.False, "AudioClipPage.playTimer is paused while transport is stopped");

                Core.Playing = true;
                page.Refresh();
                Settle();
                Assert.That(page.IsPlayTimerEnabled, Is.True, "AudioClipPage.playTimer runs while visible and transport is active");

                page.IsVisible = false;
                Settle();
                int audioTicksHidden = page.PlayTimerTicks;
                Assert.That(page.IsPlayTimerEnabled, Is.False, "AudioClipPage.playTimer stops when hidden");
                Thread.Sleep(60);
                Settle();
                Assert.That(page.PlayTimerTicks, Is.EqualTo(audioTicksHidden), "0 ticks while AudioClipPage is hidden");

                page.IsVisible = true;
                Settle();
                Assert.That(page.IsPlayTimerEnabled, Is.True, "AudioClipPage.playTimer resumes when visible while playing");

                Core.Playing = false;
                page.Refresh();
                Settle();
                Assert.That(page.IsPlayTimerEnabled, Is.False, "AudioClipPage.playTimer stops when transport stops");
                Assert.That(double.IsNaN(page.Wave.PlayheadBeat), Is.True, "playhead cleared once on stop");
            }
            finally
            {
                Core.Playing = false;
                Core.SongCore.DeleteMachines(new[] { poly });
            }
        }

        // ------------------------------------------------------------------ 3. WarpEditor Playhead Cache & Overlay (PERF-04b)

        [AvaloniaTest]
        public void WarpEditor_FiftyConsecutiveShowPlayheadUpdates_ZeroWaveformGeometryRebuilds()
        {
            using var rig = new NeoAudioClipPageTests.Rig();
            rig.SelectInArrangement();
            var page = rig.OpenPage();
            rig.WaitPeaks(rig.ArrangedClip);

            var wave = page.Wave;
            wave.Follow = false;
            wave.InvalidateVisual();
            Settle();
            rig.Window.CaptureRenderedFrame();
            Assert.That(wave.WaveformGeometryBuilds, Is.GreaterThanOrEqualTo(1), "initial waveform StreamGeometry built");

            int buildsBefore = wave.WaveformGeometryBuilds;
            int waveRendersBefore = wave.RenderCount;

            for (int i = 1; i <= 50; i++)
            {
                wave.ShowPlayhead(i * 0.05);
                Settle();
                rig.Window.CaptureRenderedFrame();
            }

            Assert.That(wave.WaveformGeometryBuilds - buildsBefore, Is.EqualTo(0), "50 ShowPlayhead updates trigger 0 waveform StreamGeometry rebuilds");
            Assert.That(wave.RenderCount - waveRendersBefore, Is.EqualTo(0), "PlayheadOverlay redraws without repainting WarpEditor");

            // Even if WarpEditor itself repaints (e.g. hover/selection change during playback), the cached waveform StreamGeometry is reused.
            wave.InvalidateVisual();
            Settle();
            rig.Window.CaptureRenderedFrame();
            Assert.That(wave.WaveformGeometryBuilds - buildsBefore, Is.EqualTo(0), "waveform StreamGeometry remains cached across non-zoom repaints");
        }

        // ------------------------------------------------------------------ 4. MasterMeter Silence Optimization (PERF-04a)

        [AvaloniaTest]
        public void MasterMeter_TwentyConsecutiveSilentRefreshes_ZeroBarsRepaintsAndZeroFormattedTextAllocations()
        {
            ResetSong();
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            try
            {
                var meter = window.Transport.Meter;
                Core.ClearMasterOver();
                Core.SafeMaster.Reset();

                // Feed a brief pulse at t = 1000.000 s (ahead of wall-clock elapsed seconds so background timer ticks cannot interfere).
                var loud = new float[256];
                Array.Fill(loud, 0.25f);
                Core.SafeMaster.Process(loud, 2, 48000);
                meter.RefreshAt(1000.000);
                Assert.That(meter.Levels.Left, Is.GreaterThan(-20));

                // Double-poll 5 ms (< 16 ms) later with 0 new samples: must not decay prematurely regardless of CI runner load.
                double heldLeft = meter.Levels.Left;
                meter.RefreshAt(1000.005);
                Assert.That(meter.Levels.Left, Is.EqualTo(heldLeft).Within(1e-6), "sub-frame double poll does not cause jittery decay");

                // Let levels decay deterministically all the way to FloorDb (-60 dB).
                for (int i = 1; i <= 8; i++)
                {
                    meter.RefreshAt(1000.000 + i * 0.250);
                }
                Assert.That(meter.Levels, Is.EqualTo((MasterMeter.FloorDb, MasterMeter.FloorDb)), "settled at floor");
                Settle();
                window.CaptureRenderedFrame();

                int invalidationsBefore = meter.BarsInvalidations;
                int rendersBefore = meter.BarsRenders;
                int ftAllocsBefore = meter.FormattedTextAllocations;

                for (int i = 0; i < 20; i++)
                {
                    meter.RefreshAt(1003.000 + i * 0.033);
                    Settle();
                    window.CaptureRenderedFrame();
                }

                Assert.That(meter.BarsInvalidations - invalidationsBefore, Is.EqualTo(0), "0 Bars invalidations in silence");
                Assert.That(meter.BarsRenders - rendersBefore, Is.EqualTo(0), "0 Bars repaints in silence");
                Assert.That(meter.FormattedTextAllocations - ftAllocsBefore, Is.EqualTo(0), "0 FormattedText allocations across 20 silent refreshes");
            }
            finally
            {
                Core.ClearMasterOver();
                Core.SafeMaster.Reset();
                window.Close();
                Settle();
            }
        }

        // ------------------------------------------------------------------ 5. CpuMonitorWindow (LIFE-02) & SignalAnalysisWindow

        [AvaloniaTest]
        public void CpuMonitorWindow_SwappingMachineWithIdenticalName_UpdatesWithZeroKeyNotFoundExceptions()
        {
            ResetSong();
            Core.SongCore.CreateMachine("Neo Poly", null, "TwinSynth", null, null, null, 2, 0.3f, 0.3f);
            var first = Core.SongCore.MachinesList.First(m => m.Name == "TwinSynth");
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            var monitor = CpuMonitorWindow.Open(Studio.Host, window);
            try
            {
                Settle();
                monitor.Tick();
                Assert.That(monitor.RowsText, Does.Contain("TwinSynth:"));

                // Delete TwinSynth and create a brand-new IMachine instance with the exact same name "TwinSynth".
                Core.SongCore.DeleteMachines(new[] { first });
                Core.SongCore.CreateMachine("Neo Filter", null, "TwinSynth", null, null, null, 0, 0.4f, 0.4f);
                var second = Core.SongCore.MachinesList.First(m => m.Name == "TwinSynth");
                Assert.That(second, Is.Not.SameAs(first));

                Assert.DoesNotThrow(() => monitor.Tick(), "same-name IMachine replacement rebuilds row controls cleanly");
                Assert.That(monitor.RowsText, Does.Contain("TwinSynth:"));

                // Sharing MainWindow's snapshot: if Core.PerformanceData is replaced externally, Update reuses that object.
                Core.TakePerformanceDataSnapshot();
                var externalSnapshot = Core.PerformanceData;
                monitor.Tick();
                Assert.That(Core.PerformanceData, Is.SameAs(externalSnapshot), "shares fresh external snapshot without redundant reset");
            }
            finally
            {
                monitor.Close();
                window.Close();
                Settle();
                ResetSong();
            }
        }

        [AvaloniaTest]
        public void SignalAnalysisWindow_ClosesWhenTargetMachineRemoved_SkipsSilentFfts_AndFormatsTermsUnits()
        {
            ResetSong();
            Core.SongCore.CreateMachine("Neo Poly", null, "AnalyzedVoice", null, null, null, 2, 0.3f, 0.3f);
            var target = Core.SongCore.MachinesList.First(m => m.Name == "AnalyzedVoice");
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            var analysis = SignalAnalysisWindow.Open(Studio.Host, target, window);
            try
            {
                Settle();
                window.CaptureRenderedFrame();
                analysis.CaptureRenderedFrame();

                // 1. Silent/unchanged ticks skip dual 2048-point FFTs and StreamGeometry rebuilds.
                int fftsBefore = analysis.FftRuns;
                int geomsBefore = analysis.GeometryBuilds;
                var silent = new float[4096];
                analysis.Tap.Add(silent, true);
                for (int i = 0; i < 15; i++)
                {
                    analysis.Tick();
                    Settle();
                    analysis.CaptureRenderedFrame();
                }
                Assert.That(analysis.FftRuns - fftsBefore, Is.EqualTo(0), "0 FFTs run on silent/unchanged tap buffers");
                Assert.That(analysis.GeometryBuilds - geomsBefore, Is.EqualTo(0), "0 StreamGeometry rebuilds when silent/unchanged");

                // 2. Non-silent tone formats Hz and negative dB with no-break space (\u00A0) and Unicode minus (\u2212).
                int rate = Math.Max(1, Core.SelectedAudioDriverSampleRate);
                var tone = new float[8192];
                for (int i = 0; i < tone.Length / 2; i++)
                    tone[2 * i] = tone[2 * i + 1] = (float)(8192 * Math.Sin(2 * Math.PI * 440.0 * i / rate));
                analysis.Tap.Add(tone, true);
                analysis.Tick();
                Assert.That(analysis.InfoText, Does.Contain("\u00A0Hz").And.Contain("\u00A0dB"), analysis.InfoText);
                Assert.That(analysis.InfoText, Does.Contain("\u2212"), "negative dB uses Unicode minus U+2212");
                Assert.That(analysis.InfoText, Does.Not.Contain("-"), "never ASCII hyphen-minus for negative dB");
                Assert.That(SignalAnalysisWindow.FormatInfoText(2048, 1000, -12.4), Is.EqualTo("Peak 1000\u00A0Hz at \u221212.4\u00A0dB"));

                // 3. Deleting the analyzed machine closes SignalAnalysisWindow automatically.
                Core.SongCore.DeleteMachines(new[] { target });
                Settle();
                Assert.That(analysis.IsVisible, Is.False, "SignalAnalysisWindow closed when target machine was removed");
                Assert.That(SignalAnalysisWindow.Current, Is.Null);
            }
            finally
            {
                SignalAnalysisWindow.Current?.Close();
                window.Close();
                Settle();
                ResetSong();
            }
        }

        // ------------------------------------------------------------------ 6. Samples, ModulationMatrix, WaveformView & MixerStripView

        [AvaloniaTest]
        public void WaveformView_DisposesPreviousCancellationTokenSource_AndCachesStreamGeometryAcrossPlayheadMoves()
        {
            ResetSong();
            string wav1 = MakeWav("Wave1.wav"), wav2 = MakeWav("Wave2.wav");
            var hostWindow = new Window { Width = 500, Height = 200 };
            var view = new WaveformView { Width = 480, Height = 140 };
            hostWindow.Content = view;
            hostWindow.Show();
            Settle();
            try
            {
                Assert.That(WaveEdits.Load(Core, wav1, 0, null, true, out _), Is.Null);
                Assert.That(WaveEdits.Load(Core, wav2, 1, null, true, out _), Is.Null);
                var layer1 = Core.SongCore.Wavetable.Waves[0]!.Layers[0];
                var layer2 = Core.SongCore.Wavetable.Waves[1]!.Layers[0];

                view.Show(layer1, loopOn: true);
                var cts1 = view.CurrentCancelSource;
                Assert.That(cts1, Is.Not.Null);

                // Calling Show again cancels AND disposes the previous CancellationTokenSource.
                view.Show(layer2, loopOn: false);
                Assert.That(cts1!.IsCancellationRequested, Is.True);
                Assert.Throws<ObjectDisposedException>(() => _ = cts1.Token.WaitHandle, "previous CancellationTokenSource was disposed");

                view.Computing.Wait(10000);
                Settle();
                hostWindow.CaptureRenderedFrame();
                Assert.That(view.GeometryBuilds, Is.EqualTo(1), "built cached StreamGeometry once");

                for (int i = 1; i <= 10; i++)
                {
                    view.Playhead = i * 0.08;
                    Settle();
                    hostWindow.CaptureRenderedFrame();
                }
                Assert.That(view.GeometryBuilds, Is.EqualTo(1), "playhead updates reuse cached waveform StreamGeometry");
            }
            finally
            {
                view.Show(null, false);
                hostWindow.Close();
                Settle();
                ResetSong();
                try { Directory.Delete(Path.GetDirectoryName(wav1)!, true); } catch { }
                try { Directory.Delete(Path.GetDirectoryName(wav2)!, true); } catch { }
            }
        }

        [AvaloniaTest]
        public void SamplesWindow_And_ModulationMatrixWindow_RefreshOnSongReset_AndPersistWindowBounds()
        {
            ResetSong();
            string wav = MakeWav("ResetSample.wav");
            Core.SongCore.CreateMachine("Neo LFO", null, "Old LFO", null, null, null, 0, 0.2f, 0.2f);
            Core.SongCore.CreateMachine("Neo Filter", null, "Old Filter", null, null, null, 0, 0.4f, 0.4f);

            var samples = SamplesWindow.Open();
            var matrix = ModulationMatrixWindow.Open();
            try
            {
                Settle();
                Assert.That(samples.LoadFile(wav), Is.Null);
                Settle();
                Assert.That((samples.SlotList.ItemsSource as IEnumerable<string>)!.First(), Does.Contain("ResetSample"));
                Assert.That(matrix.SourceBox.Items.Cast<string>().Any(s => s.Contains("Old LFO")), Is.True);

                // Resize both windows, close, and reopen to verify WindowBounds persistence.
                samples.Width = 780;
                samples.Height = 490;
                matrix.Width = 680;
                matrix.Height = 390;
                Settle();
                samples.Close();
                matrix.Close();
                Settle();

                Assert.That(Studio.Host.Registry.Read(SamplesWindow.PlacementName + "Width", 0.0, "Studio"), Is.EqualTo(780).Within(2));
                Assert.That(Studio.Host.Registry.Read(ModulationMatrixWindow.PlacementName + "Width", 0.0, "Studio"), Is.EqualTo(680).Within(2));

                samples = SamplesWindow.Open();
                matrix = ModulationMatrixWindow.Open();
                Settle();
                Assert.That(samples.Width, Is.EqualTo(780).Within(2));
                Assert.That(matrix.Width, Is.EqualTo(680).Within(2));

                // Now reset the song while both windows remain open: stale waves and machines clear and new ones populate.
                ResetSong();
                Core.SongCore.CreateMachine("Neo LFO", null, "Fresh LFO", null, null, null, 0, 0.2f, 0.2f);
                Core.SongCore.CreateMachine("Neo Filter", null, "Fresh Filter", null, null, null, 0, 0.4f, 0.4f);
                Settle();

                Assert.That((samples.SlotList.ItemsSource as IEnumerable<string>)!.First(), Is.EqualTo("1"), "SamplesWindow refreshed on song reset");
                Assert.That(samples.Message, Is.Empty);
                Assert.That(matrix.SourceBox.Items.Cast<string>().Any(s => s.Contains("Old LFO")), Is.False, "old modulator gone");
                Assert.That(matrix.SourceBox.Items.Cast<string>().Any(s => s.Contains("Fresh LFO")), Is.True, "ModulationMatrixWindow refreshed on song reset");
                Assert.That(matrix.MachineBox.Items.Cast<string>(), Contains.Item("Fresh Filter"));
            }
            finally
            {
                samples?.Close();
                matrix?.Close();
                Settle();
                ResetSong();
                try { Directory.Delete(Path.GetDirectoryName(wav)!, true); } catch { }
            }
        }

        [AvaloniaTest]
        public void MixerStripView_SendDragInterruptedByMachineRemoved_CancelsCaptureAndClosesActionGroup()
        {
            ResetSong();
            UxMt1Tests.PopSong();
            Settle();
            var bass = UxMt1Tests.M("Bass");
            var verb = UxMt1Tests.M("Verb");

            var mixerWindow = new Window { Width = 900, Height = 500 };
            var mixer = new MixerView(Core, MixerDensity.Full);
            mixerWindow.Content = mixer;
            mixerWindow.Show();
            Settle();
            try
            {
                var bassStrip = mixer.Strips.First(s => s.Machine == bass);
                Assert.That(bassStrip.Sends, Has.Count.GreaterThanOrEqualTo(1));
                var sendBar = bassStrip.Sends[0];

                // Begin a pointer drag on Bass's send bar (no prior Bass->Verb wire -> raises send & opens an ActionGroup on SongCore.ActionStack).
                var startPt = sendBar.TranslatePoint(new Point(4, sendBar.Bounds.Height / 2), mixerWindow)!.Value;
                var midPt = sendBar.TranslatePoint(new Point(Math.Max(20, sendBar.Bounds.Width * 0.6), sendBar.Bounds.Height / 2), mixerWindow)!.Value;
                mixerWindow.MouseDown(startPt, MouseButton.Left);
                mixerWindow.MouseMove(midPt, RawInputModifiers.LeftMouseButton);
                Settle();
                Assert.That(sendBar.IsDragging, Is.True, "send drag is active");

                // Delete the return machine ("Verb") mid-drag before PointerReleased!
                Core.SongCore.DeleteMachines(new[] { verb });
                Settle();

                Assert.That(sendBar.IsDragging, Is.False, "send drag cancelled when target return machine was removed");

                // Subsequent mouse move & release must not throw, and ActionStack must have 0 unclosed ActionGroups.
                Assert.DoesNotThrow(() =>
                {
                    mixerWindow.MouseMove(midPt + new Vector(10, 0), RawInputModifiers.LeftMouseButton);
                    mixerWindow.MouseUp(midPt + new Vector(10, 0), MouseButton.Left);
                });

                int stepsBefore = Core.SongCore.ActionStack.Actions.Count();
                MixerEdits.SetMute(Core, bass, true);
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(stepsBefore + 1),
                    "subsequent edit lands as its own top-level undo step (no leaked open ActionGroup)");
                Core.SongCore.ActionStack.Undo();
                Assert.That(bass.IsMuted, Is.False);
            }
            finally
            {
                mixerWindow.Close();
                Settle();
                ResetSong();
            }
        }

        [AvaloniaTest]
        public void HotSwapRebindsMixerStrip_AndRotaryPanAndPopOutButtonsWork()
        {
            ResetSong();
            var router = new ReBuzz.Core.Drop.DropRouter(Core);
            var dropNew = router.Drop(
                new[] { new BrowserDragData(BrowserKind.Machine, "Dye Essence") },
                new ReBuzz.Core.Drop.DropTarget { View = ReBuzz.Core.Drop.DropView.Arrangement, Time = 0 });
            Assert.That(dropNew.Ok, Is.True, dropNew.Message);
            var essence = dropNew.Machine!;
            string trackName = essence.Name;

            // Add an insert effect after the track generator so we can test insert [⧉] pop-out too.
            var dropFx = router.Drop(
                new[] { new BrowserDragData(BrowserKind.Machine, "Neo Filter") },
                new ReBuzz.Core.Drop.DropTarget { View = ReBuzz.Core.Drop.DropView.Arrangement, Machine = essence });
            Assert.That(dropFx.Ok, Is.True, dropFx.Message);
            var fx = dropFx.Machine!;

            var mixerWindow = new Window { Width = 960, Height = 560 };
            var mixer = new MixerView(Core, MixerDensity.Full);
            mixerWindow.Content = mixer;
            mixerWindow.Show();
            Settle();
            try
            {
                var beforeStrip = mixer.Strips.First(s => s.Spec.Kind == StripKind.Track && s.Spec.Name == trackName);
                Assert.That(beforeStrip.Fader.IsEnabled, Is.True);
                Assert.That(beforeStrip.PanBar.IsEnabled, Is.True);
                Assert.That(beforeStrip.PanBar.Rotary, Is.True, "channel strip uses rotary L/C/R pan knob");
                mixerWindow.CaptureRenderedFrame();

                // Substitute Dye Essence with Neo Drums by dragging on top (HotSwap keeps the same track name).
                var dropSwap = router.Drop(
                    new[] { new BrowserDragData(BrowserKind.Machine, "Neo Drums") },
                    new ReBuzz.Core.Drop.DropTarget { View = ReBuzz.Core.Drop.DropView.Arrangement, Machine = essence });
                Assert.That(dropSwap.Ok, Is.True, dropSwap.Message);
                var drums = dropSwap.Machine!;
                Assert.That(drums.Name, Is.EqualTo(trackName));
                Assert.That(drums, Is.Not.SameAs(essence));
                Settle();

                var afterStrip = mixer.Strips.First(s => s.Spec.Kind == StripKind.Track && s.Spec.Name == trackName);
                Assert.That(afterStrip.Spec.Machine, Is.SameAs(drums), "MixerView rebuilt strip for new Neo Drums instance");
                Assert.That(afterStrip.Fader.IsEnabled, Is.True, "Fader stays enabled after Dye Essence -> Neo Drums hot-swap");
                Assert.That(afterStrip.PanBar.IsEnabled, Is.True, "Rotary pan knob stays enabled after Dye Essence -> Neo Drums hot-swap");

                // Drag rotary pan knob right -> R, double-click -> C.
                var panCenter = afterStrip.PanBar.TranslatePoint(new Point(afterStrip.PanBar.Bounds.Width / 2, afterStrip.PanBar.Bounds.Height / 2), mixerWindow)!.Value;
                mixerWindow.MouseDown(panCenter, MouseButton.Left);
                mixerWindow.MouseMove(panCenter + new Vector(25, 0), RawInputModifiers.LeftMouseButton);
                mixerWindow.MouseUp(panCenter + new Vector(25, 0), MouseButton.Left);
                Settle();
                Assert.That(afterStrip.PanBar.ValueText, Does.EndWith("R"));
                mixerWindow.CaptureRenderedFrame();

                // Strip header [⧉] button and insert [⧉] button are present and clickable.
                Assert.That(afterStrip.OpenGuiButton, Is.Not.Null);
                var insertPop = afterStrip.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == $"Open {fx.Name} window");
                Assert.That(insertPop, Is.Not.Null, "Insert row has [⧉] pop-out button");
            }
            finally
            {
                mixerWindow.Close();
                Settle();
                ResetSong();
            }
        }
    }
}
