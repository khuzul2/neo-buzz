// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Chop. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoChopShots(List<MachineCore> made)
        {
            // CHP1: Neo Chop's editor with a preset loaded (the values are set before the editor opens): the mode tabs with the stutter on,
            // the stutter's page, the sixteen steps (dimmed while Gate is off, UX30) and Output.
            void ChopShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Chop", machineName);
                    string[] names = { "Stutter", "Stutter trigger", "Stutter every", "Slice", "Slice feel", "Repeats", "Pitch per repeat", "Decay per repeat", "Filter per repeat", "Repeat", "Repeat trigger", "Interval", "Chance", "Length", "Grid", "Grid feel", "Variation", "Retrigger", "Retrigger trigger", "Retrigger every", "Retrigger length", "Retrigger grid", "Retrigger feel", "Back to", "Tape", "Tape trigger", "Tape every", "Stop sync", "Stop time", "Stop curve", "Start sync", "Start time", "Gate", "Gate lock", "Gate rate", "Gate attack", "Gate release", "Gate depth", "Accent", "Step 1", "Step 2", "Step 3", "Step 4", "Step 5", "Step 6", "Step 7", "Step 8", "Step 9", "Step 10", "Step 11", "Step 12", "Step 13", "Step 14", "Step 15", "Step 16", "Pan", "Pan sync", "Pan rate", "Pan depth", "Pan shape", "Pan phase", "Smoothness", "Note picks slice", "Mix", "Amount" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Chop; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            ChopShot("811-neo-chop-editor", "Chop", new[] { 1, 0, 2, 2, 0, 7, 120, 5, 170, 0, 0, 0, 1000, 2, 1, 0, 0, 0, 0, 2, 3, 1, 0, 0, 0, 0, 2, 0, 642, 1000, 0, 300, 0, 0, 2, 199, 565, 1000, 40, 2, 1, 0, 1, 1, 0, 1, 0, 2, 1, 0, 1, 1, 0, 1, 1, 0, 3, 500, 1000, 0, 0, 301, 0, 1000, 500 },
                "Neo Chop with the preset \"Stutter — Sixteenth Stutter\" loaded: the mode tabs (Stutter on, the other five off), the Stutter page below them (Trigger, Every, Repeats, Slice and Feel, Pitch, Decay and Filter per repeat), the sixteen gate steps as one numbered cell each (Off, On or Acc), dimmed because Gate is off, and Output (OutputSection: Amount and Mix first, Smoothness, Note picks slice, the captioned meters at the right edge).");
            ChopShot("812-neo-chop-gate", "Chop 2", new[] { 0, 0, 2, 2, 0, 3, 120, 0, 200, 0, 0, 0, 1000, 2, 1, 0, 0, 0, 0, 2, 3, 1, 0, 0, 0, 0, 2, 0, 642, 1000, 0, 300, 1, 0, 1, 88, 511, 1000, 25, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 2, 0, 3, 500, 1000, 0, 0, 301, 0, 1000, 500 },
                "Neo Chop with the preset \"Gate — Pumping Step Gate\" loaded: the Gate tab open (Lock reads Song | Off, then Rate, Attack, Release, Depth, Accent) and the sixteen steps lit, as the preset sets them (accents on the beats; Off, On and Acc in the cells, the numbers centred over them).");
        }

        static void NeoChopSyncShots(List<MachineCore> made)
        {
            SyncPageShot(made, "813-neo-chop-tape-sync", "Neo Chop", "Chop 3", new[] { ("Stutter", 0), ("Tape", 1), ("Stop sync", 3), ("Stop feel", 1), ("Start sync", 2), ("Start feel", 2) }, "Tape",
                "Neo Chop, the Tape page in Sync: the stop time a dotted quarter and the start time a triplet eighth, as the tempo-time control reads them.");
            SyncPageShot(made, "814-neo-chop-gate-sync", "Neo Chop", "Chop 4", new[] { ("Stutter", 0), ("Gate", 1), ("Gate rate", 2), ("Gate feel", 2) }, "Gate",
                "Neo Chop, the Gate page in Sync: a triplet sixteenth step.");
            SyncPageShot(made, "815-neo-chop-gate-free", "Neo Chop", "Chop 5", new[] { ("Stutter", 0), ("Gate", 1), ("Gate rate", 10), ("Gate Hz", 705) }, "Gate",
                "Neo Chop, the Gate page in Free: the Gate Hz knob, the Feel greyed.");
            SyncPageShot(made, "816-neo-chop-pan-free", "Neo Chop", "Chop 6", new[] { ("Stutter", 0), ("Pan", 1), ("Pan sync", 0) }, "Pan",
                "Neo Chop, the Pan page in Free: the Pan rate in Hz.");
        }
    }
}
