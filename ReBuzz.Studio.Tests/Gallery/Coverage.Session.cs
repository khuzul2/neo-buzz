// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: Session: Capture. A part of GalleryTests:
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
        /// <summary>A track's arm button where it is now: in its mixer strip, or in its header while the mixer is hidden (#371).</summary>
        internal static Control ArmOf(SessionView session, int track) => session.Headers[track].ChipsShown
            ? session.Headers[track].Arm : session.MixerStrips.First(s => s.Machine == session.Headers[track].Machine).Arm;

        /// <summary>UX50: the Session's Capture: what was played on an armed track while nothing was recording, kept as a clip.</summary>
        static void CoverSession(MainWindow window, GallerySong.Song demo)
        {
            Try("690-session-capture", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                var capture = window.Transport.CaptureButton;
                int padTrack = session.Headers.ToList().FindIndex(h => h.Machine == demo.Pad);
                Click(window, Centre(ArmOf(session, padTrack), window));
                session.RefreshState();
                Core.Playing = true;
                RunTicks(3);
                Core.SendMIDIInput(SessionRig.NoteOn(60, 99));
                RunTicks(8);
                Core.SendMIDIInput(SessionRig.NoteOff(60));
                Core.SendMIDIInput(SessionRig.NoteOn(64, 99));
                RunTicks(8);
                Core.SendMIDIInput(SessionRig.NoteOff(64));
                RunTicks(4);
                session.RefreshState();
                try
                {
                    CoverShot(window, "690-session-capture-ready", "The Session while a take could still be captured: Pad's track armed and two notes played on it with nothing recording; the Capture button in the top bar.", "Arm a track (its mixer strip's \u25CF), play, then look at the top bar's \u2913 Capture.");
                    Click(window, Centre(capture, window));
                    RunTicks(2);
                    session.RefreshState();
                    Settle();
                    CoverShot(window, "691-session-captured", "The Session after Capture: the notes just played on Pad are a new clip in the selected scene, started in phase with the bar.", "Press \u2913 Capture after playing on an armed track.");
                }
                finally
                {
                    Core.SendMIDIInput(SessionRig.NoteOff(60));
                    Core.ExecuteCommand(BuzzCommand.Stop);
                    RunTicks(2);
                    Click(window, Centre(ArmOf(session, padTrack), window));
                    Core.SessionLayout.Undo();
                    Settle();
                }
            });
        }
    }
}
