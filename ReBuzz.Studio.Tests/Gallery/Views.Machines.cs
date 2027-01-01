// Fork (docs/specs/ui-gallery.md): the UI gallery, the Machine View. A part of GalleryTests: the harness and the test methods that call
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
        static void MachinesShots(MainWindow window, GallerySong.Song demo, MachineView machines)
        {
            Try("020-machines", () => Shot(window, "020-machines", "Machines: the demo song's machines and wires (Neo generators on the left, effects, Master on the right), at zoom 0.",
                "F3, or the Machines tab.", notes: Headless));
            Try("021-machines-selected", () =>
            {
                Click(window, machines.PointOf(demo.Lead, window) + new Vector(14, 9));
                Shot(window, "021-machines-selected", "Machines with Lead selected (a click on its box).", "Click a machine.");
            });
            Try("022-machines-hover", () =>
            {
                ToolTip.SetServiceEnabled(window, true);
                window.MouseMove(machines.PointOf(demo.Delay, window) + new Vector(3, 2));
                Wait(100);
                window.MouseMove(machines.PointOf(demo.Delay, window));
                Wait(1200);
                Shot(window, "022-machines-hover", "Machines with the pointer resting on Delay: its hover state and tooltip.", "Point at a machine.");
                ToolTip.SetServiceEnabled(window, false);
            });
            Try("025-machines-port-dots", () =>
            {
                var port = machines.Canvas.OutPortOf(demo.Lead);
                window.MouseMove(machines.FromCanvas(port, window));
                Settle();
                Shot(window, "025-machines-port-dots", "Machines with the pointer on Lead's output dot (P3d): its output and input dots shown, the dot enlarged, the tooltip names the port.", "Point at a machine's edge.");
                window.MouseMove(new Point(20, 860));
                Settle();
            });
            Try("026-machines-browser-popup", () =>
            {
                MachineViewTests.DoubleClick(window, machines.PointOf(0.55, 0.4, window));      // UX22: empty canvas that is in the view (0.75 is below it now the song is fitted to the view)
                machines.Popup.Search.Text = "warm";
                Settle();
                Shot(window, "026-machines-browser-popup", "The machine browser on the canvas (P3d): opened by a double click on empty canvas, searching \"warm\": results with brand and tags, use_for, a star for favourites, the category filter.", "Double-click the canvas, or Shift+Cmd+N.");
                machines.Popup.Hide();
                Settle();
            });
            Try("610-machines-long-names", () =>
            {
                // UX22 (A-077): long names wrap to two lines at 11 pt and end in an ellipsis, instead of shrinking to about 6 pt; the view still
                // shows the whole song.
                var added = new List<IMachine>();
                try
                {
                    foreach (var (gear, name, x, y) in new[]
                    {
                        ("Neo EQ", "Learn Phase Distortion Machine", 0.05f, 0.84f),
                        ("Neo Poly", "Supercalifragilistic Synth", 0.4f, 0.84f),
                        ("Neo Verb", "Short", 0.75f, 0.84f),
                    })
                    {
                        var instrument = Core.Instruments.First(i => i.MachineDLL?.Name == gear && i.Name.Length == 0);
                        var made = ReBuzz.Studio.Views.Machines.MachineEdits.Create(Core, instrument, x, y);
                        if (made is MachineCore mc) mc.Name = name;
                        if (made != null) added.Add(made);
                    }
                    Settle();
                    Shot(window, "610-machines-long-names", "Machines with long names (UX22): two lines at 11 pt and an ellipsis after, no shrinking; the whole song is in the view.", "Name a machine (Cmd+R) with a long name.");
                }
                finally
                {
                    if (added.Count > 0) ReBuzz.Studio.Views.Machines.MachineEdits.Delete(Core, added);
                    Settle();
                }
            });
        }

        static void MachinesWiresShots(MainWindow window, GallerySong.Song demo, MachineView machines)
        {
            Try("023-machines-amp", () =>
            {
                var wire = demo.Delay.Outputs.First(o => o.Destination == demo.Verb);
                Click(window, machines.ArrowOf(wire, window), MouseButton.Right);
                Assert.That(machines.Amp.IsVisible, Is.True, "the amp control opened");
                Shot(window, "023-machines-amp", "Machines: the amp and pan control of the Delay → Verb wire (the send).", "Right-click a wire's arrow.");
                window.MouseMove(new Point(20, 860));
                Settle();
            });
            Try("029-machines-modulation", () =>
            {
                // neo-patch.md §3 (phase NM): two modulators on the demo song: an LFO on the lead and an envelope on the delay, each a dashed wire
                // in the Control identity colour; the pointer rests on the LFO's wire for its label. Then the lead's device view with the ring.
                var song = Core.SongCore;
                var added = new List<MachineCore>();
                try
                {
                    song.CreateMachine("Neo LFO", null, "Wobble", null, null, null, -1, -0.62f, -0.6f);
                    song.CreateMachine("Neo Envelope", null, "Pluck", null, null, null, -1, 0.2f, -0.72f);
                    added.AddRange(song.MachinesList.Where(m => m.Name is "Wobble" or "Pluck"));
                    IParameter Slider(MachineCore m, string name) => m.ParameterGroups[1].Parameters.FirstOrDefault(p => p.Name == name)
                        ?? m.ParameterGroups[1].Parameters.First(p => p.Type != ParameterType.Note && p.MaxValue - p.MinValue >= 100);
                    var lead = Slider((MachineCore)demo.Lead, "F1 cutoff");
                    var fb = Slider((MachineCore)demo.Delay, "Feedback");
                    var lfo = ModulationBoard.Of(added.First(m => m.Name == "Wobble"));
                    var env = ModulationBoard.Of(added.First(m => m.Name == "Pluck"));
                    lfo.SetTarget(-1, demo.Lead, lead, 0, new ModulationInfo { Depth = 40, Bipolar = true }, out _);
                    env.SetTarget(-1, demo.Delay, fb, 0, new ModulationInfo { Depth = 30, Bipolar = false }, out _);
                    for (int i = 0; i < 60 && !(lfo.Targets.Count == 1 && lfo.Targets[0].State == ModulationState.Active && env.Targets[0].State == ModulationState.Active); i++)
                    {
                        Wait(100);
                        Settle();
                    }
                    window.ShowView("Machines");
                    Settle();
                    var link = machines.Canvas.ModLinks.First(l => l.Source.Name == "Wobble");
                    window.MouseMove(machines.FromCanvas(machines.Canvas.ModMidOf(link), window) + new Vector(2, 2));
                    Wait(100);
                    window.MouseMove(machines.FromCanvas(machines.Canvas.ModMidOf(link), window));
                    Settle();
                    Shot(window, "029-machines-modulation", "Machines with two modulators (Neo LFO \"Wobble\" on Lead's cutoff, Neo Envelope \"Pluck\" on Delay's feedback): a dashed wire in the Control identity colour from each modulator to the machine it moves (no arrow: it is not a signal), the label of the one under the pointer.",
                        "Add a Neo LFO, Envelope, Step or Macro and pick a target in its editor (or the agent's modulate); point at a dashed wire for its parameters.");
                    window.MouseMove(new Point(5, 5));

                    ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(demo.Lead, window);
                    window.Detail.ShowDevice();
                    Settle();
                    var view = ((ReBuzz.Studio.Views.Device.DeviceDock)window.Detail.DevicePage).FullPage()!.Parameters;
                    var row = view.Layout.All.First(p => p.Parameter == lead);
                    view.List.Reveal(row);
                    view.List.SetFocus(row);
                    Wait(300);
                    Settle();
                    Shot(window, "029-device-modulation-ring", "The device view of Lead with its cutoff modulated: a ring in the Control colour over the slider shows where the modulation reaches, a tick the value you set and a dot the value now.",
                        "Modulate a parameter, then select its machine.");
                    ((ReBuzz.Studio.Views.Device.DeviceDock)window.Detail.DevicePage).OnePage = false;
                    window.Detail.Close();
                    Settle();
                }
                finally
                {
                    foreach (var m in added)
                    {
                        Core.UiHost.ReleaseMachine(m);
                        song.DeleteMachines(new[] { m });
                    }
                    Settle();
                }
            });
            Try("024-machines-zoomed", () =>
            {
                machines.Canvas.SetZoom(3);
                Settle();
                Shot(window, "024-machines-zoomed", "Machines zoomed in (zoom level 3).", "⌘ + scroll wheel, a pinch, or the zoom buttons (bottom right).");
                machines.Canvas.FitToView();             // the whole song again (UX22), as a middle double click does; zoom 0 alone cuts the Master off in this window
                Settle();
            });
            Try("035-machines-tracks", () =>
            {
                // MT1 (ux-overhaul.md §11): the Tracks mode on the demo song: the chip bar under the top bar, boxes and wires in their track's
                // colour, a split stripe on a machine that several tracks feed; then one track lit (the rest at about 35 %) with its card; then many chips.
                ReBuzz.Studio.Views.Machines.MachineTracksPreference.On = true;
                try
                {
                    Settle();
                    Shot(window, "035-machines-tracks", "Machines with Tracks on (MT1): a chip for each track, group and return under the top bar, every box and wire in its track's colour, a split stripe on a machine several tracks feed, the boxes where they were.",
                        "Tracks, in the top bar of the Machines view.");
                    var chip = machines.Tracks.ChipOf(demo.Lead);
                    Assert.That(chip, Is.Not.Null, "a chip for Lead");
                    machines.Canvas.Pin(ReBuzz.Studio.Views.Machines.TrackTarget.Entry(demo.Lead));
                    Settle();
                    Shot(window, "035-machines-track-lit", "Machines with Lead's track lit (MT1): its path in full colour, everything else dimmed to about 35 %, the card under its first machine with the chain, mute, solo, arm and a meter.",
                        "Point at, focus or click a chip.");
                    machines.Canvas.Pin(null);
                    Settle();

                    var song = Core.SongCore;
                    var added = new List<MachineCore>();
                    try
                    {
                        var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                        for (int i = 0; i < 26; i++)
                        {
                            string name = "Track " + (i + 1);
                            song.CreateMachine("Neo Poly", null, name, null, null, null, -1, -0.95f + 0.07f * (i % 6), 0.55f + 0.1f * (i / 6));
                            var m = song.MachinesList.First(x => x.Name == name);
                            added.Add(m);
                            song.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                        }
                        Settle();
                        Shot(window, "035-machines-many-chips", "Machines with Tracks on and many chips (MT1): 26 more generators into the Master (30 chips in all); the bar stops at two rows and the rest is behind a +N chip that opens a list with a filter; every chip is reachable with Tab and the arrow keys.",
                            "Tracks, with many generators in the song.");
                    }
                    finally
                    {
                        foreach (var m in added)
                        {
                            Core.UiHost.ReleaseMachine(m);
                            song.DeleteMachines(new[] { m });
                        }
                        Settle();
                    }
                }
                finally
                {
                    ReBuzz.Studio.Views.Machines.MachineTracksPreference.On = false;
                    Settle();
                }
            });

            Try("040-machines-note-wires", () =>
            {
                // NW1 (note-wires.md §6): the note ports (a diamond on the top edge of a machine that takes notes, on the bottom edge of one that
                // sends them) and the dotted note wires in the source's colour; the same in Tracks mode; and with "Note wires" off (the ports stay).
                var song = Core.SongCore;
                song.CreateMachine("Neo Voice to MIDI", null, "Voice", null, null, null, -1, -0.82f, -0.93f);
                var voice = song.MachinesList.First(m => m.Name == "Voice");
                song.CreateMachine("Neo Audio to MIDI", null, "Pitch", null, null, null, -1, -0.5f, 0.36f);
                var pitch = song.MachinesList.First(m => m.Name == "Pitch");
                try
                {
                    Assert.That(Core.NoteWires.Connect("Voice", "Drums"), Is.Null);
                    Assert.That(Core.NoteWires.Connect("Pitch", "Pad"), Is.Null);
                    ReBuzz.Studio.Views.Machines.NoteWiresPreference.On = true;
                    Settle();
                    Shot(window, "040-machines-note-wires", "Machines with note wires (NW1): Neo Voice to MIDI sends notes to Drums and Neo Audio to MIDI to Pad; each machine that takes notes has a diamond on its top edge, the sender one on its bottom edge, and a dotted wire with an arrowhead joins them in the sender's colour.", "Drag from a note-out diamond to a machine, or right-click a machine and choose Send notes to.");
                    ReBuzz.Studio.Views.Machines.MachineTracksPreference.On = true;
                    Settle();
                    Shot(window, "040-machines-note-wires-tracks", "The same song with Tracks on: the note wires take their track's colour.", "Tracks, in the top bar of the Machines view.");
                    ReBuzz.Studio.Views.Machines.MachineTracksPreference.On = false;
                    ReBuzz.Studio.Views.Machines.NoteWiresPreference.On = false;
                    Settle();
                    Shot(window, "040-machines-note-wires-hidden", "Note wires hidden (the Note wires button in the top bar): the wires are gone and the diamond ports stay.", "Note wires, in the top bar of the Machines view.");
                }
                finally
                {
                    ReBuzz.Studio.Views.Machines.NoteWiresPreference.On = true;
                    ReBuzz.Studio.Views.Machines.MachineTracksPreference.On = false;
                    Core.UiHost.ReleaseMachine(voice);
                    Core.UiHost.ReleaseMachine(pitch);
                    song.DeleteMachines(new[] { voice, pitch });
                    Settle();
                }
            });
        }

        static void MachinesMeterShots(MainWindow window, GallerySong.Song demo)
        {
            Try("341-machines-meters-playing", () =>
            {
                // A machine alone is selected here (a clip chosen in the Session View stays selected with its machine across views, and
                // that selection has the inspector's clip card: mac-341 showed it on Lead).
                ReBuzz.Studio.Views.StudioSelection.For(Core).Set(demo.Lead, null, window);
                window.ShowView("Machines");
                var canvas = Tab<MachineView>(window, "Machines").Canvas;
                for (int i = 0; i < 4; i++)
                {
                    RunTicks(4);
                    canvas.TickMeters(1.0 / MachineCanvas.MeterRate);
                }
                Shot(window, "341-machines-meters-playing", "Machines while the Drop scene plays (P3g): each box and wire brightens with the level through it, from the engine's own peaks (a strip along the foot of a box, green and yellow from -6 dB; a wire turns green and thickens); the top bar's clock runs.", "Play a song with the Machine View open.", notes: Headless);
                window.ShowView("Session");
                Settle();
            });
        }

        static void ModulationMatrixShots()
        {
            Try("494-modulation-matrix", () =>
            {
                var lfo = Core.SongCore.MachinesList.First(m => m.Name == "LFO");
                var filter = Core.SongCore.MachinesList.First(m => m.Name == "Filter");
                var mod = ModulationBoard.Of(lfo)!;
                ReBuzz.Agent.ModulationEdits.Add(Core, mod, filter, filter.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Resonance"), 0, -35);
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                var w = new MainWindow(Studio.Host) { Width = 1440, Height = 900 };     // on this song: the LFO and the filter stay
                w.Show();
                w.ShowView("Machines");
                Settle();
                w.OpenMapList(midi: false, modulation: true, expandAddByName: true, preselect: mod);
                Settle();
                w.MapList?.Choose("LFO", "Filter", "Cutoff");
                Settle();
                Shot(w, "494-modulation-matrix", "View ▸ Modulation Matrix (#374): opens Map mode with Everything Mapped filtered to Modulation and Add by Name expanded.", "View ▸ Modulation Matrix.");
                w.MapLayer?.Mode.Exit();
                MachineViewTests.Close(w);
                foreach (var m in new[] { lfo, filter }) Core.UiHost.ReleaseMachine(m);
                Core.SongCore.DeleteMachines(new[] { lfo, filter });
            });
        }
    }
}
