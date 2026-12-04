// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Split. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoSplitShots(List<MachineCore> made)
        {
            // SPL1: Neo Split's editor in its three modes, with a few blocks of a chord run through it so that the meters show what each output carries.
            void SplitShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Split", machineName);
                    string[] names = { "Mode", "Bands", "Slope", "Crossover 1", "Crossover 2", "Crossover 3", "Sensitivity", "Transient length", "Body smoothing" };
                    string[] props = { "Mode", "Bands", "Slope", "Xo1", "Xo2", "Xo3", "Sensitivity", "Length", "Smoothing" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    var inst = m.ManagedMachine!;
                    for (int k = 0; k < names.Length; k++)
                    {
                        group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                        inst.GetType().GetProperty(props[k])!.SetValue(inst, raws[k]);     // (the host hands the values over at the song's tick; the shot does not tick)
                    }
                    var work = inst.GetType().GetMethod("Work")!;
                    var outputs = new System.Collections.Generic.List<Buzz.MachineInterface.Sample[]>();
                    for (int o = 0; o < 4; o++) outputs.Add(new Buzz.MachineInterface.Sample[256]);
                    var inputs = new System.Collections.Generic.List<Buzz.MachineInterface.Sample[]> { new Buzz.MachineInterface.Sample[256] };
                    double[] hz = { 70, 110, 330, 900, 2400, 7000 };
                    for (int b = 0; b < 40; b++)
                    {
                        for (int i = 0; i < 256; i++)
                        {
                            double t = (b * 256 + i) / 44100.0, l = 0, r = 0;
                            for (int h = 0; h < hz.Length; h++)
                            {
                                double v = System.Math.Sin(6.283185307179586 * hz[h] * t) * 3000 / (1 + h * 0.4);
                                l += v * (h % 2 == 0 ? 1.0 : 0.4);
                                r += v * (h % 2 == 0 ? 0.4 : 1.0);
                            }
                            inputs[0][i] = new Buzz.MachineInterface.Sample((float)l, (float)r);
                        }
                        lock (ReBuzzCore.AudioLock) work.Invoke(inst, new object[] { outputs, inputs, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                    }
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Split; set its mode; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            SplitShot("872-neo-split-bands", "Split", new[] { 0, 2, 1, 2330, 5340, 8257, 500, 589, 100 },
                "Neo Split in Bands mode with four bands at 100 Hz, 800 Hz and 6 kHz and the steeper slope: the mode tabs, the frequency strip with the three crossover handles and the four bands drawn on it, the band names (Low, Low Mid, High Mid, High) in a strip under the plot in the bands' colours, the Bands and Slope choices and the three crossover knobs, and four meters on the right, each labelled with the band its output carries (Out 1 Low to Out 4 High).");
            SplitShot("873-neo-split-transient", "Split 2", new[] { 1, 2, 0, 2594, 5663, 8257, 700, 589, 100 },
                "Neo Split in Transient / Body mode: Sensitivity, Transient length and Body smoothing, and the four meters; Out 1 is labelled Transient, Out 2 Body, Out 3 and 4 are shown as unused.");
            SplitShot("874-neo-split-midside", "Split 3", new[] { 2, 2, 0, 2594, 5663, 8257, 500, 589, 100 },
                "Neo Split in Mid / Side mode: a note, centred in a panel as tall as the Bands page, that there is nothing to set, Out 1 labelled Mid and Out 2 Side, and the four meters (levels as \u221220.8 dB, \u2212\u221e dB).");
        }
    }
}
