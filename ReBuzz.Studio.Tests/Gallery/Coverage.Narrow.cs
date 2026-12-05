// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: a small window of each main view. A part of GalleryTests:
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
        /// <summary>UX50 (findings-A section 3): each main view in a 1024 × 768 window (a small laptop), where the wrap and collapse rules show.</summary>
        static void CoverNarrow()
        {
            (string Id, string View, string What, string How, System.Action<MainWindow> Setup)[] views =
            {
                ("620-narrow-machines-1024x768", "Machines", "The Machine View in a 1024 × 768 window: the top bar, the machine boxes and the tabs of the view.", "Make the window 1024 × 768.", null),
                ("621-narrow-session-1024x768", "Session", "The Session in a 1024 × 768 window, the whole main window around it: top bar, tabs, the grid, the mixer and the status line.", "Make the window 1024 × 768, then the Session tab.", null),
                ("622-narrow-arrangement-tracker-1024x768", "Sequence", "The Arrangement tab in its tracker mode in a 1024 × 768 window.", "Make the window 1024 × 768, then F4.", null),
                ("623-narrow-arrangement-1024x768", "Sequence", "The Arrangement tab in its Arrange mode (tracks with their lanes and the clips on a timeline) in a 1024 × 768 window.", "Make the window 1024 × 768, then F4 and Arrange.",
                    w => Tab<SequenceView>(w, "Arrangement").SetArrangementMode(true)),
                ("624-narrow-clip-1024x768", "Clip", "The Clip View (the tracker) in a 1024 × 768 window.", "Make the window 1024 × 768, then Cmd+4.", null),
                ("625-narrow-mixer-1024x768", "Machines", "Detail > Mixer, Compact, under the Machine View in a 1024 × 768 window.", "Make the window 1024 × 768, then Alt+Cmd+6.", w => w.Detail.ShowMixer()),
                ("626-narrow-song-notes-1024x768", "Song Notes", "The Song tab of the Inspector (the song's notes) beside the Machine View in a 1024 × 768 window: Song Notes is the Inspector's tab, not a view of its own, so the Machines tab stays lit.", "Make the window 1024 × 768, then F10.", null),
            };
            foreach (var (id, view, what, how, setup) in views)
            {
                Try(id, () =>
                {
                    var w = OpenSized(1024, 768, view);
                    try
                    {
                        setup?.Invoke(w);
                        Settle();
                        w.RefreshNow();
                        Settle();
                        CoverShot(w, id, what, how);
                    }
                    finally
                    {
                        if (view == "Sequence") Tab<SequenceView>(w, "Arrangement").SetArrangementMode(false);
                        w.Detail.Close();
                        Close(w);
                    }
                });
            }
        }
    }
}
