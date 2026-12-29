// Fork (docs/specs/ui-gallery.md): the UI gallery, the Session View. A part of GalleryTests: the harness and the test methods that call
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
        static void SessionShots(MainWindow window)
        {
            Try("040-session", () =>
            {
                window.ShowView("Session");
                Shot(window, "040-session", "Session (stopped): the launch grid of the demo song's scenes (Intro, Verse, Drop, Break, Fill), clip colours, the Verb return, clip panel and the shared mixer under the grid (MX1: the Compact density with sends, the crossfader, Cue and groups, track colours on every header).", "Ctrl+Tab, or the Session tab.", notes: Headless);
            });
        }

        static void SessionMoreShots(MainWindow window, SessionView session)
        {
            Try("041-session-queued", () =>
            {
                Click(window, Centre(session.Scenes[2], window));
                Shot(window, "041-session-queued", "Session: the Drop scene launched, its clips queued for the next bar (blinking state, drawn mid-blink).", "Click a scene's ▶ (or press its number key).");
            });
            Try("042-session-playing", () =>
            {
                RunTicks(20);
                session.RefreshState();
                session.RefreshMeters();
                Shot(window, "042-session-playing", "Session playing: the Drop scene's clips playing (each keeps its colour; its ▶ on a dark chip, its outline and progress bar in the play green), the clock running, meters moving.", "After a launch, at the bar line; the transport runs.");
            });
            Try("340-session-no-transport", () =>
                Shot(window, "340-session-no-transport", "Session (P3g): its toolbar has no transport of its own any more: Stop all, Overdub, Capture, Back to arrangement, Undo launch, Follow, Quantize, the nudge and Scenes; the one transport is the top bar above (metronome, time signature, tempo, Tap, the clock).", "Ctrl+Tab, or the Session tab."));
            SessionSmallWindowShots();
        }

        /// <summary>UX16: the Session in a 1024×768 window (a small laptop): the columns share the width, the names are whole, the Stop row is pinned and the mixer has yielded the room the grid needs.</summary>
        static void SessionSmallWindowShots()
        {
            Try("342-session-1024x768", () =>
            {
                var view = new SessionView(Core);
                var w = new Window { Width = 1024, Height = 768, Content = view };
                w.Show();
                Settle();
                view.RefreshState();
                Settle();
                Shot(w, "342-session-1024x768", "The Session in a 1024 × 768 window (UX16): one toolbar row, track headers with their whole names and the chips under them, columns that fill the width, the Stop row pinned under the grid and the mixer under it.", "Make the window 1024 × 768.");
                w.Close();
            });
            Try("596-session-io-1280x800", () =>
            {
                var layout = Core.SessionLayout;
                bool was = layout.Document.ShowIO;
                layout.SetShowIO(true);
                var view = new SessionView(Core);
                var w = new Window { Width = 1280, Height = 800, Content = view };
                w.Show();
                Settle();
                view.RefreshState();
                Settle();
                Shot(w, "596-session-io-1280x800", "The Session in a 1280 × 800 window with the I/O rows on (UX16): the mixer and its input rows stay whole because they were asked for, the Stop row is pinned and the scene rows take the rest and scroll.", "Press I/O in a 1280 × 800 window.");
                w.Close();
                layout.SetShowIO(was);
            });
        }

        static void SessionColourShots(MainWindow window)
        {
            Try("345-session-machine-colours", () => WithMachineColours(() =>
            {
                window.ShowView("Session");
                Shot(window, "345-session-machine-colours", "The Session View with no colour picked on any clip or track (P3h): each clip and track takes its machine's identity colour (Synth pink, Drums amber, Delay and reverb violet, Dynamics teal, EQ sky); a colour the user picks wins.", "Right-click a clip ▸ Colour ▸ Machine's colour.");
            }));
        }

        static void SessionClipShots(MainWindow window, GallerySong.Song demo, SessionView session)
        {
            Try("043-session-clip-panel", () =>
            {
                window.ShowView("Session");   // the groups before this one leave another view in front: the slots are not drawn there
                Settle();
                session = Tab<SessionView>(window, "Session");   // the one the window has now, not the one taken before four other groups ran (AUD2 CR12, UI-21)
                session.RefreshState();
                Click(window, Centre(session.SlotAt(2, 2), window, 0.6));
                Click(window, Centre(session.ClipButton, window));
                Shot(window, "043-session-clip-panel", "Session: Lead's Hook clip selected, its properties unified in Detail ▸ Clip's Clip Box (launch mode, quantization, legato, loop region, follow action, scene tempo).", "Click a clip (not its ▶), then Clip.");
                window.Detail.Close();
                Settle();
            });
            Try("044-session-mixer-hidden", () =>
            {
                Click(window, Centre(session.MixerButton, window));
                Shot(window, "044-session-mixer-hidden", "Session with the mixer hidden (the grid gets the room).", "The toolbar's Mixer button (Ctrl+Alt+M).");
                Click(window, Centre(session.MixerButton, window));
            });
            Try("045-session-stopped-all", () =>
            {
                Click(window, Centre(session.StopAllButton, window));
                RunTicks(20);
                Core.ExecuteCommand(BuzzCommand.Stop);
                Settle();
                session.RefreshState();
                Shot(window, "045-session-stopped-all", "Session after Stop all: clips stopped, the transport stopped.", "The toolbar's ■ Stop all, then Space.");
            });
            Try("046-session-recording", () =>
            {
                Core.Playing = true;
                RunTicks(3);
                int padTrack = session.Headers.ToList().FindIndex(h => h.Machine == demo.Pad);
                Click(window, Centre(session.Headers[padTrack].Arm, window));
                session.RefreshState();
                var empty = session.SlotAt(padTrack, 3);
                Click(window, Centre(empty.RecordButton, window));
                RunTicks(24);
                Core.SendMIDIInput(SessionRig.NoteOn(60, 99));
                RunTicks(4);
                session.RefreshState();
                Shot(window, "046-session-recording", "Session recording: Pad's track armed (●), a take recording into its empty Break slot while the transport runs.", "Arm a track (its header's ●), then click an empty slot's ● (or the toolbar's ● Session record).");
                Core.SendMIDIInput(SessionRig.NoteOff(60));
                Core.ExecuteCommand(BuzzCommand.Stop);
                RunTicks(2);
                Click(window, Centre(session.Headers[padTrack].Arm, window));
                Core.SessionLayout.Undo();
                Settle();
            });
            // 047-session-piano-roll moved to Views.Roll.cs (UX45): the Session's own roll window is gone, the one roll floats.
        }
    }
}
