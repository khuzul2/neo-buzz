// #376: a sidechain's source is chosen where it is used: the device's menu, the Machines view's two drop targets, and the wire's own menu.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Tracks;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Machines;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class SidechainTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static IMachine Make(string gear, string name, float x, float y)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, x, y);
            return Core.SongCore.Machines.Last(m => m.Name == name);
        }

        static void Wire(IMachine a, IMachine b, int input = 0)
        {
            foreach (var o in a.Outputs.Where(o => o.Destination.Name == "Master").ToList()) Core.SongCore.DisconnectMachines(o);
            Assert.That(MachineEdits.Connect(Core, a, b, 0, input), Is.True);
        }

        static IMachine Master => Core.SongCore.Machines.First(m => m.DLL.Info.Type == MachineType.Master);

        /// <summary>Bass → Bass Comp → Master, and Kick → Kick Drive → Master.</summary>
        static (IMachine Kick, IMachine Drive, IMachine Bass, IMachine Comp) Scene()
        {
            var kick = Make("Neo Poly", "Kick", -0.9f, -0.5f);
            var drive = Make("Neo Drive", "Kick Drive", -0.2f, -0.5f);
            var bass = Make("Neo Poly", "Bass", -0.9f, 0.4f);
            var comp = Make("Neo Comp", "Bass Comp", 0.1f, 0.4f);
            Wire(kick, drive);
            Wire(bass, comp);
            foreach (var m in new[] { drive, comp })
                if (!m.Outputs.Any()) MachineEdits.Connect(Core, m, Master);
            Settle();
            return (kick, drive, bass, comp);
        }

        static int Switch(IMachine m) => SidechainRouting.SwitchOf(m).GetValue(0);

        static MenuItem Item(ItemsControl menu, string header) => menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == header);

        static void Undo() { Core.SongCore.ActionStack.Undo(); Settle(); }
        static void Redo() { Core.SongCore.ActionStack.Redo(); Settle(); }

        [AvaloniaTest]
        public void TheDevicesMenuWiresTheKickAndSwitchesTheCompressorInOneStep()
        {
            var (window, _) = OpenEmpty();
            try
            {
                var (kick, drive, bass, comp) = Scene();
                var box = new ChainBox(Core, comp, true);
                Assert.That(box.Sidechain.IsVisible, Is.True);
                Assert.That(box.Sidechain.Text, Does.StartWith("Sidechain: None"));
                Assert.That(new ChainBox(Core, drive, true).Sidechain.IsVisible, Is.False, "one input: nothing to choose");

                var menu = SidechainPicker.Menu(Core, comp);
                Assert.That(menu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()), Is.EqualTo(new[] { "None", "Kick", "Before Effects" }), "its own track is not offered");
                Item(menu, "Kick").Command!.Execute(null);
                Settle();
                box.Refresh();
                Assert.That(SidechainRouting.WireOf(comp)?.Source, Is.EqualTo(drive), "the track as it sounds after its effects");
                Assert.That(Switch(comp), Is.EqualTo(1), "External");
                Assert.That(box.Sidechain.Text, Does.StartWith("Sidechain: Kick"));
                Assert.That(bass.Outputs.Single().DestinationChannel, Is.EqualTo(0));

                Undo();
                Assert.That(SidechainRouting.WireOf(comp), Is.Null, "one undo takes both back");
                Assert.That(Switch(comp), Is.EqualTo(0));
                Redo();
                Assert.That(SidechainRouting.WireOf(comp)?.Source, Is.EqualTo(drive));
                Assert.That(Switch(comp), Is.EqualTo(1));

                // Another source replaces it; None takes it away.
                Item(Item(SidechainPicker.Menu(Core, comp), "Before Effects"), "Kick").Command!.Execute(null);
                Settle();
                Assert.That(comp.Inputs.Where(i => i.DestinationChannel == 1).Select(i => i.Source), Is.EqualTo(new[] { kick }));
                Item(SidechainPicker.Menu(Core, comp), "None").Command!.Execute(null);
                Settle();
                Assert.That(SidechainRouting.StateOf(comp), Is.EqualTo(SidechainState.None));
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TheButtonSaysWhenASourceIsMissingOrSwitchedOff()
        {
            var (window, _) = OpenEmpty();
            try
            {
                var (_, drive, _, comp) = Scene();
                var box = new ChainBox(Core, comp, true);
                SidechainRouting.SwitchOf(comp).SetValue(0, 1);
                box.Refresh();
                Assert.That(box.Sidechain.Text, Does.Contain("Choose a Source"));
                SidechainRouting.Set(Core, comp, drive);
                SidechainRouting.SwitchOf(comp).SetValue(0, 0);
                box.Refresh();
                Assert.That(box.Sidechain.Text, Does.Contain("Kick (Off)"));
                Assert.That(SidechainRouting.Set(Core, comp, drive), Is.True, "choosing it again switches it on");
                Assert.That(Switch(comp), Is.EqualTo(1));
                Assert.That(comp.Inputs.Count(i => i.DestinationChannel == 1), Is.EqualTo(1));
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TheDevicePageKeepsTheSourceInItsBar()
        {
            var (window, _) = OpenEmpty();
            try
            {
                var (_, drive, _, comp) = Scene();
                SidechainRouting.Set(Core, comp, drive);
                foreach (double width in new[] { 1200.0, 640.0 })
                {
                    var page = new Views.Device.DevicePage(comp, false);
                    var host = new Avalonia.Controls.Window { Width = width, Height = 280, Content = page };
                    host.Show();
                    try
                    {
                        Settle();
                        Studio.Screenshot(host, "sidechain-page-" + width);
                        double At(Avalonia.Visual v) => Avalonia.VisualExtensions.TranslatePoint(v, new Avalonia.Point(0, v.Bounds.Height / 2), host)!.Value.Y;
                        Assert.That(page.Sidechain.IsEffectivelyVisible, Is.True);
                        Assert.That(page.Sidechain.Text, Does.StartWith("Sidechain: Kick"));
                        Assert.That(At(page.Sidechain), Is.EqualTo(At(page.EditorButton)).Within(3), width + ": on the bar's first row");
                        Assert.That(page.Sidechain.Compact, Is.EqualTo(width < 1000), width + ": shorter in a narrow panel");
                    }
                    finally { host.Close(); }
                }
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TheDevicePanelShowsTheSourceInBothThemes()
        {
            var (window, _) = OpenEmpty();
            var was = ReBuzz.Studio.Shell.Design.StudioTheme.Kind;
            try
            {
                var (_, drive, _, comp) = Scene();
                SidechainRouting.Set(Core, comp, drive);
                Platform.StudioMachineUiHost.DeviceOpener?.Invoke(comp);
                Settle();
                foreach (var kind in new[] { ReBuzz.Studio.Shell.Design.AppearanceTheme.Dark, ReBuzz.Studio.Shell.Design.AppearanceTheme.Light })
                {
                    ReBuzz.Studio.Shell.Design.StudioTheme.Kind = kind;
                    Settle();
                    Studio.Screenshot(window, "sidechain-device-" + kind.ToString().ToLowerInvariant());
                }
                var shown = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<SidechainPicker>().Where(p => p.IsEffectivelyVisible).ToList();
                Assert.That(shown, Is.Not.Empty);
                Assert.That(shown.Select(p => p.Text), Has.All.StartWith("Sidechain: Kick"));
            }
            finally
            {
                ReBuzz.Studio.Shell.Design.StudioTheme.Kind = was;
                Close(window);
            }
        }

        [AvaloniaTest]
        public void ADropOnTheUpperHalfGoesIntoTheSidechainAndTheLowerIntoTheInput()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var (_, drive, _, comp) = Scene();
                Point At(double part) { var b = view.Canvas.BoxOf(comp); return view.FromCanvas(new Point(b.Center.X, b.Y + b.Height * part), window); }
                Point Port() => view.FromCanvas(MachineGeometry.OutPort(view.Canvas.BoxOf(drive)), window);
                Drag(window, Port(), At(0.25), screenshotOnTheWay: "sidechain-drop");
                Assert.That(SidechainRouting.WireOf(comp)?.Source, Is.EqualTo(drive));
                Assert.That(Switch(comp), Is.EqualTo(1));
                Studio.Screenshot(window, "sidechain-wire");

                // The same two again, on the other half: the wire moves, and undo puts it back.
                Drag(window, Port(), At(0.75));
                Assert.That(SidechainRouting.WireOf(comp), Is.Null);
                Assert.That(drive.Outputs.Single(o => o.Destination == comp).DestinationChannel, Is.EqualTo(0));
                Assert.That(Switch(comp), Is.EqualTo(0));
                Undo();
                Assert.That(SidechainRouting.WireOf(comp)?.Source, Is.EqualTo(drive));
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void ASidechainWireLeavesTheTracksAsTheyAre()
        {
            var (window, _) = OpenEmpty();
            try
            {
                var (_, drive, _, comp) = Scene();
                string Shape() => string.Join("; ", SongTracks.Of(Core.SongCore).Entries.Select(e => e.Id + ":" + string.Join(",", e.Machines)));
                string before = Shape();
                SidechainRouting.Set(Core, comp, drive);
                Assert.That(Shape(), Is.EqualTo(before), "the bass is still a track of its own in the mixer, not a bus the kick feeds");
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void AKickInTheSidechainDucksTheBass()
        {
            var (window, _) = OpenEmpty();
            try
            {
                var (kick, _, bass, comp) = Scene();
                Assert.That(bass, Is.Not.Null);
                IParameter P(string n) => comp.ParameterGroups[1].Parameters.First(p => p.Name == n);
                P("Threshold").SetValue(0, 300); P("Ratio").SetValue(0, 1000); P("Attack").SetValue(0, 0); P("Release").SetValue(0, 300);
                double Reduction(bool routed)
                {
                    SidechainRouting.Set(Core, comp, routed ? kick : null);
                    if (!routed) SidechainRouting.SwitchOf(comp).SetValue(0, 1);      // External with nothing wired: silence to listen to
                    kick.SendMIDINote(0, 36, 127);
                    bass.SendMIDINote(0, 40, 127);
                    var managed = ((MachineCore)comp).ManagedMachine;
                    var e = managed.GetType().GetProperty("Engine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(managed);
                    var gr = e!.GetType().GetProperty("GainReductionDb")!;
                    var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
                    var buffer = new float[512];
                    float most = 0;
                    for (int i = 0; i < 100; i++)
                        lock (ReBuzzCore.AudioLock) { work.MainAudioFillBuffer(buffer, 0, 512); most = Math.Max(most, (float)gr.GetValue(e)!); }
                    kick.SendMIDINote(0, 36, 0);
                    bass.SendMIDINote(0, 40, 0);
                    return most;
                }
                Assert.That(Reduction(false), Is.LessThan(0.1), "nothing wired: no reduction");
                Assert.That(Reduction(true), Is.GreaterThan(6), "the kick turns the bass down");
            }
            finally { Close(window); }
        }
    }
}
