// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Editors. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        /// <summary>A sentence on the machine keyboard under a machine's window, where it has one (a machine that plays notes).</summary>
        static string KeyboardUnder(MachineCore m)
        {
            var route = KeyboardRoute.For(m);
            if (!route.Shows) return "";
            return route.Input == KeyboardInput.Midi
                ? " Under it, the machine keyboard: it plays the machine by MIDI, as a MIDI keyboard does."
                : " Under it, the machine keyboard: it plays the machine's Note track parameter, a note per track.";
        }

        static MachineCore Add(List<MachineCore> made, string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.5f, 0.8f);
            var m = Core.SongCore.MachinesList.Last(x => x.Name == name);
            made.Add(m);
            return m;
        }

        /// <summary>
        /// The machines whose editor has a shot of its own with a fixed number (972 to 976, Coverage.cs). They are left out of the run below, so that the run
        /// (900 and up: 74 machines before, 69 now) ends at 968 and never reaches the fixed numbers (UX51; 972 and up are taken).
        /// </summary>
        static readonly HashSet<string> HasFixedShot = new() { "Neo Scope", "Neo Sampler", "Neo Wave", "Neo LFO", "Neo Macro" };

        static void AutoEditors(GallerySong.Song demo, List<MachineCore> made)
        {
            // UX14: the editors and pages that had no shot (Coverage.cs), whatever the loop below finds.
            CoverageShots(demo, made);
            // Every Neo machine's editor, as a double click opens it.
            var neo = Core.MachineDLLs.Values.Where(d => d?.Info != null && d.Name.StartsWith("Neo ") && !d.Name.StartsWith("Neo Learn ") && !d.Name.StartsWith("Neo Plug") && d.Name != "Neo Patch" && d.Name != "Neo Tune" && d.Name != "Neo Harmony" && d.Info.Type != MachineType.Master && !HasFixedShot.Contains(d.Name))
                .Select(d => d.Name).OrderBy(x => x, System.StringComparer.Ordinal).ToList();
            // Dye Essence, a Neo-family machine with its own name (docs/specs/dye-essence.md), after them (the others keep their numbers).
            if (Core.MachineDLLs.ContainsKey("Dye Essence")) neo.Add("Dye Essence");
            // Neo Learn Subtractive (docs/specs/neo-learn.md), after Dye Essence for the same reason.
            foreach (var learn in new[] { "Neo Learn Subtractive", "Neo Learn FM", "Neo Learn Wavetable", "Neo Learn Additive", "Neo Learn Granular", "Neo Learn Physical", "Neo Learn String", "Neo Learn Formant", "Neo Learn Wavefolder", "Neo Learn Phase Distortion", "Neo Learn Vector", "Neo Learn Sampler", "Neo Learn Spectral", "Neo Patch" })
                if (Core.MachineDLLs.ContainsKey(learn)) neo.Add(learn);
            // Neo Tune (docs/specs/neo-tune.md), after them for the same reason (Neo Utility, Neo Verb and Neo Wave keep their numbers).
            if (Core.MachineDLLs.ContainsKey("Neo Tune")) neo.Add("Neo Tune");
            // Neo Harmony (docs/specs/neo-harmony.md), after Neo Tune for the same reason.
            if (Core.MachineDLLs.ContainsKey("Neo Harmony")) neo.Add("Neo Harmony");
            int i = 0;
            foreach (var gear in neo)
            {
                string id = $"{900 + i++:000}-editor-{gear.ToLowerInvariant().Replace(' ', '-')}";
                Try(id, () =>
                {
                    var m = demo.Generators.Concat(new[] { demo.Drive, demo.Comp, demo.Delay, demo.Verb, demo.Eq, demo.Limiter }).FirstOrDefault(x => x?.DLL.Name == gear) ?? Add(made, gear, gear.Replace("Neo ", ""));
                    // A machine with no editor window of its own (Neo Audio: its settings are the Audio page and the Device panel) has no shot here; its number stays free.
                    // UX62: asked of the machine's own DLL. The entry of Core.MachineDLLs is not the one a machine uses (its GUI factory stays null there), so the old check
                    // (HasEditorWindow on that entry) skipped every machine and none of the 9xx shots was ever drawn.
                    if (!HasEditorWindow(m)) return;
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    var busy = m.ManagedMachine?.GetType().GetProperty("Busy");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (busy?.GetValue(m.ManagedMachine) is true && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
                    Wait(200);
                    Shot(editor!, id, $"{gear}'s editor ({m.Name}), as a double click opens it: a window of its own." + KeyboardUnder(m), "Double-click the machine in the Machine View.");
                    Core.UiHost.CloseWindows(m);
                });
            }
        }

        // P5a (ux-overhaul.md): the pages and the open panels of the three editors that gained them, in the states the default shots don't show.
        static void P5aShot(GallerySong.Song demo, List<MachineCore> made, string id, string gear, System.Action<Window, MachineCore> arrange, string what, string how)
        {
            Try(id, () =>
            {
                var m = demo.Generators.FirstOrDefault(x => x?.DLL.Name == gear) ?? Add(made, gear, gear.Replace("Neo ", ""));
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                arrange(editor!, m);
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, id, what + KeyboardUnder(m), how);
                // The page shown last comes back in the next editor of the machine: put Synth back for the later shots.
                foreach (var pages in editor!.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "Pages"))
                    pages.GetType().GetProperty("Selected")!.SetValue(pages, 0);
                Core.UiHost.CloseWindows(m);
            });
        }

        static Control EditorPart(Window w, string type, string name) =>
            w.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == type && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        static void ClickIn(Window w, Control c, double x, double y)
        {
            var p = c.TranslatePoint(new Point(x, y), w)!.Value;
            w.MouseDown(p, MouseButton.Left);
            w.MouseUp(p, MouseButton.Left);
        }
    }
}
