// Fork (docs/specs/ui-gallery.md): the UI gallery, dialogs. A part of GalleryTests: the harness and the test methods that call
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
        static void HelpDialogShots(MainWindow window)
        {
            Try("330-about", () => DialogOnOpen(window, () => AboutWindow.Open(), "330-about", $"About {Product.Name}: the build and the credits.", $"{Product.Name} ▸ About {Product.Name}."));
            Try("331-keyboard-shortcuts", () => DialogOnOpen(window, () => ReBuzz.Studio.Shell.Commands.ShortcutsWindow.Open(window),
                "331-keyboard-shortcuts", "Help ▸ Keyboard Shortcuts: one searchable list from the keymap the menus are made from (ux-overhaul.md §4): the commands by menu, then each view's own keys.",
                "Help ▸ Keyboard Shortcuts… (⌘/)."));
            Try("339-keyboard-shortcuts-search", () => DialogOnOpen(window, () => ReBuzz.Studio.Shell.Commands.ShortcutsWindow.Open(window).Search = "delete",
                "339-keyboard-shortcuts-search", "Keyboard Shortcuts searched for \"delete\": every key that deletes, in every view.", "Type in the window's search box."));
        }

        static void SongDialogShots(MainWindow window, GallerySong.Song demo)
        {
            Try("332-save-changes", () =>
            {
                Core.SetModifiedFlag();
                DialogOnOpen(window, () => _ = SongFiles.ConfirmDiscard(), "332-save-changes", "Save changes? before a new song, opening another or closing: Don't Save, Cancel, Save (Return; macOS's order, the default rightmost).",
                    "File ▸ New / Open… / close the window with unsaved changes.");
                Settle();
                Core.Modified = false;
            });
            Try("333-rename-machine", () =>
            {
                var view = Tab<MachineView>(window, "Machines");
                Click(window, view.PointOf(demo.Lead, window), MouseButton.Right);
                menus.Add(view.Canvas.OpenMenu!);
                var rename = ItemOf(view.Canvas.OpenMenu!, "Rename…");
                DialogOnOpen(window, () => Click(window, Centre(rename, window)), "333-rename-machine", "Rename a machine (the studio's text prompt).", "Right-click a machine ▸ Rename….");
            });
            Try("334-session-insert-arrangement", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                Click(window, Centre(session.Scenes[1], window), MouseButton.Right);
                menus.Add(session.LastMenu!);
                DialogOnOpen(window, () => Assert.That(session.ClickMenuItem("Insert into arrangement…"), Is.True), "334-session-insert-arrangement",
                    "Session: Insert into arrangement (the scene's clips written into the Sequence View at a bar, for some bars).", "Right-click a scene ▸ Insert into arrangement….");
            });
            Try("335-session-scene-tempo", () =>
            {
                var session = Tab<SessionView>(window, "Session");
                Click(window, Centre(session.Scenes[2], window), MouseButton.Right);
                menus.Add(session.LastMenu!);
                DialogOnOpen(window, () => Assert.That(session.ClickMenuItem("Tempo…"), Is.True), "335-session-scene-tempo", "Session: a scene's tempo prompt.", "Right-click a scene ▸ Tempo….");
            });
            Try("336-sequence-time-signature", () =>
            {
                window.ShowView("Arrangement");
                Settle();
                var seq = Tab<SequenceView>(window, "Arrangement");
                Settle();
                var lane = Core.Song.Sequences.First();
                var row = seq.Arrangement.RowOf(lane)!;
                var geo = seq.Arrangement.Geometry;
                Click(window, seq.Arrangement.TranslatePoint(new Point(geo.XOf(2 * 16) + 6, seq.Arrangement.YOf(row) + row.Height * 0.5), window)!.Value, MouseButton.Right);
                menus.Add(seq.OpenMenu!);
                var item = ItemOf(seq.OpenMenu!, "Set Time Signature...");
                DialogOnOpen(window, () => Click(window, Centre(item, window)), "336-sequence-time-signature", "Arrangement: Set Time Signature (beats/note, as 4/4, or ticks; checked as it is typed).", "T in the Arrangement View, or its menu ▸ Set Time Signature….");
                window.ShowView("Machines");
            });
            Try("337-autosave-recovery", () =>
            {
                // As after a crash: the song's autosave left behind, then offered at start-up (Autosave.OfferRecovery).
                Core.SetModifiedFlag();
                Assert.That(Core.Autosave.SaveNow(System.DateTime.Now), Is.True);
                try
                {
                    DialogOnOpen(window, () => _ = Autosave.OfferRecovery(Core), "337-autosave-recovery", $"At start-up after {Product.Name} didn't close normally: recover the autosaved changes? Discard… (asks again), Decide Later (Escape), Restore (Return).",
                        $"Start {Product.Name} after a crash, with unsaved changes autosaved.");
                }
                finally
                {
                    Settle();
                    foreach (var leftover in SongAutosave.FindLeftovers()) SongAutosave.Delete(leftover.Path);
                    Core.Modified = false;
                }
            });
            Try("338-error-open", () =>
            {
                string broken = Path.Combine(SongFolder, "Broken song.nbl");
                File.WriteAllBytes(broken, Encoding.ASCII.GetBytes("Buzz\0not a song at all"));
                DialogOnOpen(window, () => _ = SongFiles.Open(broken), "338-error-open", "An error: a file that isn't a song, opened. What happened in words; the exception under Details (closed).", "File ▸ Open… a damaged file.");
            });
            Try("349-error-old-format", () =>
            {
                string old = Path.Combine(SongFolder, "Old song.bmx");
                File.WriteAllBytes(old, Encoding.ASCII.GetBytes("Buzz\0an old song"));
                DialogOnOpen(window, () => _ = SongFiles.Open(old), "349-error-old-format", "Opening a .bmx: one plain message, NeoBuzz Live opens .nbl songs only.", "File ▸ Open, choose a .bmx.");
            });
        }

        static void PresetsDialogShots()
        {
            Try("498-presets-dialog", () =>
            {
                var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery Dye Essence");
                var factory = m.GetPresetNames().Where(n => n != "<default>").Take(6).ToList();
                m.SetPreset("My bright lead", new Preset(m, false, true) { Comment = "Mine: saved from the Presets dialog." });
                m.SetPreset(factory[2], new Preset(m, false, true) { Comment = "My copy of a factory preset; deleting it brings the factory one back." });
                var w = new ReBuzz.Studio.Parameters.PresetsWindow(m);
                try
                {
                    w.Show();
                    w.Select("My bright lead");
                    Settle();
                    Shot(w, "498-presets-dialog", "The Presets dialog (PRS1): the factory presets from Gear and the user's own from the settings folder, together; the user's are marked User. Delete is for the user's only (a factory preset can't be deleted); a user copy of a factory preset stands in for it until it is deleted.", "Device panel ▸ Presets ▸ Presets…");
                }
                finally
                {
                    w.Close();
                    m.SetPreset("My bright lead", null);
                    m.SetPreset(factory[2], null);
                }
            });
        }
    }
}
