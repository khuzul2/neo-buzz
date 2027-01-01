// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: dialogs and popups: Separate stems, Type a Value, the parameter picker, Follow action, the audio-health popover. A part of GalleryTests:
// the harness and the other test methods are in GalleryTests.cs; the test method that calls these shots is in Coverage.cs.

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
using BuzzGUI.Interfaces;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Parameters;
using ReBuzz.Studio.Shell;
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
        /// <summary>A WAV file with no samples in it: enough for the stem dialog, which asks before it reads anything.</summary>
        static string EmptyWav()
        {
            string path = Path.Combine(SongFolder, "Night Drive mix.wav");
            using var w = new BinaryWriter(File.Create(path));
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(0);
            return path;
        }

        /// <summary>UX50: Separate stems, Type a Value, the parameter picker, Follow action and the audio-health badge's popover and menu.</summary>
        static void CoverDialogs(MainWindow window, GallerySong.Song demo)
        {
            Try("660-dialog-separate-stems", () =>
            {
                window.ShowView("Session");
                Settle();
                string path = EmptyWav();
                CoverDialogOnOpen(window, () => _ = StemFlow.SeparateFile(path), "660-dialog-separate-stems",
                    "Separate Stems: the dialog that asks the quality, which stems and Install Models\u2026 before the job starts.", "File \u25B8 Separate Stems from File\u2026, or an audio clip's menu \u25B8 Separate Stems\u2026.");
            });
            Try("661-dialog-type-a-value", () =>
            {
                window.ShowView("Machines");
                Settle();
                CoverDialogOnOpen(window, () => _ = ParameterDialogs.AskValue(window, new Point(400, 300), 64, 0, 127, true), "661-dialog-type-a-value",
                    "Type a Value: the small window a digit typed on a parameter opens, with its range in square brackets.", "Click a parameter and type a digit, or choose Other\u2026 in an attribute's menu.");
            });
            Try("662-parameter-picker", () =>
            {
                window.ShowView("Arrangement");
                var seq = Tab<SequenceView>(window, "Arrangement");
                Settle();
                try
                {
                    seq.Arrangement.OpenTrackHeader(Core.Song.Machines.First(m => m.Name == "Lead"));
                    Settle();
                    Click(window, Centre(seq.Headers.Find<Button>("Add automation lane for Lead")!, window));
                    Assert.That(seq.Headers.LastPicker, Is.Not.Null, "the A button offers the parameter list");
                    Settle();
                    CoverShot(window, "662-parameter-picker", "The parameter picker: the list of Lead's parameters an automation lane can be made for, with its search.", "The A button on a track header in the Arrangement.");
                }
                finally
                {
                    CloseAllPopups();
                }
            });
            Try("663-follow-action", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                Click(window, Centre(session.Scenes[2], window), MouseButton.Right);
                menus.Add(session.LastMenu!);
                Assert.That(session.ClickMenuItem("Follow action\u2026"), Is.True, "the scene's menu has Follow Action\u2026");
                Settle();
                CoverShot(window, "663-follow-action", "Follow Action\u2026 on the Drop scene: the menu item selects the scene and shows the panel with the follow action controls.", "Right-click a scene \u25B8 Follow Action\u2026.");
            });
            Try("664-audio-health-popover", () =>
            {
                window.ShowView("Machines");
                window.Health.Refresh();
                Settle();
                ShowTip(window.Health, true);
                Settle();
                try { CoverShot(window, "664-audio-health-popover", "The audio-health badge's popover (a tooltip): what the badge says in words (the output, the rate, the buffer; or the dropouts).", "Rest the pointer on the badge at the right of the top bar.", notes: "The headless platform has no audio output, so the badge reads No audio output."); }
                finally { ShowTip(window.Health, false); }
            });
            Try("665-audio-health-menu", () =>
            {
                window.ShowView("Machines");
                window.Health.Refresh();
                var menu = window.Health.Menu;
                menu.Open(window.Health);
                menus.Add(menu);
                Settle();
                CoverShot(window, "665-audio-health-menu", "The audio-health badge's menu: Audio settings\u2026 and Reset dropout counter.", "Right-click the badge at the right of the top bar.");
            });
        }
    }
}
