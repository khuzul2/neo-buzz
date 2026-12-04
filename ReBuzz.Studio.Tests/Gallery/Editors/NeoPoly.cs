// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Poly. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoPolyShots(GallerySong.Song demo, List<MachineCore> made)
        {
            P5aShot(demo, made, "855-editor-neo-poly-modulation", "Neo Poly", (w, m) =>
            {
                // The editor has two rows of tabs now (Full | Acid above, Synth | Modulation inside the Full view): the inner ones.
                var tabs = w.GetVisualDescendants().OfType<Control>().Last(c => c.GetType().Name == "PageTabs" && Avalonia.Automation.AutomationProperties.GetName(c) == "Page tabs");
                ClickIn(w, tabs, 120, 12);
            }, "Neo Poly's editor on its Modulation page (P5a): the mod envelope, the two LFOs and the modulation matrix; Synth is the other page.", "Double-click Neo Poly, then the Full view's Modulation tab (or Right on the tabs).");
            // FU2: the Acid view shows an acid preset (a patch that uses the acid controls), and the Synth page of the same patch is a shot of its own.
            Try("856-editor-neo-poly-acid-view", () =>
            {
                var m = Add(made, "Neo Poly", "Acid Poly");
                m.GetPreset("Acid — Squelch").Apply(m, true);
                Dispatcher.UIThread.RunJobs();
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                var views = editor!.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "Pages");
                views.GetType().GetProperty("Selected")!.SetValue(views, 1);
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, "856-editor-neo-poly-acid-view", "Neo Poly's Acid view (AC3) with the preset Acid — Squelch loaded: the six big knobs (Tuning, Cutoff, Resonance, Env mod, Decay, Accent) set for the preset, the waveform switch (saw or square), Slide and Slide time, and below them the four limits (Filter range, Sweep limit, Soft start, Filter quality). A patch that uses the acid controls opens in it; Full is the other view." + KeyboardUnder(m),
                    "Double-click Neo Poly, then Acid in the tabs at the top.");
                views.GetType().GetProperty("Selected")!.SetValue(views, 0);
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, "857-editor-neo-poly-acid-synth-page", "Neo Poly's Synth page (Full view) with the same acid preset, Acid — Squelch: the oscillators, filters, envelopes and the accent and slide section as the acid patch sets them; the Acid tab is the other view of the same sound." + KeyboardUnder(m),
                    "Double-click Neo Poly, then Full in the tabs at the top.");
                Core.UiHost.CloseWindows(m);
            });
        }

        static void NeoPolyKeyboardShots(GallerySong.Song demo)
        {
            // The machine keyboard (docs/specs/studio-mvp.md §3.12): playing, and hidden.
            Try("470-keyboard-playing", () =>
            {
                Core.UiHost.OpenGui(demo.Bass, null);
                var w = StudioMachineUiHost.GuiWindowOf(demo.Bass)!;
                Wait(200);
                var kb = StudioMachineUiHost.KeyboardOf(w);
                Assert.That(kb, Is.Not.Null, "Bass's editor has the keyboard");
                var key = kb!.Keys.ElementOf(69);
                Assert.That(key, Is.Not.Null, "A4 is on the keyboard");
                var at = key!.TranslatePoint(new Point(key.Bounds.Width / 2, key.Bounds.Height * 0.85), w)!.Value;
                w.MouseMove(at);
                w.MouseDown(at, MouseButton.Left);
                foreach (var note in new[] { 48, 55, 64 }) Core.MachineManager.SendMidiInput(demo.Bass, 0x90 | (note << 8) | (72 << 16), false);
                try
                {
                    for (int i = 0; i < 4; i++) kb.Poll();
                    Wait(100);
                    Shot(w, "470-keyboard-playing", "Bass's editor (Neo Poly) with its keyboard playing: A4 held with the pointer low on the key (loud: the readout names the note and its velocity, the fill shows it), and C3, G3 and E4 lit from a MIDI keyboard. Keys light whatever plays them (a pointer, MIDI, the machine's own clips).",
                        "Click and hold a key under a machine's window; drag across the keys to glide. Lower on a key plays louder.");
                }
                finally
                {
                    w.MouseUp(at, MouseButton.Left);
                    foreach (var note in new[] { 48, 55, 64 }) Core.MachineManager.SendMidiInput(demo.Bass, 0x80 | (note << 8), false);
                    Settle();
                    Core.UiHost.CloseWindows(demo.Bass);
                }
            });
            Try("471-keyboard-hidden", () =>
            {
                Core.UiHost.OpenParameterWindow(demo.Bass, null);
                var w = StudioMachineUiHost.ParameterWindowOf(demo.Bass)!;
                Settle();
                var kb = StudioMachineUiHost.KeyboardOf(w)!;
                kb.SetShown(false);                    // not remembered: the gallery leaves the machine type's choice alone
                try
                {
                    Settle();
                    Shot(w, "471-keyboard-hidden", "Bass's parameter window with its keyboard hidden: the strip stays, its ▸ Keyboard button shows the keys again (the window shrinks and grows by them; the choice is kept per machine type).",
                        $"The ▾ Keyboard button over the keys, or {(System.OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl+K")} in the window. Preferences ▸ General ▸ Machine Keyboard sets the default.");
                }
                finally
                {
                    kb.SetShown(true);
                    Core.UiHost.CloseWindows(demo.Bass);
                }
            });
        }
    }
}
