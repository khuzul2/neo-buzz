// Fork (docs/specs/ui-gallery.md): the UI gallery, MIDI map mode. A part of GalleryTests: the harness and the test methods that call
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
        static void MidiShots(MainWindow window, GallerySong.Song demo)
        {
            Try("036-midi-mapping", () =>
            {
                // MM1 (docs/specs/midi-mapping.md): map mode with badges and a control listening, the popover, the Inspector's track page, the top-bar track selector.
                var mm = Core.MidiMapping;
                ReBuzz.Midi.MidiEngine.SimulatedInputs = new[] { "Faders", "Pads" };
                try
                {
                    var ps = demo.Lead.ParameterGroupsList[1].Parameters.Where(x => x.Flags.HasFlag(BuzzGUI.Interfaces.ParameterFlags.State)).Take(6).ToList();
                    StudioSelection.For(Core).SelectMachine(demo.Lead, null);
                    mm.SetKnobGroup("Faders", Enumerable.Range(21, 8).Select(n => new ReBuzz.Midi.Mapping.MapSource("Faders", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, n)));
                    var trackId = mm.SelectedTrackId;
                    mm.SetSlot(trackId, 0, 0, ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[0].Name), new ReBuzz.Midi.Mapping.MapDrive());
                    mm.SetSlot(trackId, 0, 1, ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[1].Name), new ReBuzz.Midi.Mapping.MapDrive { Takeover = ReBuzz.Midi.Mapping.Takeover.Jump });
                    mm.SetSlot(trackId, 0, 2, ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[2].Name), new ReBuzz.Midi.Mapping.MapDrive());
                    mm.MapControl(new ReBuzz.Midi.Mapping.MapSource("Pads", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, 74), ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                        ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[3].Name), ReBuzz.Core.MapScope.Global);
                    mm.MapControl(new ReBuzz.Midi.Mapping.MapSource("Pads", ReBuzz.Midi.Mapping.MapKind.Note, 9, 36), ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                        ReBuzz.Midi.Mapping.MapTarget.Command(ReBuzz.Midi.Mapping.MapCommand.Play), ReBuzz.Core.MapScope.Global);
                    window.Detail.ShowDevice();
                    window.Transport.Refresh();
                    Settle();
                    window.ToggleMapMode();
                    Settle();
                    window.MapLayer.Rescan();
                    window.MapLayer.ArmTarget(ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[4].Name));
                    Settle();
                    window.MapLayer.Rescan();
                    Shot(window, "036-midi-map-mode", "MIDI map mode (MM1): the banner under the top bar, every mappable control outlined, badges on the mapped ones (K1 to K3 from the Faders group, a pad's CC), one control listening, the track selector at the right of the view strip.",
                        "Edit, Map MIDI controls (Ctrl+Alt+K).");
                    // The Device panel scrolled so a card is half out of view: its outline stops at the panel's edge and none reaches the Inspector.
                    double fullWidth = window.Width;
                    window.Width = 1100;      // narrow enough that the chain scrolls, whatever the fonts and the browser
                    Settle();
                    var chainScroller = ((ReBuzz.Studio.Views.Device.DeviceDock)window.Detail.DevicePage).Chain.Scroller;
                    Assert.That(MidiMappingUiTests.ScrollTheChainHalfACard(chainScroller), Is.True, "the device chain scrolls so a card is cut by its edge");
                    window.MapLayer.Rescan();
                    Shot(window, "036-midi-map-mode-scrolled", "MIDI map mode with the Device panel scrolled (MM1b): a card half out of view is outlined as far as it is in view, the outline stops at the panel's edge and none spills over the Inspector.",
                        "Edit, Map MIDI controls (Ctrl+Alt+K), then scroll the Device panel.");
                    chainScroller.Offset = default;
                    window.Width = fullWidth;
                    Settle();
                    window.MapLayer.Rescan();
                    window.MapLayer.Mode.Exit();
                    window.MapLayer.OpenForTarget(ReBuzz.Midi.Mapping.MapTarget.Parameter(demo.Lead.Name, ps[3].Name));
                    Settle();
                    Shot(window, "036-midi-popover", "The MIDI popover (MM1): scope (This track or Global), what it is mapped to, Listen and Unmap, the range, Invert and the takeover mode.",
                        "The MIDI button of a control, or a badge's Edit.");
                    window.MapLayer.Close();
                    Settle();
                    window.Transport.Refresh();
                    Shot(window, "036-midi-top-bar", "The track selector with two devices following (MM1b): ◀ Lead ▶ and a muted \"2 devices\" chip (their names are its tooltip), at the right end of the view strip's row under the top bar; the top bar keeps one row with Lock, Keys and the device picker.",
                        "Right end of the row of Arrangement, Session, Machines.",
                        notes: DescribeSelector(window));
                    var midiWin = ReBuzz.Studio.Views.Inspector.MidiControllerPageWindow.Open(Studio.Host, window);
                    Settle();
                    midiWin.Page.Refresh();
                    Shot(midiWin, "036-midi-track-page", "The MIDI Controller Page window for Lead's track: slots laid out as the knobs, the parameter and its value, a grey ring where the generator's pin answers, the controllers and their keys role.",
                        "Select a track; View ▸ MIDI Controller Page or MIDI Page in the top view strip.");
                    midiWin.Close();
                    Settle();
                    // MM2: the mixer's controls are mappable; the bank of 8 tracks a fader bank follows is outlined.
                    window.MapLayer.Mode.Exit();
                    mm.MapControl(new ReBuzz.Midi.Mapping.MapSource("Faders", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, 41), ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                        ReBuzz.Midi.Mapping.MapTarget.Mixer(ReBuzz.Midi.Mapping.MixerControl.Volume, "", 1), ReBuzz.Core.MapScope.Global);
                    mm.MapControl(new ReBuzz.Midi.Mapping.MapSource("Faders", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, 42), ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                        ReBuzz.Midi.Mapping.MapTarget.Mixer(ReBuzz.Midi.Mapping.MixerControl.Pan, "", 1), ReBuzz.Core.MapScope.Global);
                    mm.MapControl(new ReBuzz.Midi.Mapping.MapSource("Faders", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, 49), ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                        ReBuzz.Midi.Mapping.MapTarget.Mixer(ReBuzz.Midi.Mapping.MixerControl.Master), ReBuzz.Core.MapScope.Global);
                    window.ShowView("Session");
                    Core.SessionLayout.SetShowMixer(true);
                    Settle();
                    window.ToggleMapMode();
                    Settle();
                    window.MapLayer.Rescan();
                    Shot(window, "036-midi-mixer-map-mode", "MIDI map mode over the Session inline Mixer (MM2): every fader, pan, send, On and Solo outlined, the Master's fader too, badges on the mapped ones.",
                        "Edit, Map MIDI controls (Ctrl+Alt+K) in Session View.");
                    window.MapLayer.Mode.Exit();
                    window.Detail.Close();
                    Settle();
                }
                finally
                {
                    window.MapLayer.Mode.Exit();
                    mm.CancelListening();
                    mm.Edit((c, sg) => { c.Global.Clear(); c.Groups.Clear(); c.NoKeys.Clear(); sg.Tracks.Clear(); sg.Global = null; });
                    ReBuzz.Midi.MidiEngine.SimulatedInputs = null;
                    Settle();
                }
            });
        }
    }
}
