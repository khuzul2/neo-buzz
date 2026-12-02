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
            void AmpShot(string id, string machineName, int[] raws, double hz, string text, int[] more = null, int[] sections = null)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Amp", machineName);
                    string[] names = { "Input", "Trim", "Gate", "Gate release", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master", "Quality", "Cabinet", "Wave", "Mic position", "Low cut", "High cut", "Tuner", "Reference", "Output", "Mix", "Amount" };
                    string[] props = { "InputCh", "Trim", "GateThresh", "GateRelease", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master", "Quality", "Cabinet", "CabWave", "MicPos", "LowCut", "HighCut", "Tuner", "Reference", "Output", "Mix", "Amount" };
                    // AMP2a: the 13 appended controls (Engine, Mic distance, Mic angle, Mic type, Mic 2, its position, distance, angle and type, Mic blend, Mic 2 align, Wave 2, Wave blend); the older shots show Classic
                    string[] moreNames = { "Engine", "Mic distance", "Mic angle", "Mic type", "Mics", "Mic 2 position", "Mic 2 distance", "Mic 2 angle", "Mic 2 type", "Mic blend", "Mic 2 align", "Wave 2", "Wave blend" };
                    string[] moreProps = { "EngineKind", "MicDist", "MicAngle", "MicType", "Mic2", "Mic2Pos", "Mic2Dist", "Mic2Angle", "Mic2Type", "MicBlend", "Mic2Align", "Wave2", "WaveBlend" };
                    more ??= new[] { 0, 500, 0, 0, 0, 700, 750, 0, 1, 500, 0, 0, 500 };
                    // AMP2d: the three sections, the speaker's parameters and the Tube preamp's (a new instance is Shaped + Simple + Designed with the own values of Classic rock and the closed 4x12)
                    string[] secNames = { "Preamp", "Power amp", "Cabinet model", "Speaker size", "Speakers", "Speaker back", "Box resonance", "Box damping", "Breakup", "Breakup tone", "Stages", "Triode", "Bias", "Supply", "Cathode bypass", "Coupling", "Stage high cut", "Bright" };
                    string[] secProps = { "Preamp", "PowerAmp", "CabModel", "SpkSize", "SpkCount", "SpkBack", "BoxFreq", "BoxQ", "BrkAmount", "BrkTone", "TubeStages", "Triode", "TubeBias", "TubeSupply", "CathodeBypass", "Coupling", "StageCut", "TubeBright" };
                    sections ??= new[] { 0, 0, 0, 2, 2, 0, 530, 600, 1000, 500, 2, 0, 693, 432, 2, 330, 1000, 0 };
                    names = names.Concat(moreNames).Concat(secNames).ToArray(); props = props.Concat(moreProps).Concat(secProps).ToArray(); raws = raws.Concat(more).Concat(sections).ToArray();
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
            // AMP2a: Circuit on the closed 4x12 with two microphones (the second unaligned, 25 cm off, 40 degrees), and two waves with the second missing.
            AmpShot("994-neo-amp-circuit-mics", "Amp 4", new[] { 2, 500, 167, 589, 3, 600, 550, 680, 520, 550, 400, 400, 700, 1, 3, 0, 250, 0, 1000, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp as Tube + Push-pull + Physical with the closed 4x12 and two microphones: the Amp section has the Preamp and Power amp choices, the Cabinet section has the Model choice beside the cabinet, the second row has the Tube preamp, the Speaker (the closed 4x12's own size, number, back, box resonance, damping and breakup) and the Waves section dimmed because the cabinet is not a wave, and the Microphones section has Mics 2, the first microphone (type, position, distance, angle) and the second (its own type, position, distance and angle, the blend and Align).",
                new[] { 0, 400, 250, 0, 1, 400, 800, 450, 2, 450, 0, 0, 500 }, new[] { 1, 1, 1, 2, 2, 0, 530, 600, 1000, 500, 2, 0, 693, 432, 2, 330, 1000, 0 });
            AmpShot("995-neo-amp-two-waves", "Amp 5", new[] { 2, 500, 0, 589, 3, 600, 550, 680, 520, 550, 400, 400, 700, 1, 7, 4, 250, 0, 1000, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp with Cabinet set to Wave, slot 4 as Wave and slot 6 as Wave 2, neither in the song: the Waves section is active with the blend, the microphone controls are dimmed (a wave has its microphone in it) and the amber line says that Waves 4 and 6 are not in the song.",
                new[] { 1, 500, 0, 0, 0, 700, 750, 0, 1, 500, 0, 6, 500 });
            // AMP2c: the Circuit engine's two-knob tone stacks: the Mid knob is dimmed (Clean: the active control; Bright clean: the passive two-knob control).
            AmpShot("996-neo-amp-circuit-clean-two-knob", "Amp 6", new[] { 2, 500, 0, 589, 0, 420, 680, 550, 280, 300, 50, 450, 450, 1, 2, 0, 600, 0, 550, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp as Tube + Push-pull + Physical with the preset \"Clean \u2014 Warm Jazz\" voicing (Clean): its tone stack is the active bass-and-treble control, so the Mid knob is dimmed and Bass and Treble are active; the rest of the Amp section and the Cabinet section as in the other Neo Amp shots.",
                new[] { 0, 500, 500, 0, 0, 700, 750, 0, 1, 500, 0, 0, 500 }, new[] { 1, 1, 1, 2, 1, 0, 604, 604, 1000, 500, 1, 0, 702, 456, 2, 188, 1000, 1 });
            AmpShot("997-neo-amp-circuit-bright-clean", "Amp 7", new[] { 2, 500, 0, 589, 1, 400, 500, 520, 420, 150, 400, 200, 350, 1, 1, 0, 150, 500, 1000, 0, 25, 500, 1000, 1000 }, 196.0,
                "Neo Amp as Tube + Push-pull + Physical with the preset \"Clean \u2014 Glassy\" voicing (Bright clean) on the open 1x12: its tone stack is the passive two-knob control, so the Mid knob is dimmed.",
                new[] { 0, 500, 0, 0, 0, 700, 750, 0, 1, 500, 0, 0, 500 }, new[] { 1, 1, 1, 2, 0, 1, 505, 375, 1000, 500, 1, 0, 702, 456, 1, 238, 714, 1 });
            // AMP2d: the sections one at a time. The Tube preamp on its own (its parameters active, the speaker's and the microphones dimmed on the Designed cabinet), and a
            // Push-pull stage on a Physical cabinet with the Shaped preamp (the speaker's parameters active, the Tube preamp's dimmed), the breakup raised to 150 %.
            AmpShot("998-neo-amp-tube-preamp", "Amp 8", new[] { 2, 500, 167, 589, 3, 600, 550, 680, 520, 550, 400, 400, 700, 1, 3, 0, 250, 0, 1000, 0, 25, 452, 1000, 1000 }, 196.0,
                "Neo Amp with the Tube preamp, the Simple power amp and the Designed cabinet: the Sections show Preamp Tube, the Tube preamp section (stages, triode, bias, supply, cathode bypass, coupling, stage high cut and bright) is active and the Speaker section and the microphones are dimmed because the cabinet is Designed.",
                null, new[] { 1, 0, 0, 2, 2, 0, 530, 600, 1000, 500, 2, 0, 693, 432, 2, 330, 1000, 0 });
            AmpShot("999-neo-amp-physical-speaker", "Amp 9", new[] { 2, 500, 0, 589, 7, 550, 500, 700, 580, 400, 500, 450, 650, 1, 5, 0, 200, 0, 1000, 0, 25, 308, 1000, 1000 }, 98.0,
                "Neo Amp on Bass drive with the Shaped preamp, the Push-pull power amp and the Physical cabinet (bass 4x10): the Speaker section (size, number, back, box resonance and damping, breakup amount at 150 % and tone) and the microphones are active and the Tube preamp section is dimmed.",
                new[] { 0, 400, 250, 0, 1, 400, 800, 450, 2, 450, 0, 0, 500 }, new[] { 0, 1, 1, 1, 2, 0, 385, 299, 1500, 500, 2, 0, 665, 480, 2, 7, 863, 0 });
        }
    }
}
