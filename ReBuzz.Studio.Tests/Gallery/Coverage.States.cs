// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: keyboard focus rings, tooltips of icon-only controls and an inline rename. A part of GalleryTests:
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
        /// <summary>The control focused as the Tab key does it (the focus ring is drawn for keyboard focus only); what it says if the control takes no focus.</summary>
        static string FocusByKeyboard(Control c)
        {
            c.Focus(NavigationMethod.Tab);
            Settle();
            return c.IsFocused || c.GetVisualDescendants().OfType<Control>().Any(x => x.IsFocused)
                ? ""
                : $" Finding: {c.GetType().Name} did not take the keyboard focus, so no ring is drawn and the Tab key skips it.";
        }

        /// <summary>A tooltip shown for a control, as hovering it for a moment does (the headless platform shows none by itself).</summary>
        static void ShowTip(Control c, bool on) => ToolTip.SetIsOpen(c, on);

        /// <summary>UX50: keyboard focus rings, tooltips of icon-only controls and an inline rename.</summary>
        static void CoverStates(MainWindow window)
        {
            Try("630-focus-ring-top-bar", () =>
            {
                window.ShowView("Machines");
                Settle();
                var button = window.Transport.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.IsEnabled && b.Focusable);
                string finding = FocusByKeyboard(button);
                CoverShot(window, "630-focus-ring-top-bar", "The keyboard focus ring on the top bar's first button (" + (Avalonia.Automation.AutomationProperties.GetName(button) ?? (button.Content as string) ?? button.GetType().Name) + ").", "Press Tab from the Machine View." + finding);
            });
            Try("631-focus-ring-session-toolbar", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                string finding = FocusByKeyboard(session.StopAllButton);
                CoverShot(window, "631-focus-ring-session-toolbar", "The keyboard focus ring on the Session toolbar's Stop All button.", "Press Tab in the Session." + finding);
            });
            Try("632-focus-ring-text-field", () =>
            {
                window.ShowView("Machines");
                window.Browser.Open();
                Settle();
                string finding = FocusByKeyboard(window.Browser.Search);
                CoverShot(window, "632-focus-ring-text-field", "The focus ring on a text field: the browser's search box.", "Alt+Cmd+B, then Tab to the search." + finding);
                window.Browser.Close();
            });
            Try("633-focus-ring-toggle-and-list", () =>
            {
                window.ShowView("Sequence");
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(false);
                Settle();
                string finding = FocusByKeyboard(seq.VerticalButton);
                CoverShot(window, "633-focus-ring-toggle-and-list", "The focus ring on a toggle button of the Arrangement tab (Vertical).", "Press Tab in the Arrangement tab." + finding);
            });

            Try("634-tooltip-browser-rail", () =>
            {
                window.ShowView("Machines");
                window.Browser.Close();
                Settle();
                var rail = window.Browser.RailButton;
                ShowTip(rail, true);
                Settle();
                try { CoverShot(window, "634-tooltip-browser-rail", "The tooltip of the browser's rail button, an icon-only control.", "Rest the pointer on the button at the left edge for a moment."); }
                finally { ShowTip(rail, false); }
            });
            Try("635-tooltip-session-arm", () =>
            {
                window.ShowView("Session");
                Settle();
                var session = Tab<SessionView>(window, "Session");
                var arm = session.Headers[0].Arm;
                ShowTip(arm, true);
                Settle();
                try { CoverShot(window, "635-tooltip-session-arm", "The tooltip of a Session track header's arm chip (a single glyph).", "Rest the pointer on a track header's record-arm button."); }
                finally { ShowTip(arm, false); }
            });
            Try("636-tooltip-arrangement-header", () =>
            {
                window.ShowView("Sequence");
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(true);
                Settle();
                var arm = seq.Headers.ArmOf(Core.Song.Machines.First(m => m.Name == "Bass"));
                ShowTip(arm, true);
                Settle();
                try { CoverShot(window, "636-tooltip-arrangement-header", "The tooltip of an Arrangement track header's R (record arm) button, a letter only.", "Rest the pointer on a track header's R button."); }
                finally { ShowTip(arm, false); seq.SetArrangementMode(false); }
            });

            Try("637-inline-rename-snapshot", () =>
            {
                WithSnapshots(window, 2, ids =>
                {
                    var hw = ReBuzz.Studio.Views.Inspector.HistoryWindow.Current!;
                    var section = hw.History.Snapshots;
                    section.Select(ids[0]);
                    Settle();
                    var more = Named<Button>(section.Rows[0], "\u22EF");
                    more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Settle();
                    var roots = new List<Visual> { hw, window };
                    if (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(hw) is { } hwLayer) roots.Add(hwLayer);
                    if (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window) is { } layer) roots.Add(layer);
                    roots.AddRange(opened.Where(w => w.IsVisible));
                    var rename = roots.SelectMany(r => r.GetVisualDescendants().OfType<MenuItem>()).FirstOrDefault(i => i.Header as string == "Rename\u2026")
                        ?? throw new AssertionException("the \u22EF menu did not open (found: " + string.Join(", ", roots.SelectMany(r => r.GetVisualDescendants().OfType<MenuItem>()).Select(i => i.Header)) + ")");
                    rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Settle();
                    CoverShot(hw, "637-inline-rename-snapshot", "Inline rename: a snapshot's row in History & Snapshots turned into a text field holding its name.", "History & Snapshots, a snapshot's \u22EF menu \u25B8 Rename\u2026.");
                });
            });
        }
    }
}
