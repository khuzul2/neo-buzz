// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Looper. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoLooperShots(List<MachineCore> made)
        {
            // LOO1: Neo Looper's editor with a four-bar loop in it, playing: the waveform with its bar lines and play head, the state banner,
            // the pads, then Timing, Loop, Memory and Output.
            Try("841-neo-looper-editor", () =>
            {
                var m = Add(made, "Neo Looper", "Looper");
                var inst = m.ManagedMachine!;
                var engine = inst.GetType().GetProperty("Engine", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(inst)!;
                engine.GetType().GetMethod("ApplyLimitsNow")!.Invoke(engine, null);
                int frames = 4 * 96000 / 2;
                var l = new float[frames]; var r = new float[frames];
                var rng = new System.Random(5);
                for (int i = 0; i < frames; i++)
                {
                    double beat = i / 24000.0, inBeat = beat - System.Math.Floor(beat);
                    double kick = System.Math.Exp(-inBeat * 14) * System.Math.Sin(2 * System.Math.PI * (55 + 90 * System.Math.Exp(-inBeat * 30)) * inBeat);
                    double hat = (i / 12000) % 2 == 1 ? (rng.NextDouble() - 0.5) * System.Math.Exp(-(inBeat * 2 % 1) * 30) * 0.35 : 0;
                    double bass = 0.25 * System.Math.Sin(2 * System.Math.PI * (i < frames / 2 ? 73.4 : 98.0) * i / 48000.0);
                    l[i] = (float)(0.6 * kick + hat + bass);
                    r[i] = (float)(0.6 * kick - hat * 0.8 + bass);
                }
                engine.GetType().GetMethod("Load")!.Invoke(engine, new object[] { l, r, frames, 8.0 });
                var work = inst.GetType().GetMethod("Work")!;
                var output = new Buzz.MachineInterface.Sample[256];
                var input = new Buzz.MachineInterface.Sample[256];
                for (int b = 0; b < 120; b++) work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "841-neo-looper-editor", "Neo Looper holding a two-bar loop (a kick on every beat, a hat on the off-beats and a bass line that changes at the half): the waveform with its bar lines, the state banner, the Record, Play, Stop, Undo, Redo, Multiply and Clear pads, then Timing, Loop, Memory and Output with Amount and Mix.", "Add Neo Looper, load a loop into it, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
