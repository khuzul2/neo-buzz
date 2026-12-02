// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Envelope. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoEnvelopeShots(List<MachineCore> made)
        {
            // CU6a: Neo Envelope's editor with the new Velocity depth in its Output section (Note mode, a snappy pluck shape, Velocity at 70 %).
            Try("825-neo-envelope-editor", () =>
            {
                var m = Add(made, "Neo Envelope", "Env");
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                foreach (var (name, raw) in new[] { ("Attack", 120), ("Decay", 450), ("Sustain", 150), ("Release", 500), ("Curve", 650), ("Velocity", 700) })
                    group.Parameters.First(p => p.Name == name).SetValue(0, raw);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "825-neo-envelope-editor", "Neo Envelope in Note mode with a pluck shape (short Attack, Decay to a low Sustain, a bent Curve) and Velocity at 70 %: the Velocity knob is the last in the Output section, after Threshold, Curve and Glide; at 0 % every note opens the envelope fully, at 100 % a soft note opens it only a little.", "Add Neo Envelope; open its editor.");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
