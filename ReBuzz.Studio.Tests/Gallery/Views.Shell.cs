// Fork (docs/specs/ui-gallery.md): the UI gallery, the shell: top bar, transport, notes, export. A part of GalleryTests: the harness and the test methods that call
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
using ReBuzz.Studio.Shell.Commands;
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
        static void ExportShots(MainWindow window)
        {
            Try("347-export-audio-sheet", () =>
            {
                var sheet = new ReBuzz.Studio.Shell.ExportSheet(Core);
                sheet.Show();
                Settle();
                sheet.PathBox.Text = "/Users/you/Music/Gallery demo.wav";
                sheet.Bits.SelectedIndex = 0;
                sheet.Rate.SelectedIndex = 2;
                sheet.Stems.SelectedIndex = 1;
                Settle();
                try
                {
                    DialogShot(window, sheet, "347-export-audio-sheet", "Export Audio: the range (song or loop), the bit depth (16, 24, 32 float), dither (on for 16 bit; Neo Dither's), the sample rate, normalize (off), stems, and the file; Export and Cancel. It runs the agent's export_audio, so the file is the one the tool writes.", "File ▸ Export Audio… (Shift+Cmd+R).", notes: Headless);
                }
                finally
                {
                    sheet.Close();
                }
            });
            Try("348-export-audio-progress", () =>
            {
                string file = TestTemp.Path("gallery-export-" + System.Environment.ProcessId + ".wav");
                var sheet = new ReBuzz.Studio.Shell.ExportSheet(Core);
                sheet.Show();
                Settle();
                sheet.PathBox.Text = file;
                bool shot = false;
                ReBuzz.Studio.Shell.ExportSheet.OnProgress = seconds =>
                {
                    if (shot) return;
                    shot = true;
                    sheet.PathBox.Text = "/Users/you/Music/Gallery demo.wav";
                    DialogShot(window, sheet, "348-export-audio-progress", "Export Audio while it renders (P3j): the sheet's settings locked, a progress bar and the seconds rendered; Cancel stops it and leaves no file.", "Export in the sheet.", notes: Headless);
                    sheet.CancelButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                };
                try
                {
                    var run = sheet.Run();
                    while (!run.IsCompleted) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(2); }
                }
                finally
                {
                    ReBuzz.Studio.Shell.ExportSheet.OnProgress = null;
                    sheet.Close();
                    if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
                }
            });
        }

        static void TopBarMeterShots(MainWindow window)
        {
            Try("342-top-bar-master-meter", () =>
            {
                var meter = window.Transport.Meter;
                Core.ClearMasterOver();
                var loud = new float[1024];
                System.Array.Fill(loud, 1.8f);
                Core.SafeMaster.Process(loud, 2, 44100);
                meter.Refresh();
                System.Threading.Thread.Sleep(400);                 // the bars fall at 60 dB a second
                var soft = new float[1024];
                System.Array.Fill(soft, 0.3f);
                Core.SafeMaster.Process(soft, 2, 44100);
                meter.Refresh();
                window.RefreshNow();
                Shot(window, "342-top-bar-master-meter", "The top bar (P3g): metronome, time signature, the tempo (drag it, or double-click to type), Tap, the clock as bar.beat.tick and minutes and seconds, and the master meter: two bars on a -60 to 0 dB scale and the clip light, latched red with the highest over until it is clicked (the test feeds it a signal of 1.8, +5.1 dB, and then one at -10 dB to show the latch; the demo song itself peaks well under 0 dB, UxP3hTests).", "The bar above every view.");
                Core.ClearMasterOver();
                meter.Refresh();
                Core.SafeMaster.Reset();
            });
            TopBarWidthShots(window);
        }

        /// <summary>UX23 (A-017): the main window at 1024 and 1280 pt wide, where the top bar has to collapse: one row, Keys and Lock (then the MIDI machine) in the "⋯" menu, the meter staying.</summary>
        static void TopBarWidthShots(MainWindow window)
        {
            double width = window.Width, height = window.Height;
            try
            {
                window.ShowView("Machines");
                foreach (var (id, w, h, what) in new[]
                {
                    ("627-top-bar-1024", 1024.0, 768.0, "The main window at 1024×768 pt, the smallest window the app is made for (UX23, A-017): the top bar is one row; Keys and Lock have gone into the \"⋯\" menu and the master meter stays."),
                    ("628-top-bar-1280", 1280.0, 800.0, "The main window at 1280×800 pt (UX23): the top bar is one row; the MIDI group shows \"MIDI to: [machine]\" and the \"⋯\" menu for what does not fit."),
                })
                    Try(id, () =>
                    {
                        window.Width = w; window.Height = h;
                        Settle();
                        window.RefreshNow();
                        Settle();
                        Shot(window, id, what, "Resize the window.", notes: Headless);
                    });
            }
            finally
            {
                window.Width = width; window.Height = height;
                Settle();
                window.RefreshNow();
            }
        }

        static void NotesShots(MainWindow window)
        {
            Try("060-song-notes", () =>
            {
                window.Detail.Restore();
                window.ShowView("Song Notes");
                Settle();
                var nw = ReBuzz.Studio.Views.Notes.SongNotesWindow.Current!;
                Shot(nw, "060-song-notes", "Song Notes: the demo song's notes (Markdown: headings, a list, bold), with the formatting toolbar.", "F10, or Notes in the top view strip.");
                nw.Close();
                Settle();
            });
        }

        static void TransportShots(MainWindow window)
        {
            // The transport in its three states, in the Sequence View (its play cursor shows where the song is).
            Try("070-transport-stopped", () =>
            {
                Core.ExecuteCommand(BuzzCommand.Stop);
                Core.SongCore.PlayPosition = 0;
                window.ShowView("Sequence");
                window.RefreshNow();
                Shot(window, "070-transport-stopped", "The transport bar stopped (▶ ■ ● Loop, BPM, position 1.1.1, the master meter), Sequence View.", "Space or F8 stops.");
            });
            Try("071-transport-playing", () =>
            {
                Core.SongCore.PlayPosition = 8 * 16;
                Core.Playing = true;
                RunTicks(22);
                Wait(300);
                window.RefreshNow();
                Shot(window, "071-transport-playing", "The transport playing from bar 9: ▶ lit in the play green, the position counting, the meter showing the level, the play cursor in the Sequence View.", "Space or F5 plays.");
            });
            Try("072-transport-recording", () =>
            {
                Core.Recording = true;
                RunTicks(4);
                Wait(200);
                window.RefreshNow();
                Shot(window, "072-transport-recording", "The transport recording while it plays: ● lit in the record red.", "F7 (or the ● button) while playing.");
                Core.Recording = false;
                Core.ExecuteCommand(BuzzCommand.Stop);
                RunTicks(2);
                Settle();
            });
            // #367: one box that finds anything, and the line that says what is under the mouse.
            Try("890-search-everything", () =>
            {
                window.OpenSearch();
                window.SearchBox.Query = "mix";
                Settle();
                Shot(window, "890-search-everything", "Search everything: actions with their keys, tracks, things to add, settings and controls that match “mix”, best first.", (KeyText.IsMac ? "⇧⌘P" : "Ctrl+Shift+P") + ", or Edit ▸ Search Everything…");
                window.OpenSearch();
                Settle();
            });
            Try("891-hint-line", () =>
            {
                window.Hint.Show(ToolTip.GetTip(window.Transport.MetronomeButton) as string);
                Settle();
                Shot(window, "891-hint-line", "The hint line at the bottom: the name of what is under the mouse, its key and what it does; the audio's health stays at the left and the engine's figures at the right.", "Move the mouse over anything.");
                window.Hint.Show(null);
            });
            // #368: one bar, the switches on the bottom line, clip and devices together.
            Try("990-clip-and-devices", () =>
            {
                window.ShowView("Session");
                window.Detail.ShowDevice();
                window.Detail.ShowClip();
                Settle();
                window.RefreshNow();
                Settle();
                Shot(window, "990-clip-and-devices", "The Session with the clip and the devices open together: the clip above, the devices under it, a divider between them to drag. Clip, Device and Mixer on the bottom line show and hide them.", "Clip and Device on the bottom line.");
                window.Detail.ToggleDevice();
                window.Detail.Close();
                window.ShowView("Arrangement");
                Settle();
            });
            Try("991-more-panel", () =>
            {
                window.Transport.More.Flyout!.ShowAt(window.Transport.More);
                Settle();
                Shot(window, "991-more-panel", "The top bar's ⋯: the machine that gets MIDI, its lock and the on-screen keyboard, History, Song Notes and the MIDI page.", "⋯ at the end of the top bar.");
                window.Transport.More.Flyout.Hide();
                Settle();
            });
        }
    }
}
