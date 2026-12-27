// Fork (AUD3-05, #351): gate tests for Detail ▸ Device consolidation, docked card packing, special parameter rendering,
// Neo Plug >64 searchable parameter browser + slot remapping + empty plug-in picker + engine hygiene, PresetsWindow P0-02,
// ParameterVisibility, and MachineWindowFit dynamic child height re-evaluation.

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
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Buzz.MachineInterface;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using NeoBuzz.Plug;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Parameters;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Device;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    public class Aud3DevicePlugTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, $"{gear} loads");
            return machine!;
        }

        static void Remove(MachineCore machine)
        {
            if (machine == null) return;
            Core.UiHost.CloseWindows(machine);
            Core.UiHost.ReleaseMachine(machine);
            if (Core.SongCore.MachinesList.Contains(machine))
                Core.SongCore.DeleteMachines(new[] { machine });
            Dispatcher.UIThread.RunJobs();
        }

        static void Pump(Window w = null)
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                w?.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static int UndoSteps => Core.SongCore.ActionStack.Actions.Count();

        // ------------------------------------------------------------------ 1. Detail ▸ Device defaults to Parameters + 1-click Editor / Plug-in UI + ManifestEditor retirement + polling pause

        sealed class StubNativeEditorPlugin : IBuzzMachine, IBuzzMachineNativeEditor
        {
            public int Support = 3;
            public int EditorSupport(string api) => Support;
            public INativeEditorSession OpenEditor(string api, bool floating, IntPtr parent, double scale, string title, out string error)
            {
                error = null;
                return null;
            }
        }

        sealed class StubEditorWindow : IPluginEditorWindow
        {
            public bool Open = true;
            public int Raises;
            public bool IsOpen => Open;
            public INativeEditorSession Session => null;
            public event Action Closed;
            public void Raise() => Raises++;
            public void Close() { if (!Open) return; Open = false; Closed?.Invoke(); }
        }

        sealed class StubEditorPlatform : IPluginEditorPlatform
        {
            public string Api { get; set; } = "hwnd";
            public int EmbedCalls;
            public List<StubEditorWindow> Windows = new();
            public IPluginEditorWindow ShowEmbedded(IMachine machine, IBuzzMachineNativeEditor editor, string title, WindowPlacement? at, out string error)
            {
                EmbedCalls++;
                error = null;
                var w = new StubEditorWindow();
                Windows.Add(w);
                return w;
            }
            public IPluginEditorWindow ShowFloating(IMachine machine, IBuzzMachineNativeEditor editor, string title, out string error)
            {
                error = "unused";
                return null;
            }
        }

        [AvaloniaTest]
        public void DetailDeviceDefaultsToParametersExposesEditorForNeoAndPluginGuisAndRetiresManifestEditorForGuiMachines()
        {
            // All Neo machines with their own GUIFactory report ManifestEditorSettings.Available == false.
            var guiDlls = Core.MachineDLLs.Values.Where(d => d?.Info != null && ManifestEditorSettings.HasOwnGui(d)).ToList();
            Assert.That(guiDlls.Count, Is.GreaterThanOrEqualTo(50), "all GUI Neo machines are loaded");
            foreach (var dll in guiDlls)
                Assert.That(ManifestEditorSettings.Available(dll), Is.False, $"{dll.Name} has its own NeoEditor so ManifestEditor is retired");

            var poly = Add("Neo Poly", "AUD3 Poly Ed");
            var plug = Add("Neo Plug", "AUD3 Plug Ed");
            var realPlugManaged = plug.ManagedMachine;
            var oldPluginEditors = StudioMachineUiHost.PluginEditors;
            var stubPlatform = new StubEditorPlatform();
            StudioMachineUiHost.PluginEditors = new PluginEditorController(stubPlatform);
            try
            {
                // NeoEditor machine: defaults to Parameters, shows 1-click Editor button, opens standalone NeoEditor window.
                var polyPage = new DevicePage(poly, floating: false);
                var w1 = new Window { Width = 1100, Height = 340, Content = polyPage };
                w1.Show();
                Pump(w1);
                try
                {
                    Assert.That(polyPage.EditorShown, Is.False, "defaults to Parameters mode");
                    Assert.That(polyPage.EditorButton.IsVisible, Is.True);
                    Assert.That(polyPage.EditorButton.Content, Is.EqualTo("Editor"));
                    polyPage.EditorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(w1);
                    Assert.That(StudioMachineUiHost.GuiWindowOf(poly), Is.Not.Null, "1-click Editor opens standalone NeoEditor window");
                }
                finally { w1.Close(); }

                // Hosted VST3/CLAP plug-in with native GUI: PluginEditors.Has(m) makes Plug-in UI button visible and opens native editor.
                plug.ManagedMachine = new StubNativeEditorPlugin { Support = 3 };
                var plugPage = new DevicePage(plug, floating: false);
                var w2 = new Window { Width = 1100, Height = 340, Content = plugPage };
                w2.Show();
                Pump(w2);
                try
                {
                    Assert.That(DevicePage.HasEditor(plug), Is.True);
                    Assert.That(plugPage.EditorButton.IsVisible, Is.True);
                    Assert.That(plugPage.EditorButton.Content, Is.EqualTo("Plug-in UI"));
                    plugPage.EditorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(w2);
                    Assert.That(stubPlatform.EmbedCalls, Is.EqualTo(1), "1-click Plug-in UI opens hosted native editor");
                    plugPage.EditorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.That(stubPlatform.Windows[0].Raises, Is.EqualTo(1), "second click raises the existing native editor window");
                }
                finally { w2.Close(); }
            }
            finally
            {
                plug.ManagedMachine = realPlugManaged;
                StudioMachineUiHost.PluginEditors = oldPluginEditors;
                Remove(plug);
                Remove(poly);
            }
        }

        [AvaloniaTest]
        public void DeviceDockDefersConstructionWhileHiddenAndDeviceViewPausesPollingWhenNotVisible()
        {
            using var restore = Studio.AfterTest(Studio.ResetPanels);
            var filter = Add("Neo Filter", "AUD3 Poll Filter");
            var dock = new DeviceDock(Core) { IsVisible = false };
            var hostBorder = new Border { Child = dock };
            var window = new Window { Width = 1000, Height = 360, Content = hostBorder };
            window.Show();
            Pump(window);
            try
            {
                // Selection changes while DeviceDock is hidden: no DevicePage constructed yet.
                StudioSelection.For(Core).SelectMachine(filter, this);
                Pump(window);
                Assert.That(dock.Page, Is.Null, "DeviceDock defers DevicePage construction while hidden");

                // Making DeviceDock visible constructs DevicePage immediately and starts polling.
                dock.IsVisible = true;
                Pump(window);
                Assert.That(dock.Page?.Machine, Is.SameAs(filter));
                var view = dock.Page!.Parameters;
                Assert.That(view.IsPolling, Is.True, "polling runs while visible");

                // Hiding an ancestor pauses DeviceView.poll immediately.
                hostBorder.IsVisible = false;
                Pump(window);
                Assert.That(view.IsPolling, Is.False, "polling pauses when ancestor is hidden (!IsEffectivelyVisible)");

                // Showing ancestor resumes polling.
                hostBorder.IsVisible = true;
                Pump(window);
                Assert.That(view.IsPolling, Is.True, "polling resumes when visible again");
            }
            finally
            {
                StudioSelection.For(Core).Clear(this);
                window.Close();
                Remove(filter);
            }
        }

        // ------------------------------------------------------------------ 2. PickMacros, Macros & Pinned strip, track/input pinning, and Commands menu

        [AvaloniaTest]
        public void PickMacrosSelectsFilter1CutoffAndResonanceOnNeoPolyAndMacro1To4OnNeoPatchAndDyeEssence()
        {
            var poly = Add("Neo Poly", "AUD3 Macros Poly");
            var patch = Add("Neo Patch", "AUD3 Macros Patch");
            var dye = Add("Dye Essence", "AUD3 Macros Dye");
            try
            {
                var polyLayout = DeviceLayout.Build(poly);
                var polyFullNames = polyLayout.Macros.Select(p => p.FullName).ToList();
                var polyLabels = polyLayout.Macros.Select(p => p.MacroLabel).ToList();
                Assert.That(polyFullNames, Does.Contain("F1 cutoff").And.Contain("F1 reso"), "Neo Poly picks Filter 1 Cutoff and Resonance");
                Assert.That(polyLabels, Does.Contain("Filter Cutoff").And.Contain("Resonance"), "disambiguated labels");
                Assert.That(polyFullNames, Does.Not.Contain("Accent threshold").And.Not.Contain("Slide time"), "inactive Acid params excluded");

                var patchMacros = DeviceLayout.Build(patch).Macros.Select(p => p.FullName).Take(4).ToList();
                Assert.That(patchMacros, Is.EqualTo(new[] { "Macro 1", "Macro 2", "Macro 3", "Macro 4" }));

                var dyeMacros = DeviceLayout.Build(dye).Macros.Select(p => p.FullName).Take(4).ToList();
                Assert.That(dyeMacros, Is.EqualTo(new[] { "Macro 1", "Macro 2", "Macro 3", "Macro 4" }));
            }
            finally
            {
                Remove(dye);
                Remove(patch);
                Remove(poly);
            }
        }

        [AvaloniaTest]
        public void MacrosAndPinnedStripConsolidatesGlobalTrackAndInputPinsAndCommandsButtonExposesMachineCommands()
        {
            var src = Add("Neo Poly", "AUD3 Pin Src");
            var delay = Add("Neo Delay", "AUD3 Pin Delay");
            var analyzer = Add("Neo Analyzer", "AUD3 Cmd Analyzer");
            Core.SongCore.ConnectMachines(src, delay, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            delay.TrackCount = 2;
            var page = new DevicePage(delay, floating: false);
            var window = new Window { Width = 1200, Height = 340, Content = page };
            window.Show();
            Pump(window);
            try
            {
                var view = page.Parameters;
                view.QuickOpen = true;
                Pump(window);
                Assert.That(view.QuickStrip.IsVisible, Is.True);
                Assert.That(view.MacroCells.Count, Is.GreaterThanOrEqualTo(4));

                var inputParam = view.Layout.All.First(p => p.IsInput);
                var trackParam = view.Layout.All.First(p => p.IsTrack && p.Track == 1);
                Assert.That(inputParam.CanPin, Is.True, "input parameters can be pinned");
                Assert.That(trackParam.CanPin, Is.True, "track parameters can be pinned");
                Assert.That(inputParam.LockKey, Does.StartWith("I:"));
                Assert.That(trackParam.PinKey, Does.StartWith("T:"));

                // Context menu shows _Pin (renamed from _Pin to Inspector).
                var menu = DeviceMenus.ForParam(delay, trackParam, null, null);
                var headers = menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToList();
                Assert.That(headers, Does.Contain("_Pin").And.Not.Contain("_Pin to Inspector"));

                Assert.That(DeviceMenus.SetPinned(Core.PinStore, delay.Name, inputParam, true), Is.True);
                Assert.That(DeviceMenus.SetPinned(Core.PinStore, delay.Name, trackParam, true), Is.True);
                Pump(window);
                Assert.That(view.PinnedCells.Select(c => c.Param), Does.Contain(inputParam).And.Contain(trackParam));

                var unpinMenu = DeviceMenus.ForParam(delay, trackParam, null, null);
                Assert.That(unpinMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!), Does.Contain("_Unpin"));

                // Collapsible quick strip.
                view.QuickOpen = false;
                Pump(window);
                Assert.That(view.MacroCells, Is.Empty);
                view.QuickOpen = true;
                Pump(window);
                Assert.That(view.MacroCells, Is.Not.Empty);

                // Commands button exposes machine.Commands (e.g. Neo Analyzer's Reset integrated loudness).
                var analyzerPage = new DevicePage(analyzer, floating: false);
                Assert.That(analyzerPage.CommandsButton.IsVisible, Is.True);
                var cmdMenu = DeviceMenus.Commands(analyzer, null);
                var cmdHeaders = cmdMenu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
                Assert.That(cmdHeaders, Does.Contain("Reset integrated loudness"));
            }
            finally
            {
                Core.PinStore?.Clear();
                window.Close();
                Remove(analyzer);
                Remove(delay);
                Remove(src);
            }
        }

        // ------------------------------------------------------------------ 3. Docked card packing (FM6 Algorithm), Neo Amp Engine, Neo Delay 0-track, Neo Analyzer Reset, Neo Tune 12-note mask, List (cont.) & NameCap, Attributes Other...

        [AvaloniaTest]
        public void NeoFm6At340PointsRendersAlgorithmInOneCardAndNeoAmpHidesDeprecatedEngine()
        {
            var fm = Add("Neo FM6", "AUD3 FM6 Cards");
            var amp = Add("Neo Amp", "AUD3 Amp Hidden");
            var page = new DevicePage(fm, floating: false);
            var window = new Window { Width = 1280, Height = 340, Content = page };
            window.Show();
            Pump(window);
            try
            {
                Assert.That(DeviceView.ExplainHeight, Is.EqualTo(22));
                var algCards = page.Parameters.Cards.Shown.Where(s => s.Card.Section.Name == "Algorithm").ToList();
                Assert.That(algCards.Count, Is.EqualTo(1),
                    $"Algorithm (1 toggle + 3 knobs) stays 1 card at 340 pt instead of splitting: {string.Join(", ", algCards.Select(c => c.Card.Title))}");
                Assert.That(algCards[0].Card.Title, Is.EqualTo("Algorithm"));
                Assert.That(algCards[0].Card.Params.Count, Is.EqualTo(4));

                var ampLayout = DeviceLayout.Build(amp);
                Assert.That(ampLayout.All.Any(p => p.Parameter.Name == "Engine"), Is.False, "Neo Amp's deprecated 'Not shown.' Engine parameter is hidden");
            }
            finally
            {
                window.Close();
                Remove(amp);
                Remove(fm);
            }
        }

        [AvaloniaTest]
        public void NeoDelayAtZeroTracksShowsAddTapAffordanceAndTableScrollerScrollsHorizontally()
        {
            var delay = Add("Neo Delay", "AUD3 Delay Zero");
            Assert.That(delay.TrackCount, Is.EqualTo(0));
            var page = new DevicePage(delay, floating: false);
            var window = new Window { Width = 1100, Height = 340, Content = page };
            window.Show();
            Pump(window);
            try
            {
                var cards = page.Parameters.Cards;
                Assert.That(cards.TableCard, Is.Not.Null, "Tracks (0) card is shown even when TrackCount == 0");
                Assert.That(cards.AddTrackButton, Is.Not.Null);
                Assert.That(cards.AddTrackButton!.Content, Is.EqualTo("+ Add Tap"));

                int steps = UndoSteps;
                cards.AddTrackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                Assert.That(delay.TrackCount, Is.EqualTo(1), "clicking + Add Tap creates Tap 1");
                Assert.That(UndoSteps, Is.EqualTo(steps + 1), "as 1 undo step");
                var innerScroller = cards.TableCard!.GetVisualDescendants().OfType<ScrollViewer>().First();
                Assert.That(innerScroller.HorizontalScrollBarVisibility, Is.EqualTo(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto));

                Core.SongCore.ActionStack.Undo();
                page.Parameters.Refresh();
                Pump(window);
                Assert.That(delay.TrackCount, Is.EqualTo(0));
                Assert.That(cards.AddTrackButton, Is.Not.Null);
            }
            finally
            {
                window.Close();
                Remove(delay);
            }
        }

        [AvaloniaTest]
        public void NeoAnalyzerResetTriggersInASingleClickAndNeoTuneCustomNotesRendersTwelveNoteToggles()
        {
            var analyzer = Add("Neo Analyzer", "AUD3 Analyzer Trig");
            var tune = Add("Neo Tune", "AUD3 Tune Mask");
            var aPage = new DevicePage(analyzer, floating: true);
            var aWin = new Window { Width = 800, Height = 520, Content = aPage };
            var tPage = new DevicePage(tune, floating: true);
            var tWin = new Window { Width = 920, Height = 640, Content = tPage };
            aWin.Show();
            tWin.Show();
            Pump(aWin);
            Pump(tWin);
            try
            {
                // Neo Analyzer Reset: momentary Trigger button (0 -> 1 -> 0 in a single click).
                var resetParam = DeviceTestKit.Param(aPage.Parameters, "Reset");
                Assert.That(resetParam.Kind, Is.EqualTo(DeviceKind.Trigger));
                var resetCell = DeviceTestKit.Cell(aWin, aPage.Parameters, resetParam);
                var resetFace = (DeviceChoice)resetCell.Face;
                Assert.That(resetFace.Mode, Is.EqualTo(DeviceChoice.Face.Trigger));

                // Feed signal into Neo Analyzer so peak > -100 dB, then trigger Reset in 1 click and run 1 silent block.
                var managed = (IBuzzMachine)analyzer.ManagedMachine!;
                var workMethod = managed.GetType().GetMethod("Work", new[] { typeof(Sample[]), typeof(Sample[]), typeof(int), typeof(WorkModes) })!;
                var loud = Enumerable.Repeat(new Sample(16000f, 16000f), 256).ToArray();
                var outBuf = new Sample[256];
                for (int b = 0; b < 8; b++) workMethod.Invoke(managed, new object[] { outBuf, loud, 256, WorkModes.WM_READWRITE });
                var readingsProp = managed.GetType().GetProperty("Readings")!;
                var beforePeak = ((IReadOnlyDictionary<string, double>)readingsProp.GetValue(managed)!)["true_peak_dbtp"];
                Assert.That(beforePeak, Is.GreaterThan(-20.0), "analyzer recorded signal peak before reset");

                resetFace.PressTrigger();
                Assert.That(resetParam.Value, Is.EqualTo(1), "pulsed high immediately on single click");
                var silent = new Sample[256];
                for (int b = 0; b < 8; b++) workMethod.Invoke(managed, new object[] { outBuf, silent, 256, WorkModes.WM_READWRITE });
                var afterPeak = ((IReadOnlyDictionary<string, double>)readingsProp.GetValue(managed)!)["true_peak_dbtp"];
                Assert.That(afterPeak, Is.LessThan(beforePeak - 30.0), "single click reset held peak readings");

                Thread.Sleep(80);
                Pump(aWin);
                Assert.That(resetParam.Value, Is.EqualTo(0), "momentary trigger automatically returns to 0");

                // Neo Tune Custom notes: 12-note C..B toggle strip.
                var customNotes = DeviceTestKit.Param(tPage.Parameters, "Custom notes");
                Assert.That(customNotes.Kind, Is.EqualTo(DeviceKind.NoteMask));
                var maskCell = DeviceTestKit.Cell(tWin, tPage.Parameters, customNotes);
                var maskFace = (DeviceChoice)maskCell.Face;
                Assert.That(maskFace.Mode, Is.EqualTo(DeviceChoice.Face.NoteMask));
                Assert.That(maskFace.NoteToggleCount, Is.EqualTo(12));

                int beforeMask = customNotes.Value;
                int steps = UndoSteps;
                var cSharpLocal = maskFace.CellBounds(1).Center;
                var cSharpWin = maskFace.TranslatePoint(cSharpLocal, tWin)!.Value;
                MachineViewTests.Click(tWin, cSharpWin);
                Pump(tWin);
                Assert.That(customNotes.Value, Is.EqualTo(beforeMask ^ (1 << 1)), "clicking C# toggles bit 1");
                Assert.That(UndoSteps, Is.EqualTo(steps + 1), "1 undo step");
                Core.SongCore.ActionStack.Undo();
                Assert.That(customNotes.Value, Is.EqualTo(beforeMask));
            }
            finally
            {
                tWin.Close();
                aWin.Close();
                Remove(tune);
                Remove(analyzer);
            }
        }

        [AvaloniaTest]
        public void DeviceListRepeatsContinuedGroupHeaderScalesNameCapAndMenusSupportAttributesOtherAndPastePreset()
        {
            var dye = Add("Dye Essence", "AUD3 List Cont");
            var page = new DevicePage(dye, floating: false);
            page.Parameters.SetMode(Mode.List, remember: false);
            var window = new Window { Width = 1100, Height = 260, Content = page };
            window.Show();
            Pump(window);
            try
            {
                var list = page.Parameters.List;
                Assert.That(list.ContinuationHeaders.Count, Is.GreaterThan(0), "a multi-column section repeats '<Group> (cont.)' at column 2 top");
                Assert.That(list.ContinuationHeaders.All(h => h.Title.EndsWith(" (cont.)", StringComparison.Ordinal) && h.Bounds.Y == 0), Is.True);
                Assert.That(DeviceList.NameCap(320), Is.EqualTo(160));
                Assert.That(DeviceList.NameCap(560), Is.EqualTo(560 * 0.42).Within(0.01));
                Assert.That(DeviceList.NameCap(800), Is.EqualTo(280));

                // Paste Preset Opening synchronous completion (no async race disabling Paste when valid clipboard XML is present).
                var filter = Add("Neo Filter", "AUD3 Paste Filter");
                try
                {
                    var clip = TopLevel.GetTopLevel(window)?.Clipboard;
                    if (clip != null)
                    {
                        var preset = new Preset(filter, false, true);
                        clip.SetTextAsync(preset.ToXml()).GetAwaiter().GetResult();
                        var pMenu = DeviceMenus.Presets(filter, window, null);
                        pMenu.Open(page.PresetsButton);
                        Pump(window);
                        var pasteItem = pMenu.Items.OfType<MenuItem>().First(i => (string)i.Header! == "_Paste Preset");
                        Assert.That(pasteItem.IsEnabled, Is.True, "Paste Preset enables cleanly on Opening without race");
                        pMenu.Close();
                    }
                }
                finally { Remove(filter); }
            }
            finally
            {
                window.Close();
                Remove(dye);
            }
        }

        // ------------------------------------------------------------------ 4. Neo Plug >64 parameter browser, slot mapping, empty picker, and audio hygiene

        sealed class TempPlugDir : IDisposable
        {
            public readonly string Dir;
            readonly string oldDir, oldStd, oldPath;

            public TempPlugDir(string tag)
            {
                Dir = TestTemp.Path($"aud3-plug-{tag}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(Dir);
                oldDir = Environment.GetEnvironmentVariable("NEOBUZZ_PLUGIN_DIR");
                oldStd = Environment.GetEnvironmentVariable("NEOBUZZ_PLUGIN_STANDARD");
                oldPath = Environment.GetEnvironmentVariable("NEOBUZZ_PLUGIN_PATH");
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_DIR", Dir);
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_STANDARD", "0");
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_PATH", null);
                File.WriteAllText(Path.Combine(Dir, "library.json"),
                    "{\"Format\":1,\"Modules\":[" +
                    "{\"Path\":\"mock://params=100;lat=64;inst=1;gui=1;name=Synth_100;vendor=Tests\",\"Size\":1,\"Modified\":1,\"Classes\":[{\"Format\":\"clap\",\"Path\":\"mock://params=100;lat=64;inst=1;gui=1;name=Synth_100;vendor=Tests\",\"Id\":\"mock.synth100\",\"Name\":\"Synth 100\",\"Vendor\":\"Tests\",\"Display\":\"Tests/Synth 100 (CLAP)\",\"Instrument\":true,\"Params\":100,\"Inputs\":0,\"Outputs\":2}]}," +
                    "{\"Path\":\"mock://params=90;lat=32;inst=0;gui=1;name=FX_90;vendor=Tests\",\"Size\":1,\"Modified\":1,\"Classes\":[{\"Format\":\"clap\",\"Path\":\"mock://params=90;lat=32;inst=0;gui=1;name=FX_90;vendor=Tests\",\"Id\":\"mock.fx90\",\"Name\":\"FX 90\",\"Vendor\":\"Tests\",\"Display\":\"Tests/FX 90 (CLAP)\",\"Instrument\":false,\"Params\":90,\"Inputs\":2,\"Outputs\":2}]}" +
                    "],\"Blocked\":[]}");
                PlugLibrary.Reload();
            }

            public void Dispose()
            {
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_DIR", oldDir);
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_STANDARD", oldStd);
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_PATH", oldPath);
                PlugLibrary.Reload();
                try { Directory.Delete(Dir, true); } catch (Exception) { }
            }
        }

        [AvaloniaTest]
        public void NeoPlugEmptyPickerLoads100ParamPluginEditsAndBindsParam80AndRoundTripsThroughNbl()
        {
            using var newSongAfter = Studio.NewSongAfter();
            using var plugDir = new TempPlugDir("browser");
            string nblPath = TestTemp.Path($"aud3-neoplug-{Guid.NewGuid():N}.nbl");

            var plug = Add("Neo Plug", "AUD3 NeoPlug 100");
            var page = new DevicePage(plug, floating: true);
            var window = new Window { Width = 960, Height = 640, Content = page };
            window.Show();
            Pump(window);
            try
            {
                var view = page.Parameters;
                var host = plug.ManagedMachine as IPluginParameterHost;
                Assert.That(host, Is.Not.Null);
                Assert.That(host!.HasLoadedPlugin, Is.False);

                // Empty Neo Plug shows interactive searchable plug-in picker.
                Assert.That(view.NothingLoadedShown, Is.True);
                Assert.That(view.PluginChooser, Is.Not.Null);
                Assert.That(view.PluginChooser.FilteredPlugins, Does.Contain("Tests/Synth 100 (CLAP)"));
                view.PluginChooser.SearchBox.Text = "Synth 100";
                Pump(window);
                Assert.That(view.PluginChooser.FilteredPlugins, Is.EqualTo(new[] { "Tests/Synth 100 (CLAP)" }));

                int stepsBeforeLoad = UndoSteps;
                Assert.That(view.PluginChooser.ChooseSelected(), Is.True);
                Pump(window);
                Assert.That(host.HasLoadedPlugin, Is.True);
                Assert.That(host.ParameterCount, Is.EqualTo(100));
                Assert.That(UndoSteps, Is.EqualTo(stepsBeforeLoad + 1), "choosing a plug-in records 1 undo step");
                Assert.That(view.NothingLoadedShown, Is.False);
                Assert.That(page.BrowseParametersButton.IsVisible, Is.True);
                Assert.That(page.BrowseParametersButton.Content, Is.EqualTo("Browse All Parameters (100)"));

                // Undo returns to empty NothingLoaded picker; Redo reloads the 100-parameter plug-in.
                Core.SongCore.ActionStack.Undo();
                view.Rebuild();
                Pump(window);
                Assert.That(host.HasLoadedPlugin, Is.False);
                Assert.That(view.NothingLoadedShown, Is.True);
                Core.SongCore.ActionStack.Redo();
                view.Rebuild();
                Pump(window);
                Assert.That(host.HasLoadedPlugin, Is.True);

                // Open searchable >64 parameter browser, find parameter #80 ("Param 80", index 79), edit live, and bind to Slot 5 (index 4).
                page.BrowseParametersButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                Assert.That(view.PluginBrowserOpen, Is.True);
                Assert.That(view.PluginBrowser.AllParameters.Count, Is.EqualTo(100));

                view.PluginBrowser.SearchBox.Text = "Param 80";
                Pump(window);
                var p80 = view.PluginBrowser.FilteredParameters.Single(p => p.Name == "Param 80");
                Assert.That(p80.Index, Is.EqualTo(79));
                Assert.That(p80.BoundSlot, Is.EqualTo(-1), "parameter #80 starts unbound (>64)");

                view.PluginBrowser.SetParameterValue(p80.Id, 0.77);
                Assert.That(host.GetParameterNormalized(p80.Id), Is.EqualTo(0.77).Within(0.002), "parameter #80 edited live while unbound");

                Assert.That(view.PluginBrowser.BindToSlot(p80.Id, 4), Is.True, "bind parameter #80 into Slot 5 (index 4)");
                Pump(window);
                var rebound80 = host.GetParameters().Single(p => p.Id == p80.Id);
                Assert.That(rebound80.BoundSlot, Is.EqualTo(4));
                var slot5Param = plug.ParameterGroups[1].Parameters[4];
                Assert.That(slot5Param.Name, Is.EqualTo("Param 80"), "engine Slot 5 renamed to Param 80");
                Assert.That(view.Layout.All.Any(p => p.Parameter.IndexInGroup == 4 && p.FullName == "Param 80"), Is.True);

                // Full .nbl round-trip preserves both Slot 5 -> Param 80 binding and Param 80's 0.77 value!
                Core.SaveSongCopy(nblPath);
                window.Close();

                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                Core.Modified = false;
                Assert.That(Core.TryOpenSongFile(nblPath), Is.True);
                Pump();
                var reloaded = Core.SongCore.MachinesList.First(m => m.Name == "AUD3 NeoPlug 100");
                var reloadedHost = (IPluginParameterHost)reloaded.ManagedMachine!;
                Assert.That(reloadedHost.ParameterCount, Is.EqualTo(100));
                var reloaded80 = reloadedHost.GetParameters().Single(p => p.Name == "Param 80");
                Assert.That(reloaded80.BoundSlot, Is.EqualTo(4), ".nbl round-trip kept parameter #80 bound to Slot 5");
                Assert.That(reloaded80.NormalizedValue, Is.EqualTo(0.77).Within(0.005), ".nbl round-trip kept parameter #80 value");
                Assert.That(reloaded.ParameterGroups[1].Parameters[4].Name, Is.EqualTo("Param 80"));
            }
            finally
            {
                Dialogs.Responder = null;
                if (window.IsVisible) window.Close();
                try { if (File.Exists(nblPath)) File.Delete(nblPath); } catch (IOException) { }
            }
        }

        [AvaloniaTest]
        public void NeoPlugEventQueueIsLockFreeBeatPosTracksPlayPositionAndDryRingAdvancesUnderGateContention()
        {
            using var plugDir = new TempPlugDir("hygiene");
            var fx = Add("Neo Plug FX", "AUD3 PlugFX Hygiene");
            try
            {
                var plugAsm = fx.ManagedMachine!.GetType().Assembly;
                // 1. PlugEventQueue has zero lock fields and preserves FIFO + note-on reserve under stress.
                var queueDef = plugAsm.GetType("NeoBuzz.Plug.PlugEventQueue`1")!;
                var queueType = queueDef.MakeGenericType(typeof(int));
                var lockFields = queueType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .Where(f => f.FieldType == typeof(object)).ToList();
                Assert.That(lockFields, Is.Empty, "PlugEventQueue uses a lock-free ring with zero Monitor lock objects");

                var q = Activator.CreateInstance(queueType, 16, 4)!;
                var pushMethod = queueType.GetMethod("Push")!;
                var drainMethod = queueType.GetMethod("DrainTo")!;
                var countProp = queueType.GetProperty("Count")!;
                var droppedField = queueType.GetField("Dropped")!;

                for (int i = 0; i < 20; i++) pushMethod.Invoke(q, new object[] { i + 1, true });
                Assert.That((int)countProp.GetValue(q)!, Is.EqualTo(12), "note-ons stop 4 short of capacity 16");
                Assert.That((long)droppedField.GetValue(q)!, Is.EqualTo(8L));
                pushMethod.Invoke(q, new object[] { 999, false }); // NoteOff/CC always fits in the reserve!
                Assert.That((int)countProp.GetValue(q)!, Is.EqualTo(13));
                var drained = new int[32];
                var drainArgs = new object[] { drained, 0, 32 };
                drainMethod.Invoke(q, drainArgs);
                Assert.That((int)drainArgs[1], Is.EqualTo(13));
                Assert.That(drained[0], Is.EqualTo(1));
                Assert.That(drained[12], Is.EqualTo(999));

                // 2. beatPos follows host Song.PlayPosition on seek/loop, and PlugMixStage dry delay ring keeps advancing during Gate contention.
                var host = (IPluginParameterHost)fx.ManagedMachine!;
                Assert.That(host.ChoosePlugin("Tests/FX 90 (CLAP)"), Is.True);
                var managed = fx.ManagedMachine!;
                var coreField = managed.GetType().GetField("core", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var plugCore = coreField.GetValue(managed)!;
                var gateField = plugCore.GetType().GetField("Gate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var mixRawProp = plugCore.GetType().GetProperty("MixRaw")!;
                var renderMethod = plugCore.GetType().GetMethod("Render")!;

                // Set Mix = 0% (100% latency-compensated dry, latency = 32 samples from mock://...;lat=32).
                mixRawProp.SetValue(plugCore, 0);
                var inBuf = new Sample[64];
                var outBuf = new Sample[64];

                // Warm up PlugMixStage's 20 ms (~882-sample) wet->dry and latency fade glides over 16 blocks (1024 samples).
                for (int b = 0; b < 16; b++)
                {
                    for (int i = 0; i < 64; i++) inBuf[i] = new Sample(1000 + b * 64 + i, 1000 + b * 64 + i);
                    renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 });
                }

                // Block 3 & 4: hold Gate on another thread to simulate state-save contention while audio renders ramp 3000..3063 and 4000..4063!
                object gateObj = gateField.GetValue(plugCore)!;
                var heldGate = new ManualResetEventSlim(false);
                var releaseGate = new ManualResetEventSlim(false);
                var locker = Task.Run(() =>
                {
                    lock (gateObj)
                    {
                        heldGate.Set();
                        releaseGate.Wait(5000);
                    }
                });
                Assert.That(heldGate.Wait(5000), Is.True);
                try
                {
                    for (int i = 0; i < 64; i++) inBuf[i] = new Sample(3000 + i, 3000 + i);
                    renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 }); // uses held once + mix.Skip
                    for (int i = 0; i < 64; i++) inBuf[i] = new Sample(4000 + i, 4000 + i);
                    renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 }); // advances dry ring with 4000..4063!
                }
                finally
                {
                    releaseGate.Set();
                    locker.Wait(5000);
                }

                // Block 5 after Gate releases: with latency=32, output[0..31] MUST be the delayed 4032..4063 from Block 4 (proving dry ring advanced during Gate contention!).
                for (int i = 0; i < 64; i++) inBuf[i] = new Sample(5000 + i, 5000 + i);
                renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 });
                Assert.That(outBuf[0].L, Is.EqualTo(4032f).Within(0.5f), "PlugMixStage dry delay ring advanced cleanly during Gate contention");
                Assert.That(outBuf[31].L, Is.EqualTo(4063f).Within(0.5f));
                Assert.That(outBuf[32].L, Is.EqualTo(5000f).Within(0.5f));

                // Verify beatPos tracks Song.PlayPosition across transport seeks and loop jumps.
                bool wasPlaying = Core.Playing;
                int oldPos = Core.SongCore.PlayPosition;
                int oldEnd = Core.SongCore.SongEnd;
                int oldLoopEnd = Core.SongCore.LoopEnd;
                using var wm = Studio.Own(new ReBuzz.Audio.WorkManager(Core, new ReBuzz.Audio.WorkThreadEngine(1), 0, Core.EngineSettings));
                try
                {
                    int tpb = Math.Max(1, Core.TPB);
                    Core.SongCore.SongEnd = 32 * tpb;
                    Core.SongCore.LoopEnd = 32 * tpb;
                    lock (ReBuzzCore.AudioLock) Core.Playing = true;
                    var audioBuf = new float[512];
                    for (int i = 0; i < 60 && !Core.Playing; i++) wm.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);
                    Assert.That(Core.Playing, Is.True, "transport started");

                    Core.SongCore.PlayPosition = 16 * tpb; // seek to beat 16 (commits on next tick boundary)
                    for (int i = 0; i < 60 && Core.SongCore.PlayPosition < 16 * tpb; i++) wm.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);
                    Assert.That(Core.SongCore.PlayPosition, Is.GreaterThanOrEqualTo(16 * tpb));
                    renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 });
                    var beatPosField = plugCore.GetType().GetField("beatPos", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    double afterBeat16 = (double)beatPosField.GetValue(plugCore)!;
                    Assert.That(afterBeat16, Is.GreaterThanOrEqualTo(16.0).And.LessThan(18.0), "beatPos jumped to seeked beat 16");

                    Core.SongCore.PlayPosition = 4 * tpb; // loop jump back to beat 4!
                    for (int i = 0; i < 60 && Core.SongCore.PlayPosition >= 8 * tpb; i++) wm.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);
                    Assert.That(Core.SongCore.PlayPosition, Is.InRange(4 * tpb, 6 * tpb));
                    renderMethod.Invoke(plugCore, new object[] { inBuf, null, outBuf, 64 });
                    double afterLoopJump = (double)beatPosField.GetValue(plugCore)!;
                    Assert.That(afterLoopJump, Is.GreaterThanOrEqualTo(4.0).And.LessThan(6.0), "beatPos snapped back to beat 4 on loop");
                }
                finally
                {
                    Core.Playing = wasPlaying;
                    Core.SongCore.PlayPosition = oldPos;
                    Core.SongCore.SongEnd = oldEnd;
                    Core.SongCore.LoopEnd = oldLoopEnd;
                    wm.Stop();
                }
            }
            finally
            {
                Remove(fx);
            }
        }

        // ------------------------------------------------------------------ 5. PresetsWindow P0-02, ParameterVisibility, and MachineWindowFit

        [AvaloniaTest]
        public void PresetsWindowLoadsAsOneUndoStepAndEnterNeverSilentlyOverwritesSelectedUserPreset()
        {
            string oldRoot = PresetStore.RootFolder;
            PresetStore.RootFolder = TestTemp.Path($"aud3-prs-{Guid.NewGuid():N}");
            var filter = Add("Neo Filter", "AUD3 Presets Filter");
            try
            {
                var cutoff = filter.ParameterGroups[1].Parameters.First(p => p.Name == "Cutoff");
                int savedVal = cutoff.MinValue + 123;
                cutoff.SetValue(0, savedVal);
                filter.SetPreset("AUD3 My Preset", new Preset(filter, false, true) { Comment = "keep me safe" });

                // Move machine away from saved preset so an accidental overwrite would clobber savedVal with dirtyVal!
                int dirtyVal = cutoff.MaxValue - 50;
                cutoff.SetValue(0, dirtyVal);
                Assert.That(cutoff.GetValue(0), Is.EqualTo(dirtyVal));

                var w = new PresetsWindow(filter);
                w.Show();
                Pump(w);
                try
                {
                    // Legacy CB1 *.prs filter is gone.
                    Assert.That(PresetsWindow.ImportFileTypes.SelectMany(f => f.Patterns ?? Array.Empty<string>()), Is.EqualTo(new[] { "*.prs.xml" }));

                    // Selecting a user preset and pressing Enter in nameBox (or list) LOADS it as 1 undo step instead of overwriting!
                    w.Select("AUD3 My Preset");
                    Pump(w);
                    int steps = UndoSteps;
                    w.NameBox.Focus();
                    w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(w);

                    Assert.That(cutoff.GetValue(0), Is.EqualTo(savedVal), "Enter loaded the selected user preset instead of overwriting it");
                    Assert.That(UndoSteps, Is.EqualTo(steps + 1), "Load recorded 1 undo step");
                    Assert.That(filter.GetPreset("AUD3 My Preset").GetValueOrDefault(cutoff, 0), Is.EqualTo(savedVal), "stored user preset untouched");

                    Core.SongCore.ActionStack.Undo();
                    Assert.That(cutoff.GetValue(0), Is.EqualTo(dirtyVal), "Undo reverts loaded preset");

                    // Clicking Load button applies preset as 1 undo step.
                    cutoff.SetValue(0, dirtyVal);
                    w.LoadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(w);
                    Assert.That(cutoff.GetValue(0), Is.EqualTo(savedVal));
                    Core.SongCore.ActionStack.Undo();
                    Assert.That(cutoff.GetValue(0), Is.EqualTo(dirtyVal), "Load button applied as 1 undoable step");
                    Core.SongCore.ActionStack.Redo();
                    Assert.That(cutoff.GetValue(0), Is.EqualTo(savedVal));

                    // Clicking Update prompts confirmation; answering No leaves the saved user preset untouched!
                    cutoff.SetValue(0, dirtyVal);
                    bool asked = false;
                    Dialogs.Responder = (msg, cap, btns) => { asked = true; return UserAnswer.No; };
                    w.UpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(w);
                    Assert.That(asked, Is.True, "Update asks for overwrite confirmation");
                    Assert.That(filter.GetPreset("AUD3 My Preset").GetValueOrDefault(cutoff, 0), Is.EqualTo(savedVal), "No cancels overwrite");

                    // Answering Yes updates the user preset.
                    Dialogs.Responder = (msg, cap, btns) => UserAnswer.Yes;
                    w.UpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(w);
                    Assert.That(filter.GetPreset("AUD3 My Preset").GetValueOrDefault(cutoff, 0), Is.EqualTo(dirtyVal), "Yes confirms overwrite");
                }
                finally
                {
                    Dialogs.Responder = null;
                    w.Close();
                }
            }
            finally
            {
                PresetStore.RootFolder = oldRoot;
                Remove(filter);
            }
        }

        sealed class NullDllStubGroup : IParameterGroup
        {
            public IMachine Machine => null;
            public ParameterGroupType Type => ParameterGroupType.Global;
            public System.Collections.ObjectModel.ReadOnlyCollection<IParameter> Parameters { get; } = new(Array.Empty<IParameter>());
            public int TrackCount { get => 1; set { } }
        }

        sealed class NullDllStubParam : IParameter
        {
            public IParameterGroup Group { get; } = new NullDllStubGroup();
            public int IndexInGroup => 0;
            public ParameterType Type => ParameterType.Word;
            public string Name => "Cutoff";
            public string Description => "";
            public int MinValue => 0;
            public int MaxValue => 100;
            public int NoValue => 65535;
            public ParameterFlags Flags => ParameterFlags.State;
            public int DefValue => 50;
            public int GetValue(int track) => 50;
            public void SetValue(int track, int value) { }
            public string DescribeValue(int value) => value.ToString();
            public string GetDisplayName(int track) => Name;
            public void BindToMIDIController(int track, int mcindex) { }
            public void BindToMIDIController(int track, int channel, int controller) { }
            public bool IsValidAsciiChar(int ch) => false;
            public (int, int) GetMIDIBinding(int track) => (-1, -1);
            public event Action<int> MIDIBindingChanged { add { } remove { } }
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }
            public void SubscribeEvents(int track, Action<IParameter, int> valueChanged, Action<IParameter, int> valueDescriptionChanged) { }
            public void UnsubscribeEvents(int track, Action<IParameter, int> valueChanged, Action<IParameter, int> valueDescriptionChanged) { }
        }

        [AvaloniaTest]
        public void ParameterVisibilityGuardsNullDllAndKeysByGroupTypeAndName()
        {
            string oldFile = ParameterVisibility.FilePath;
            string tempXml = TestTemp.Path($"aud3-vis-{Guid.NewGuid():N}.xml");
            ParameterVisibility.FilePath = tempXml;
            ParameterVisibility.Reset();
            var delay = Add("Neo Delay", "AUD3 Vis Delay");
            try
            {
                // Null Machine / DLL never throws.
                var orphan = new NullDllStubParam();
                Assert.DoesNotThrow(() => ParameterVisibility.SetVisible(orphan, false));
                Assert.That(ParameterVisibility.IsVisible(orphan), Is.True);
                Assert.That(ParameterVisibility.IsVisible(null), Is.True);

                // Hiding a Track parameter leaves Global parameters (even with the same or other names) visible, keyed by (Group.Type, Name).
                var globalParam = delay.ParameterGroups[1].Parameters.First();
                var trackParam = delay.ParameterGroups[2].Parameters.First();
                ParameterVisibility.SetVisible(trackParam, false);
                Assert.That(ParameterVisibility.IsVisible(trackParam), Is.False);
                Assert.That(ParameterVisibility.IsVisible(globalParam), Is.True);

                ParameterVisibility.Reset();
                Assert.That(ParameterVisibility.IsVisible(trackParam), Is.False, "reloaded from XML by (Track, Name)");
                Assert.That(ParameterVisibility.IsVisible(globalParam), Is.True);
            }
            finally
            {
                ParameterVisibility.FilePath = oldFile;
                ParameterVisibility.Reset();
                try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch (IOException) { }
                Remove(delay);
            }
        }

        [AvaloniaTest]
        public void MachineWindowFitReEvaluatesWhenChildDesiredHeightChanges()
        {
            var oldWorkArea = MachineWindowFit.WorkArea;
            MachineWindowFit.WorkArea = _ => new Size(1000, 640); // MaxHeight = 600
            var child = new Border { Width = 500, Height = 750 };
            var window = new Window { Content = child };
            MachineWindowFit.Fix(window);
            window.Show();
            Pump(window);
            try
            {
                Assert.That(window.SizeToContent, Is.EqualTo(SizeToContent.Manual), "750 pt child clamped to 600 pt MaxHeight");
                Assert.That(window.Height, Is.EqualTo(600).Within(0.5));

                // Child shrinks to 420 pt (e.g. collapsing attached keyboard or switching to a shorter page): window un-clamps and refits!
                child.Height = 420;
                Pump(window);
                Assert.That(window.SizeToContent, Is.EqualTo(SizeToContent.WidthAndHeight), "shrinking below MaxHeight restores SizeToContent");
                Assert.That(window.Bounds.Height, Is.EqualTo(420).Within(1.0));

                // Child grows back to 820 pt: window re-clamps to 600 pt automatically!
                child.Height = 820;
                Pump(window);
                Assert.That(window.SizeToContent, Is.EqualTo(SizeToContent.Manual));
                Assert.That(window.Height, Is.EqualTo(600).Within(0.5));
            }
            finally
            {
                window.Close();
                MachineWindowFit.WorkArea = oldWorkArea;
            }
        }

        [AvaloniaTest]
        public void NeoPlugFloatingHeaderControlsNeverOverlapAt680_900_1400()
        {
            using var plugDir = new TempPlugDir("toolbar-overlap");
            var oldPluginEditors = StudioMachineUiHost.PluginEditors;
            StudioMachineUiHost.PluginEditors = new PluginEditorController(new StubEditorPlatform());
            var plug = Add("Neo Plug", "AUD3 Plug Toolbar");
            try
            {
                var host = (IPluginParameterHost)plug.ManagedMachine!;
                Assert.That(host.ChoosePlugin("Tests/Synth 100 (CLAP)"), Is.True);

                foreach (double width in new[] { 680.0, 900.0, 1400.0 })
                {
                    var page = new DevicePage(plug, floating: true);
                    var window = new Window { Width = width, Height = 560, Content = page };
                    window.Show();
                    Pump(window);
                    try
                    {
                        Assert.That(page.EditorButton.IsVisible, Is.True, $"width={width}: Plug-in UI visible");
                        Assert.That(page.EditorButton.Content, Is.EqualTo("Plug-in UI"));
                        Assert.That(page.BrowseParametersButton.IsVisible, Is.True, $"width={width}: Browse All Parameters (100) visible");
                        Assert.That(page.BrowseParametersButton.Content, Is.EqualTo("Browse All Parameters (100)"));

                        var titleBlock = page.Bar.GetVisualDescendants().OfType<TextBlock>().First();
                        var candidates = new (string Name, Avalonia.Controls.Control Control)[]
                        {
                            ("Title", titleBlock),
                            ("Plug-in UI", page.EditorButton),
                            ("Browse All Parameters", page.BrowseParametersButton),
                            ("Search", page.Parameters.Search),
                            ("Commands", page.CommandsButton),
                            ("Tracks", page.TracksButton),
                            ("Keys", page.KeysButton),
                            ("Presets", page.PresetsButton),
                            ("Dock", page.FloatButton),
                        };

                        var boxes = new List<(string Name, Rect Rect)>();
                        foreach (var (name, ctrl) in candidates)
                        {
                            if (!ctrl.IsVisible || ctrl.Bounds.Width <= 0 || ctrl.Bounds.Height <= 0) continue;
                            var topLeft = ctrl.TranslatePoint(new Point(0, 0), window);
                            Assert.That(topLeft, Is.Not.Null, $"width={width}: {name} is attached");
                            var r = new Rect(topLeft!.Value, ctrl.Bounds.Size);
                            Assert.That(r.Left, Is.GreaterThanOrEqualTo(-0.5), $"width={width}: {name} stays inside left edge ({r})");
                            Assert.That(r.Right, Is.LessThanOrEqualTo(width + 0.5), $"width={width}: {name} stays inside right edge ({r})");
                            boxes.Add((name, r));
                        }

                        for (int i = 0; i < boxes.Count; i++)
                            for (int j = i + 1; j < boxes.Count; j++)
                            {
                                var a = boxes[i];
                                var b = boxes[j];
                                double ox = Math.Min(a.Rect.Right, b.Rect.Right) - Math.Max(a.Rect.Left, b.Rect.Left);
                                double oy = Math.Min(a.Rect.Bottom, b.Rect.Bottom) - Math.Max(a.Rect.Top, b.Rect.Top);
                                Assert.That(ox > 0.5 && oy > 0.5, Is.False,
                                    $"width={width}: header controls '{a.Name}' ({a.Rect}) and '{b.Name}' ({b.Rect}) must not overlap");
                            }
                    }
                    finally { window.Close(); }
                }
            }
            finally
            {
                StudioMachineUiHost.PluginEditors = oldPluginEditors;
                Remove(plug);
            }
        }

        [AvaloniaTest]
        public void NeoPlugInstrumentSoundsOnNativeGuiAndHostPianoKeyboardsAfterLongSilenceAndKeepsInitPatchGain()
        {
            using var newSongAfter = Studio.NewSongAfter();
            using var plugDir = new TempPlugDir("piano-audition");
            File.WriteAllText(Path.Combine(plugDir.Dir, "library.json"),
                "{\"Format\":1,\"Modules\":[" +
                "{\"Path\":\"mock://params=80;lat=0;inst=1;gui=3;initdiff=1;format=vst3;name=Rompler_Synth;vendor=Tests\",\"Size\":1,\"Modified\":1,\"Classes\":[{\"Format\":\"vst3\",\"Path\":\"mock://params=80;lat=0;inst=1;gui=3;initdiff=1;format=vst3;name=Rompler_Synth;vendor=Tests\",\"Id\":\"mock.rompler\",\"Name\":\"Rompler Synth\",\"Vendor\":\"Tests\",\"Display\":\"Tests/Rompler Synth (VST3)\",\"Instrument\":true,\"Params\":80,\"Inputs\":0,\"Outputs\":2}]}" +
                "],\"Blocked\":[]}");
            PlugLibrary.Reload();

            var oldPluginEditors = StudioMachineUiHost.PluginEditors;
            StudioMachineUiHost.PluginEditors = new PluginEditorController(new StubEditorPlatform());
            var poly = Add("Neo Poly", "Other Synth");
            Core.MIDIFocusLocked = false;
            Core.MIDIFocusMachine = poly;

            // Create Neo Plug directly with the instrument name (exercises SetInstrument -> SetParameterDefaults startup sequence!).
            Core.SongCore.CreateMachine("Neo Plug", "Tests/Rompler Synth (VST3)", "Rompler Plug", null, null, null, -1, 0.2f, 0.2f);
            var plug = (MachineCore)Core.SongCore.MachinesList.First(m => m.Name == "Rompler Plug");
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            Core.SongCore.ConnectMachines(plug, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            try
            {
                var managed = plug.ManagedMachine!;
                var host = (IPluginParameterHost)managed;
                var coreField = managed.GetType().GetField("core", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var plugCore = coreField.GetValue(managed)!;
                var handleProp = plugCore.GetType().GetProperty("PluginHandle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var handle = (IntPtr)handleProp.GetValue(plugCore)!;
                var mockType = managed.GetType().Assembly.GetType("NeoBuzz.Plug.PlugMock")!;
                var instObj = mockType.GetMethod("InstanceOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
                    .Invoke(null, new object[] { handle })!;
                var guiNoteField = instObj.GetType().GetField("GuiNoteActive")!;
                var processCallsField = instObj.GetType().GetField("ProcessCalls")!;
                var lastNoteChannelField = instObj.GetType().GetField("LastNoteChannel")!;
                var midiChannelField = plugCore.GetType().GetField("MidiChannel")!;

                // 1. Run 50 stopped audio blocks (12,800 frames > 4,096 old quiet limit) through the real WorkManager:
                //    SetParameterDefaults (DefValue = 0.0) must NOT overwrite the plug-in's live init-patch Output Gain (0.8)!
                using var work = Studio.Own(new ReBuzz.Audio.WorkManager(Core, new ReBuzz.Audio.WorkThreadEngine(1), 1, Core.EngineSettings));
                var audioBuf = new float[256 * 2];
                for (int b = 0; b < 50; b++)
                    work.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);

                Assert.That(host.GetParameterNormalized(1000), Is.EqualTo(0.8).Within(0.01),
                    "startup SetParameterDefaults must not clobber a freshly opened VST3 instrument's live init-patch gain (0.8) with defaultNormalizedValue (0.0)");
                int callsAfterIdle = (int)processCallsField.GetValue(instObj)!;
                Assert.That(callsAfterIdle, Is.GreaterThanOrEqualTo(50),
                    "hosted instrument processor must continue running every block even after >10,000 idle frames");

                // 2. Clicking a key on the plug-in's OWN built-in native GUI piano keyboard (0 host MIDI events!) must immediately output sound at Master!
                guiNoteField.SetValue(instObj, true);
                Array.Clear(audioBuf, 0, audioBuf.Length);
                work.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);
                float guiPeak = audioBuf.Max(x => Math.Abs(x));
                Assert.That(guiPeak, Is.GreaterThan(0.01f),
                    "notes triggered inside the plug-in's own native GUI piano keyboard must produce audible output at Master after long idle silence");
                guiNoteField.SetValue(instObj, false);
                for (int b = 0; b < 25; b++)
                    work.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);

                // 3. Opening the plug-in's native UI via OpenGui updates MIDIFocusMachine (so View ▸ Piano Keyboard targets it),
                //    and clicking NeoBuzz's piano keyboard (KeyboardPlayer) produces audible output and respects Neo Plug's MidiChannel!
                Core.MIDIFocusMachine = poly;
                Core.UiHost?.OpenGui(plug, null);
                Assert.That(Core.MIDIFocusMachine, Is.SameAs(plug), "opening a hosted plug-in's native UI focuses it for live MIDI / Piano Keyboard");

                midiChannelField.SetValue(plugCore, 3); // MIDI Channel 4 (0-indexed 3)
                var player = new ReBuzz.Core.Keyboards.KeyboardPlayer(plug);
                Assert.That(player.On(60, 100), Is.True, "MachineKeyboard / KeyboardPlayer accepts C4 on Neo Plug");
                Array.Clear(audioBuf, 0, audioBuf.Length);
                work.MainAudioFillBuffer(audioBuf, 0, audioBuf.Length);
                float hostKeyPeak = audioBuf.Max(x => Math.Abs(x));
                Assert.That(hostKeyPeak, Is.GreaterThan(0.01f),
                    "clicking NeoBuzz's piano keyboard after >10,000 idle frames produces audible output at Master");
                Assert.That((int)lastNoteChannelField.GetValue(instObj)!, Is.EqualTo(3),
                    "KeyboardPlayer channel-0 notes follow Neo Plug's configured MidiChannel");
                player.Off(60);
            }
            finally
            {
                StudioMachineUiHost.PluginEditors = oldPluginEditors;
                Remove(plug);
                Remove(poly);
            }
        }
    }
}
