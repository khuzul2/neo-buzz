// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: the Full mixer: + Effect popup and sends. A part of GalleryTests:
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
        /// <summary>UX50: the Full mixer's + Effect popup and its sends.</summary>
        static void CoverMixer(MainWindow window, GallerySong.Song demo)
        {
            Try("670-mixer-add-effect-popup", () =>
            {
                window.ShowView("Machines");
                var mixerWin = ReBuzz.Studio.Views.Mixer.MixerWindow.Open(Studio.Host, window);
                mixerWin.Mixer.Rebuild();
                Settle();
                try
                {
                    var strip = mixerWin.Mixer.Strips.First(s => s.AddEffectButton != null && s.Spec.Machine == demo.Lead);
                    Click(mixerWin, Centre(strip.AddEffectButton, mixerWin));
                    Assert.That(strip.LastMenu?.IsOpen, Is.True, "+ Effect opens its menu");
                    menus.Add(strip.LastMenu!);
                    Settle();
                    CoverShot(mixerWin, "670-mixer-add-effect-popup", "The Full mixer's + Effect on Lead's strip: the menu of effects to put after the strip's last insert.", "The Full mixer window, a strip's + Effect.");
                }
                finally { mixerWin.Close(); Settle(); }
            });
            Try("671-mixer-sends", () =>
            {
                var mixerWin = ReBuzz.Studio.Views.Mixer.MixerWindow.Open(Studio.Host, window);
                mixerWin.Mixer.Rebuild();
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                Settle();
                try
                {
                    CoverShot(mixerWin, "671-mixer-sends", "The Full mixer with Lead selected: each strip's Sends section, one bar for each return (Verb is the song's return).", "The Full mixer window, the Sends button on.",
                        notes: "Finding: there is no send chooser; a strip has one bar for each return, and the returns are chosen in the Session's \u2699 \u25B8 Return Tracks (shot 226).");
                }
                finally { mixerWin.Close(); Settle(); }
            });
            Try("672-mixer-returns-menu", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                Click(window, Centre(session.SettingsButton, window));
                menus.Add(session.LastMenu!);
                Hover(ItemOf(session.LastMenu!, "Return tracks"));
                CoverShot(window, "672-mixer-returns-menu", "Where the sends come from: the Session's \u2699 \u25B8 Return Tracks, the effects a strip sends to, with Cue Output below it.", "The Session toolbar's \u2699 button \u25B8 Return Tracks.");
            });
            window.Detail.Close();
            Settle();
        }
    }
}
