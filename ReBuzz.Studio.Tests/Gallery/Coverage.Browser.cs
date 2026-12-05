// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: the browser on a loaded song. A part of GalleryTests:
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
        /// <summary>UX50: the browser on a loaded song, with its list, a search that finds things and one that finds none.</summary>
        static void CoverBrowser(MainWindow window, GallerySong.Song demo)
        {
            var selection = ReBuzz.Studio.Views.StudioSelection.For(Core);
            Try("640-browser-loaded-song", () =>
            {
                window.ShowView("Machines");
                selection.SelectMachine(demo.Lead, window);
                window.Browser.Open();
                Settle();
                window.Browser.Refresh();
                Settle();
                CoverShot(window, "640-browser-loaded-song", "The browser on the demo song with Lead selected: the clips of the selection first, then the machines, the song's samples and the rest.", "Alt+Cmd+B, with a machine selected.");
            });
            Try("641-browser-search-results", () =>
            {
                window.Browser.Open();
                window.Browser.Search.Text = "neo";
                Wait(300);
                CoverShot(window, "641-browser-search-results", "The browser with \"neo\" typed in the search on the demo song: the matches, each with what it is.", "Alt+Cmd+B, then type in the search.");
            });
            Try("642-browser-search-no-results", () =>
            {
                window.Browser.Open();
                window.Browser.Search.Text = "zzqxv";
                Wait(300);
                CoverShot(window, "642-browser-search-no-results", "The browser with a search that finds nothing (\"zzqxv\"): what it says in place of the list.", "Alt+Cmd+B, then type something that isn't there.");
            });
            Try("643-browser-narrow", () =>
            {
                var w = OpenSized(1024, 768, "Machines");
                try
                {
                    ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, w);
                    w.Browser.Open();
                    Settle();
                    w.Browser.Refresh();
                    Settle();
                    CoverShot(w, "643-browser-narrow", "The browser open in a 1024 × 768 window, the Machine View beside it.", "Make the window 1024 × 768, then Alt+Cmd+B.");
                }
                finally { w.Browser.Close(); Close(w); }
            });
            window.Browser.Close();
            selection.Clear(window);
            Settle();
        }
    }
}
