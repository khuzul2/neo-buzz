// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Prism. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoPrismShots(List<MachineCore> made)
        {
            // PRI1: Neo Prism's editor with a preset loaded (the values are set before the editor opens): the spectrum with the delay's time curve
            // (and its legend, drawn only while Delay is on, UX30), the five section tabs, the selected section's page and Output.
            void PrismShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Prism", machineName);
                    string[] names = { "Pitch", "Semitones", "Cents", "Formant keep", "Scramble", "Scramble amount", "Band width", "Scramble sync", "Scramble rate", "Scramble seed", "Freeze", "Freeze trigger", "Freeze every", "Freeze length", "Hold blend", "Blur", "Blur time", "Smear", "Delay", "Low time", "High time", "Delay sync", "Feedback", "Damping", "FFT size", "Mix", "Amount" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Prism; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            PrismShot("858-neo-prism-editor", "Prism", new[] { 1, 36, 100, 0, 0, 500, 8, 0, 565, 1, 0, 0, 2, 3, 1000, 1, 418, 4, 1, 300, 300, 0, 606, 400, 2, 600, 500 },
                "Neo Prism with the preset \"Pitch — Octave Up Shimmer\" loaded: the spectrum (in and out) with the delay's time curve and its legend (the Low and High time, 2 s on the axis) over it in the overlay colour, the five section tabs (Pitch and Delay on), the section page below, and Output (Amount and Mix first, then FFT size, the captioned meters at the right edge).");
            PrismShot("859-neo-prism-scramble", "Prism 2", new[] { 0, 24, 100, 0, 1, 700, 6, 2, 565, 7, 0, 0, 2, 3, 1000, 0, 354, 0, 0, 224, 447, 0, 404, 300, 2, 1000, 500 },
                "Neo Prism with the preset \"Scramble — Bin Shuffle Glitch\" loaded: the Scramble tab on and its page (synced to an eighth note); Delay is off, so the spectrum has no delay curve and no legend.");
        }

        static void NeoPrismSyncShots(List<MachineCore> made)
        {
            SyncPageShot(made, "860-neo-prism-delay-sync", "Neo Prism", "Prism 3", new[] { ("Delay", 1), ("Delay sync", 2), ("Delay feel", 1) }, "Delay",
                "Neo Prism, the Delay page in Sync: the times rounded to a dotted eighth (the control, captioned Time, has a division drop-down where the other machines have a knob).");
            SyncPageShot(made, "861-neo-prism-delay-free", "Neo Prism", "Prism 4", new[] { ("Delay", 1), ("Delay sync", 0) }, "Delay",
                "Neo Prism, the Delay page in Free: the times as set, the drop-down reads Free, the Feel greyed.");
            SyncPageShot(made, "862-neo-prism-scramble-sync", "Neo Prism", "Prism 5", new[] { ("Scramble", 1), ("Scramble sync", 3), ("Scramble feel", 2) }, "Scramble",
                "Neo Prism, the Scramble page in Sync: a triplet quarter note.");
        }
    }
}
