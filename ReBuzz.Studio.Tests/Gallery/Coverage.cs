// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: the test method and the helpers. A part of GalleryTests:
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
        /// <summary>
        /// UX50: a coverage shot is taken as any shot is, but its checks (trimmed text, #0078D7) are only written in the index: these shots show the
        /// coordinator what looks wrong, so a finding is not a failure of the run (the ratchet is for the shots that already existed).
        /// </summary>
        static void CoverShot(TopLevel top, string id, string what, string how, string notes = null, string song = GallerySong.Title)
        {
            int before = ratchetNew.Count;
            Shot(top, id, what, how, song, notes);
            if (ratchetNew.Count > before) ratchetNew.RemoveRange(before, ratchetNew.Count - before);
        }

        static void CoverDialog(Window main, Window dialog, string id, string what, string how, string notes = null)
        {
            int before = ratchetNew.Count;
            DialogShot(main, dialog, id, what, how, GallerySong.Title, notes);
            if (ratchetNew.Count > before) ratchetNew.RemoveRange(before, ratchetNew.Count - before);
        }

        static void CoverDialogOnOpen(Window main, System.Action trigger, string id, string what, string how, string notes = null)
        {
            int before = ratchetNew.Count;
            DialogOnOpen(main, trigger, id, what, how, GallerySong.Title, notes);
            if (ratchetNew.Count > before) ratchetNew.RemoveRange(before, ratchetNew.Count - before);
        }

        /// <summary>The main window at a size of its own (a small laptop's, a narrow window), scale 2, as <see cref="Open"/> makes the 1440×900 one.</summary>
        static MainWindow OpenSized(double width, double height, string view = "Machines")
        {
            Install();
            var window = new MainWindow(Studio.Host) { Width = width, Height = height };
            window.Show();
            window.SetRenderScaling(Scale);
            if (window.WindowMenu != null) window.WindowMenu.IsVisible = false;
            mains.Add(window);
            Settle();
            window.ShowView(view);
            Settle();
            window.RefreshNow();
            return window;
        }

        /// <summary>A button, a toggle or a combo of a view with this text (its content or its automation name), for a shot that reaches it as a person does.</summary>
        static T Named<T>(Visual root, string text) where T : Control =>
            root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.IsEffectivelyVisible && (
                (c as ContentControl)?.Content as string == text
                || Avalonia.Automation.AutomationProperties.GetName(c) == text
                || c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)))
            ?? throw new AssertionException($"no {typeof(T).Name} named \"{text}\"");

        /// <summary>
        /// Runs <paramref name="shots"/> with <paramref name="count"/> snapshots of the song (each after a tempo change, so they differ), the inspector open on
        /// its History tab; the snapshots and the tempo are put back after (as shot 595 does).
        /// </summary>
        static void WithSnapshots(MainWindow window, int count, System.Action<List<string>> shots)
        {
            string root = Path.Combine(Path.GetTempPath(), "ux50-gallery-snapshots-" + System.Environment.ProcessId);
            string old = ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot;
            ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot = root;
            int bpm = Core.BPM;
            var made = new List<string>();
            try
            {
                Core.Snapshots.Bind(null);
                string[] names = { "Before the drop", "Chorus idea", "Wider verb", "Last mix" };
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) ReBuzz.Core.Actions.TransportEdits.SetTempo(Core, bpm + 4 * i);
                    made.Add(Core.Snapshots.Capture(names[i % names.Length]).Id);
                }
                Core.Snapshots.Flush();
                window.Inspector.Open();
                window.Inspector.ShowTab(ReBuzz.Studio.Views.Inspector.InspectorPanel.HistoryTabName);
                window.Inspector.History.Rebuild();
                Settle();
                shots(made);
            }
            finally
            {
                window.Inspector.ShowTab(ReBuzz.Studio.Views.Inspector.InspectorPanel.SelectionTab);
                foreach (var id in made) Core.Snapshots.Delete(id);
                ReBuzz.Core.Actions.TransportEdits.SetTempo(Core, bpm);
                ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot = old;
                try { Directory.Delete(root, true); } catch (System.Exception) { }
            }
        }

        [AvaloniaTest, Order(12)]
        public void Coverage()
        {
            BeforeAll();
            using var restore = Studio.AfterTest(() =>
            {
                SessionCore.Timestamp = System.Diagnostics.Stopwatch.GetTimestamp;
                Core.ExecuteCommand(BuzzCommand.Stop);
                Core.Recording = false;
                Dialogs.Responder = null;
                Dialogs.TextResponder = null;
                ParameterDialogs.ValueResponder = null;
                StemFlow.Responder = null;
            });
            var demo = LoadDemo();
            var window = Open("Machines");
            SessionCore.Timestamp = () => 1_000_000;
            try
            {
                CoverNarrow();                                    // UX50 block 2
                CoverStates(window);                              // UX50 block 3
                CoverBrowser(window, demo);                       // UX50 block 4
                CoverInspector(window, demo);                     // UX50 block 5
                CoverDialogs(window, demo);                       // UX50 block 6
                CoverMixer(window, demo);                         // UX50 block 7
                CoverArrangement(window, demo);                   // UX50 block 8
                CoverSession(window, demo);                       // UX50 block 9
            }
            finally
            {
                Core.ExecuteCommand(BuzzCommand.Stop);
                Close(window);
            }
            AfterAll();
        }

    }
}
