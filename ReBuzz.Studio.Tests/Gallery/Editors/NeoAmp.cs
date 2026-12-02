// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Amp. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoAmpShots(List<MachineCore> made)
        {
            // AMP1: Neo Amp's editor with a preset loaded: the amp's knobs, the cabinet's picture with the mic and the cuts drawn on it, the tuner
            // and the output. The cabinet is made in the background: the shot waits for it (Busy), then plays blocks of a steady tone (the tuner needs a
            // tenth of a second of it).
            void AmpShot(string id, string machineName, int[] raws, double hz, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Amp", machineName);
                    string[] names = { "Input", "Trim", "Gate", "Gate release", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master", "Quality", "Cabinet", "Wave", "Mic position", "Low cut", "High cut", "Tuner", "Reference", "Output", "Mix", "Amount" };
                    string[] props = { "InputCh", "Trim", "GateThresh", "GateRelease", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master", "Quality", "Cabinet", "CabWave", "MicPos", "LowCut", "HighCut", "Tuner", "Reference", "Output", "Mix", "Amount" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    var inst = m.ManagedMachine!;
                    // (the host hands the values to the machine at the song's tick; the shot does not tick, so they are set on it directly)
                    for (int k = 0; k < props.Length; k++) inst.GetType().GetProperty(props[k])!.SetValue(inst, raws[k]);
                    var busy = inst.GetType().GetProperty("Busy")!;
                    var work = inst.GetType().GetMethod("Work")!;
                    var output = new Buzz.MachineInterface.Sample[256];
                    var input = new Buzz.MachineInterface.Sample[256];
                    for (int tries = 0; tries < 400 && (bool)busy.GetValue(inst)!; tries++) System.Threading.Thread.Sleep(10);
                    for (int b = 0; b < 40; b++)
                    {
                        for (int i = 0; i < 256; i++)
                        {
                            float s = (float)(System.Math.Sin(2 * System.Math.PI * hz * (b * 256 + i) / 48000.0) * 6000);
                            input[i] = new Buzz.MachineInterface.Sample(s, s);
                        }
                        lock (ReBuzzCore.AudioLock) work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                    }
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Amp; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            AmpShot("804-neo-amp-editor", "Amp", new[] { 2, 500, 167, 589, 3, 600, 550, 680, 520, 550, 400, 400, 700, 1, 3, 0, 250, 0, 1000, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp with the preset \"Crunch — Classic Rock\" loaded: the Input section (channel, Trim, Gate and its release, the level meter), the Amp section (voicing, Quality, Gain and the tone stack knobs, Sag, Presence, Resonance and Master), the Cabinet section (the closed 4x12's response with the mic position and cuts drawn on it, Wave, Mic position and the two cuts), the Tuner section (off: the display says so) and Output with Amount and Mix side by side.");
            AmpShot("805-neo-amp-tuner", "Amp 2", new[] { 2, 500, 417, 458, 5, 825, 550, 250, 680, 100, 600, 550, 550, 1, 3, 0, 200, 502, 1000, 1, 25, 500, 1000, 1000 }, 110.0,
                "Neo Amp with the preset \"High Gain — Tight Rhythm\" and the Tuner on, listening to a steady 110 Hz tone: the display shows A2 with its cents and a needle on the scale, the cabinet picture has the low cut drawn on it, and the output is muted.");
            AmpShot("806-neo-amp-missing-wave", "Amp 3", new[] { 2, 500, 0, 589, 3, 600, 550, 680, 520, 550, 400, 400, 700, 1, 7, 4, 250, 0, 1000, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp with Cabinet set to Wave and slot 5 empty: the picture shows the closed 4x12 that plays instead, in its colour, and the line in the amber warning colour says that Wave 5 is not in the song.");
        }
    }
}
