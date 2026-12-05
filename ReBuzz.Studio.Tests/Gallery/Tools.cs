// Fork (docs/specs/ui-gallery.md): the UI gallery, the tool windows. A part of GalleryTests: the harness and the test methods that call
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
        static void ToolShots(MainWindow window)
        {
            // P6b (ux-overhaul.md §9): ReBuzz.exe's tool windows, in the studio.
            Try("530-cpu-monitor", () => DialogOnOpen(window, () => ReBuzz.Studio.Shell.Tools.CpuMonitorWindow.Open(Studio.Host, window),
                "530-cpu-monitor", "View ▸ CPU Monitor: each machine's share of the audio engine's time as a bar (the control color's track, an accent fill) and a percentage, its cycles and its longest hold; the columns have tips; the engine's total and the overhead no machine accounts for. UX48: on the tool-window header.",
                "View ▸ CPU Monitor."));
            Try("531-signal-analysis", () => DialogOnOpen(window, () =>
            {
                var master = Studio.Host.Core.SongCore.Machines.First(m => m.DLL.Info.Type == BuzzGUI.Interfaces.MachineType.Master);
                var analysis = ReBuzz.Studio.Shell.Tools.SignalAnalysisWindow.Open(Studio.Host, master, window);
                int rate = System.Math.Max(1, Studio.Host.Core.SelectedAudioDriverSampleRate);
                var tone = new float[8192];
                for (int i = 0; i < tone.Length / 2; i++)
                {
                    double t = i / (double)rate;
                    tone[2 * i] = (float)(12000 * System.Math.Sin(2 * System.Math.PI * 220 * t) + 6000 * System.Math.Sin(2 * System.Math.PI * 1320 * t) + 2000 * System.Math.Sin(2 * System.Math.PI * 5280 * t));
                    tone[2 * i + 1] = (float)(9000 * System.Math.Sin(2 * System.Math.PI * 330 * t) + 3000 * System.Math.Sin(2 * System.Math.PI * 2640 * t));
                }
                analysis.Tap.Add(tone, true);
                analysis.Tick();
            }, "531-signal-analysis", "Signal Analysis of the Master (a machine's menu ▸ Signal Analysis...): the spectrum on a log frequency axis with a window to choose (Hann first) and a peak line that falls slowly, the scope under it; L and R in the graph series colors with a legend. Here fed a test tone.",
                "Right click a machine ▸ Signal Analysis...."));
            Try("532-hard-disk-recorder", () => DialogOnOpen(window, () => ReBuzz.Studio.Shell.Tools.HardDiskRecorderWindow.Open(Studio.Host, window),
                "532-hard-disk-recorder", "View ▸ Hard Disk Recorder: records the Master to a wave file as it plays (Record), or exactly over the song's loop (Record loop); the file is named after the song and numbered, the bit depth is a choice. Without an audio output the reason comes first, with a button to Preferences ▸ Audio.",
                "View ▸ Hard Disk Recorder."));
            Try("533-debug-console", () => DialogOnOpen(window, () =>
            {
                Studio.Host.Core.DCWriteLine("Song loaded: " + GallerySong.Title);
                Studio.Host.Core.DCWriteLine("Machine Neo Delay: latency 0 samples", BuzzGUI.Interfaces.DCLogLevel.Information);
                Studio.Host.Core.DCWriteLine("Audio: the output was reopened at 48000 Hz", BuzzGUI.Interfaces.DCLogLevel.Warning);
                ReBuzz.Studio.Shell.Tools.DebugConsoleWindow.Open(Studio.Host, window);
            }, "533-debug-console", "View ▸ Debug Console: the engine's log, newest at the bottom, with a level filter, a text filter, Clear, Copy and Follow.",
                "View ▸ Debug Console."));
            Try("534-midi-bindings", () => DialogOnOpen(window, () =>
            {
                var backend = new ReBuzz.Agent.MidiBackend(Studio.Host.Core);
                var machine = Studio.Host.Core.SongCore.MachinesList.FirstOrDefault(m => m.DLL.Info.Type == BuzzGUI.Interfaces.MachineType.Generator);
                var parameter = machine?.ParameterGroups.SelectMany(g => g.Parameters).FirstOrDefault(p => p.Type != BuzzGUI.Interfaces.ParameterType.Note && p.Type != BuzzGUI.Interfaces.ParameterType.Internal && p.Group.Type == BuzzGUI.Interfaces.ParameterGroupType.Global);
                if (machine != null && parameter != null) backend.Bind(machine.Name, parameter.Name, 0, 1, 74);
                ReBuzz.Studio.Shell.Tools.MidiBindingsWindow.Open(Studio.Host, window);
            }, "534-midi-bindings", "View ▸ MIDI Bindings: every parameter a MIDI controller drives, by machine, parameter and track (counted from 1), with its channel and controller, a filter and a Clear button per row.",
                "View ▸ MIDI Bindings."));
            // P6c (ux-overhaul.md §9): the on-screen piano keyboard.
            Try("537-piano-keyboard", () => DialogOnOpen(window, () =>
            {
                Studio.Host.Core.MIDIFocusMachine = Studio.Host.Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == BuzzGUI.Interfaces.MachineType.Generator);
                ReBuzz.Studio.Shell.Tools.PianoKeyboardWindow.Open(Studio.Host, window);
            }, "537-piano-keyboard", "View ▸ Piano Keyboard (or the Keys button in the MIDI bar): the keyboard every machine window has under its content, here playing the machine that has the MIDI focus; 11 pt key labels on the white keys, the strip's buttons in the ghost style.",
                "View ▸ Piano Keyboard."));
            Try("535-latency", () => DialogOnOpen(window, () =>
                _ = ReBuzz.Studio.Shell.Tools.LatencyDialog.Ask(Studio.Host.Core.SongCore.MachinesList.First(m => m.DLL.Info.Type != BuzzGUI.Interfaces.MachineType.Master)),
                "535-latency", "Latency... on a machine's menu: the latency the machine reports and a switch to override it with a number of samples for the delay compensation.",
                "Right click a machine ▸ Latency...."));
            Try("536-song-properties", () => DialogOnOpen(window, () => _ = ReBuzz.Studio.Shell.Tools.SongPropertiesDialog.Ask(Studio.Host.Core),
                "536-song-properties", "Edit ▸ Song Properties...: tempo, ticks per beat and playback speed (a percent of normal, 100% = normal) of the song, checked as they are typed.",
                "Edit ▸ Song Properties..."));
        }
    }
}
