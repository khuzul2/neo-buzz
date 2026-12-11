// Fork (docs/specs/ui-gallery.md): the UI gallery, many machines and the safety state. A part of GalleryTests: the harness and the test methods that call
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
        [AvaloniaTest, Order(6)]
        public void SongsAndStates()
        {
            BeforeAll();
            using var restore = Studio.AfterTest(() =>
            {
                MachineGuard.Enabled = true;
                Core.SafeMaster.Reset();
            });
            string repo = System.AppContext.BaseDirectory;
            while (repo != null && !File.Exists(Path.Combine(repo, "ReBuzz.sln"))) repo = Path.GetDirectoryName(repo);
            NewSong();
            var window = Open("Machines");
            try
            {
                // Many machines: every Neo machine in one song.
                Try("510-machines-many", () =>
                {
                    NewSong();
                    var gear = Core.MachineDLLs.Values.Where(d => d?.Info != null && d.Info.Type != MachineType.Master && !d.Name.StartsWith("Neo Plug") && (d.Name.StartsWith("Neo ") || d.Name == "Dye Essence"))
                        .Select(d => d.Name).OrderBy(x => x).ToList();
                    int cols = 6;
                    for (int k = 0; k < gear.Count; k++)
                    {
                        float x = -0.9f + 1.6f * (k % cols) / (cols - 1), y = -0.85f + 1.6f * (k / cols) / System.Math.Max(1, (gear.Count - 1) / cols);
                        // As right-click ▸ New makes them (a spot taken moves to free space).
                        var instrument = Core.Instruments.First(i => i.MachineDLL?.Name == gear[k]);
                        var made = ReBuzz.Studio.Views.Machines.MachineEdits.Create(Core, instrument, x, y);
                        if (made is MachineCore mc) mc.Name = gear[k].Replace("Neo ", "");
                    }
                    Settle();
                    window.ShowView("Machines");
                    Shot(window, "510-machines-many", $"Machines with many machines: every Neo machine ({gear.Count}) in one song.", "Add machines (right-click ▸ New).", song: "a song of every Neo machine");
                });

                Try("343-machines-many-meters", () =>
                {
                    var canvas = Tab<MachineView>(window, "Machines").Canvas;
                    var master = Core.SongCore.Machines.First(m => m.DLL.Info.Type == MachineType.Master);
                    foreach (var m in Core.SongCore.Machines.ToList())
                        if (m != master) MachineEdits.Connect(Core, m, master);          // every machine into the Master, as a big project has them
                    Settle();
                    var wires = canvas.Wires.ToList();
                    int n = 0;
                    var level = new Dictionary<IMachineConnection, float>();
                    foreach (var c in wires) level[c] = 32768f * (float)System.Math.Pow(10, -((n++ * 7) % 13) * 4.0 / 20);     // 0 to -48 dB across the wires
                    canvas.PeakSource = c => level.TryGetValue(c, out float v) ? (v, v * 0.8f) : (0, 0);
                    canvas.TickMeters(1);
                    canvas.SetZoom(-2);                  // the whole song in the view (P mono synth was cut off by the foot of it)
                    Settle();
                    Shot(window, "343-machines-many-meters", $"The same song of every Neo machine ({wires.Count} wires) with a level on every wire (P3g; the levels are set by the test: no sound is made here): the meters stay readable and the wires you can't see from far away show where the sound goes.", "Play a big song with the Machine View open.", song: "a song of every Neo machine", notes: Headless);
                    canvas.SetZoom(0);
                    canvas.PeakSource = ReBuzz.Core.Session.SessionMixer.PeakOf;
                    canvas.TickMeters(10);
                });

                // Safety: a machine that runs away, the guard's state.
                if (Core.MachineDLLs.ContainsKey("Guard Test"))
                {
                    Try("520-safety-diverged", () =>
                    {
                        NewSong();
                        MachineGuard.Enabled = true;
                        var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                        Core.SongCore.CreateMachine("Guard Test", null, "Runaway", null, null, null, -1, -0.3f, -0.3f);
                        var m = Core.SongCore.MachinesList.Last(x => x.Name == "Runaway");
                        Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                        m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Mode").SetValue(0, 1);
                        for (int b = 0; b < 40; b++) lock (ReBuzzCore.AudioLock) { work = Studio.Live(work, () => new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings)); work.MainAudioFillBuffer(buffer, 0, 512); }
                        Settle();
                        window.RefreshNow();
                        var view = Tab<MachineView>(window, "Machines");
                        window.MouseMove(view.PointOf(m, window));
                        Settle();
                        Shot(window, "520-safety-diverged", "Safety: a machine whose signal ran away (the guard tripped): drawn red and muted; the problem bar says why in plain words, with Reset and Unmute and Parameters….", "Happens when a machine goes wild (NaN, infinity, over +60 dBFS).",
                            song: "a test song (one misbehaving machine)", notes: "Guard Test is the tests' own machine, built to diverge.");
                        Click(window, view.PointOf(m, window), MouseButton.Right);
                        menus.Add(view.Canvas.OpenMenu!);
                        Shot(window, "521-safety-diverged-menu", "Safety: the diverged machine's menu, Reset and Unmute first.", "Right-click the red machine.", song: "a test song (one misbehaving machine)");
                    });
                }
                else failures.Add("mac-520: the Guard Test machine isn't in the tests' Gear");
            }
            finally
            {
                NewSong();
                Close(window);
            }
            AfterAll();
        }
    }
}
