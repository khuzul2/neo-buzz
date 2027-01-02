// Fork (docs/specs/ui-gallery.md): the UI gallery, the Device panel and the parameter window. A part of GalleryTests: the harness and the test methods that call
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
        static void DeviceDockShots(MainWindow window, GallerySong.Song demo)
        {
            var dock = (ReBuzz.Studio.Views.Device.DeviceDock)window.Detail.DevicePage;
            Try("992-device-chain", () =>
            {
                dock.OnePage = false;
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                window.Detail.ShowDevice();
                Settle();
                Shot(window, "992-device-chain", "Detail > Device (#369): every device of the selected track side by side, each with its main controls, a + between them, the group and the returns it goes to at the end.", "Select a track; the bottom line's Device switch.");
            });
            Try("998-pick-in-place", () =>
            {
                dock.OnePage = false;
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                window.Detail.ShowDevice();
                Settle();
                dock.Chain.AddButtons[^1].BringIntoView();
                Settle();
                Click(window, Centre(dock.Chain.AddButtons[^1], window));
                Settle();
                var pick = dock.Chain.ActivePickInPlace;
                try
                {
                    pick.ItemsList.SelectedIndex = 1;
                    pick.FlushTryForTests();
                    Settle();
                    Shot(window, "998-pick-in-place", "Detail > Device (#373): + after the last device of Lead: what fits there by tag, the selected one already playing in the chain; Cancel takes it out again.",
                        "Detail > Device, press + after the last device, move down one row");
                }
                finally { pick.Cancel(); Settle(); }
            });
            Try("993-device-chain-modulator", () =>
            {
                var lfo = ReBuzz.Studio.Views.Device.ChainModulation.Add(Core, ReBuzz.Studio.Views.Device.ChainModulation.Installed(Core).First(i => i.MachineDLL.Name == "Neo LFO"), demo.Lead);
                try
                {
                    ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                    var box = dock.Chain.Boxes.First(b => b.Machine == demo.Lead);
                    ReBuzz.Agent.ModulationEdits.Add(Core, lfo, demo.Lead, box.Cells[0].Param.Parameter, box.Cells[0].Param.Track);
                    box.RefreshModulators();
                    box.Strip.Buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Settle();
                    Shot(window, "993-device-chain-modulator", "A modulator opened beside the chain (#369): its shape, what it moves and how far, its main controls and the handle to drag onto any control.", "Click a modulator at a device's left edge.");
                    dock.Chain.Card?.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { Core.SongCore.DeleteMachines(new[] { lfo.Machine }); Settle(); }
            });
            Try("994-device-chain-page", () =>
            {
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                var track = Core.MidiMapping.EntryOf(demo.Lead).Id;
                foreach (var box in dock.Chain.Boxes)
                    foreach (var cell in box.Cells.Take(3))
                        ReBuzz.Studio.Views.Device.ChainPageEdits.Add(Core, track, ReBuzz.Core.MidiMapping.TargetOf(cell.Param.Parameter, cell.Param.Track));
                dock.Chain.TickForTests(5);
                dock.Chain.PageButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
                Shot(window, "994-device-chain-page", "A page of controls (#369): controls of several devices of the track together, the same page a controller's knobs move.", "Right-click a control, Add to Page; then the page's name in the chain's bar.");
                dock.Chain.PageButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Core.MidiMapping.Edit((c, s) => s.Tracks.Clear());
            });
            Try("027-device-docked", () =>
            {
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                window.Detail.ShowDevice();
                dock.FullPage();
                Settle();
                Shot(window, "027-device-docked", "Detail > Device, one device in full (All Controls on the chain): the selected generator's parameters, grouped from its manifest, the macro strip over the list, sliders filled from zero with units, segmented choices and toggles, search and Editor | Parameters in the bar, the piano keyboard under it.", "Select a machine, Alt+Cmd+5, or the Device button under the view.");
            });
            Try("028-device-search-explain", () =>
            {
                var view = ((ReBuzz.Studio.Views.Device.DeviceDock)window.Detail.DevicePage).Page!.Parameters;
                view.Query = "feedback";
                Settle();
                var first = view.Layout.All.First(p => p.FullName.Contains("feedback", System.StringComparison.OrdinalIgnoreCase));
                view.List.SetFocus(first);
                Settle();
                Shot(window, "028-device-search-explain", "The device view searching \"feedback\" (Cmd+F): the groups with a match, the focused parameter's name and value under the list with its description (How and Sound where the manifest has them).", "Cmd+F in the Device page, then click a parameter.");
                view.Query = "";
                window.Detail.Close();
                Settle();
            });
            Try("029b-master-device-docked", () =>
            {
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Master, window);
                window.Detail.ShowDevice();
                Settle();
                Shot(window, "029b-master-device-docked", "Detail > Device with the Master selected: what the Master shows today.", "Select the Master; Detail > Device.");
                window.Detail.Close();
                Settle();
            });
            Try("029c-master-floating", () =>
            {
                var page = new ReBuzz.Studio.Views.Device.DevicePage(demo.Master, floating: true);
                page.SetEditor(false, remember: false);
                var w = new Window { Width = 900, Height = 620, Content = page };
                w.Show();
                Settle();
                Shot(w, "029c-master-floating", "The Master's parameters floating: what a double click or Parameters... opens today.", "Double-click the Master, or right-click it > Parameters...");
                w.Close();
            });
            dock.OnePage = false;      // the chain is the default for the shots that follow
        }

        static void ParameterWindowShots(GallerySong.Song demo)
        {
            // The generic parameter window: a Neo machine.
            void Parameters(string id, MachineCore m, string what, string how)
            {
                Try(id, () =>
                {
                    Core.UiHost.OpenParameterWindow(m, null);
                    var w = StudioMachineUiHost.ParameterWindowOf(m);
                    Assert.That(w, Is.Not.Null, "the parameter window opened");
                    Settle();
                    Shot(w!, id, what + KeyboardUnder(m), how);
                    Core.UiHost.CloseWindows(m);
                });
            }
            Parameters("450-parameters-neo-poly", demo.Bass, "The parameter window of Bass (Neo Poly): every parameter as a slider with its value, presets, track choice.", "Right-click a machine ▸ Parameters….");
        }

        static void DevicePanelShots(List<MachineCore> made)
        {
            // The Device panel (ux-overhaul.md, the parameter panel): cards of knobs docked (one row, scrolling sideways) and floating
            // (wrapping), for four machines, and the Inspector with the macros and the pinned parameters.
            foreach (var (gear, slug) in new[] { ("Neo Filter", "neo-filter"), ("Neo Poly", "neo-poly"), ("Neo Drums", "neo-drums"), ("Dye Essence", "dye-essence"), ("Neo EQ", "neo-eq") })
            {
                Try("454-device-docked-" + slug, () =>
                {
                    var m = Add(made, gear, "Gallery " + gear);
                    var page = new ReBuzz.Studio.Views.Device.DevicePage(m, floating: false);
                    page.SetEditor(false, remember: false);
                    var w = new Window { Width = 1100, Height = 330, Content = page };
                    w.Show();
                    Settle();
                    Shot(w, "454-device-docked-" + slug, $"The Device panel docked for {gear}: its sections as cards of knobs in one row that scrolls sideways (every card as tall as the band and whole above the bar, the bar in the edge colour, the track table cut to the panel), a chip per section, search, Changed only, Knobs | List; the keys toggle (note icon) sits by Presets.", "Select the machine; Detail ▸ Device.");
                    w.Close();
                });
                Try("455-device-floating-" + slug, () =>
                {
                    var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery " + gear);
                    var page = new ReBuzz.Studio.Views.Device.DevicePage(m, floating: true);
                    page.SetEditor(false, remember: false);
                    var w = new Window { Width = gear == "Dye Essence" ? 1440 : 900, Height = gear == "Dye Essence" ? 820 : 620, Content = page };
                    w.Show();
                    Settle();
                    Shot(w, "455-device-floating-" + slug, $"The Device panel floating for {gear}: collapsible Macros & Pinned strip above cards in columns filled one after the other in the sections' order (a section's parts together, multi-card splits numbered \"(2/N)\"), choices on top of each card, one grid of knob cells, two-line label boxes with the values on one baseline, labels without the card's own name, one colour, a \"+N\" menu for the chips that don't fit.", "Right-click a machine ▸ Parameters…, or Float in the Device panel.");
                    w.Close();
                });
            }
        }

        static void DeviceListShots()
        {
            Try("456-device-list-mode", () =>
            {
                var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery Neo Poly");
                var page = new ReBuzz.Studio.Views.Device.DevicePage(m, floating: true);
                page.SetEditor(false, remember: false);
                page.Parameters.SetMode(ReBuzz.Studio.Views.Device.DeviceView.DeviceMode.List, remember: false);
                var w = new Window { Width = 760, Height = 560, Content = page };
                w.Show();
                Settle();
                Shot(w, "456-device-list-mode", "The Device panel in List mode: rows in columns with group headers, filled bars with the value inside.", "Device panel ▸ List.");
                w.Close();
            });
        }

        static void DeviceEditShots()
        {
            Try("459-device-edit-features", () =>
            {
                var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery Dye Essence");
                string hiddenFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gallery-hidden-" + System.Guid.NewGuid().ToString("N") + ".xml");
                ReBuzz.Studio.Parameters.ParameterVisibility.FilePath = hiddenFile;
                ReBuzz.Studio.Parameters.ParameterVisibility.Reset();
                var page = new ReBuzz.Studio.Views.Device.DevicePage(m, floating: true);
                page.SetEditor(false, remember: false);
                var w = new Window { Width = 1200, Height = 760, Content = page };
                w.Show();
                Settle();
                try
                {
                    var view = page.Parameters;
                    var knobs = view.Cards.Shown.SelectMany(s => s.Card.Knobs).ToList();
                    foreach (var p in knobs.Take(3)) ReBuzz.Studio.Views.Device.DeviceMenus.SetLocked(m, p, true);
                    foreach (var p in knobs.Skip(3).Take(2)) ReBuzz.Studio.Parameters.ParameterVisibility.SetVisible(p.Parameter, false);
                    view.ShowHidden = true;
                    Settle();
                    ReBuzz.Studio.Views.Device.DeviceFunctions.OpenMorph(m, page.PresetsButton, null);
                    Settle();
                    Shot(w, "459-device-edit-features", "The old Edit mode's features in the Device panel: locked parameters carry a padlock (left out of Randomize and Morph), hidden ones are dimmed while Show hidden is on, and the Presets menu's Morph flyout (preset A, preset B, a slider; one undo step).", "Right-click a knob ▸ Lock or Hide; Show hidden in the bar; Presets ▸ Morph Between A and B.");
                }
                finally
                {
                    w.Close();
                    Core.PinStore!.Clear();
                    ReBuzz.Studio.Parameters.ParameterVisibility.FilePath = null;
                    ReBuzz.Studio.Parameters.ParameterVisibility.Reset();
                    try { System.IO.File.Delete(hiddenFile); } catch (System.IO.IOException) { }
                }
            });
        }
    }
}
