// UX42 (#268): the context menus of the Arrangement, the Session View and the Audio page. A menu has at most 16 rows (its commands and
// submenus; a separator is not a row) and is never taller than its window; the grouping is the audit's (A-037 to A-041): Clip ▸, Time ▸ and Loop ▸
// in the Arrangement, "Add a Track for" over the machines that can have one, "Use Another Clip of …" and "MIDI Map ▸" in the Session's clip menu,
// the Session Options behind ⚙, "Convert to MIDI ▸" in the waveform's menu. Opening a menu closes the one before it, flyouts included.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Audio;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.SessionRig;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    public class ContextMenuTests
    {
        const int MostRows = 16;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>What a person reads on an item: its text, or the text of the row that holds a shortcut beside it.</summary>
        static string Text(MenuItem item) => item.Header switch
        {
            string s => s,
            DockPanel d => d.Children.OfType<TextBlock>().Last().Text,
            _ => item.Tag as string,
        };

        static IEnumerable<string> Headers(ItemsControl menu) => menu.Items.OfType<MenuItem>().Select(Text);

        static MenuItem Sub(ItemsControl menu, string header) => menu.Items.OfType<MenuItem>().Single(i => Text(i) == header);

        static void Fits(ContextMenu menu, TopLevel window, string what)
        {
            Assert.That(menu.IsOpen, Is.True, what + " is open");
            Assert.That(menu.Items.OfType<MenuItem>().Count(), Is.LessThanOrEqualTo(MostRows), what + ": at most 16 rows");
            Assert.That(menu.Bounds.Height, Is.LessThanOrEqualTo(window.Bounds.Height), what + ": no taller than the window");
        }

        // ------------------------------------------------------------------ the Session View (A-038, A-039, A-040)

        [AvaloniaTest]
        public void TheSessionMenusAreShortAndGrouped()
        {
            using var rig = new SessionRig("Drums", "Lead");
            rig.Add("Neo Delay", "Delay", track: false);
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36));
            rig.Clip(rig.Machine("Drums"), "Fill", Bar);
            rig.Layout.Ensure();
            var view = rig.Show();

            // A clip: Edit Clip, Use Another Clip of Drums ▸, one MIDI Map ▸, and no hint such as "double-click" in the shortcut column.
            rig.Click(view.SlotAt(0, 0), MouseButton.Right, fx: 0.6);
            var clip = view.LastMenu;
            Fits(clip, rig.Window, "the clip's menu");
            Assert.That(Headers(clip), Does.Contain("Edit Clip").And.Contain("Use Another Clip of Drums").And.Contain("MIDI Map").And.Contain("Color"));
            Assert.That(Headers(clip), Has.None.StartsWith("MIDI learn").And.None.StartsWith("Assign clip"), "the old wording is gone");
            Assert.That(Sub(clip, "MIDI Map").Items.OfType<MenuItem>().Count(), Is.EqualTo(2), "learn and clear: one submenu, not two rows");
            Assert.That(clip.Items.OfType<MenuItem>().Select(i => i.Header).OfType<DockPanel>().SelectMany(d => d.Children.OfType<TextBlock>()).Select(t => t.Text),
                Has.None.EqualTo("double-click"), "a hint is not a shortcut");
            rig.Settle();
            clip.Close();

            // An empty slot.
            rig.Click(view.SlotAt(1, 3), MouseButton.Right, fx: 0.6);
            Fits(view.LastMenu, rig.Window, "the empty slot's menu");
            Assert.That(Headers(view.LastMenu), Does.Contain("Create Clip").And.Contain("Use Another Clip of Lead"));
            view.LastMenu.Close();

            // A scene, a track header.
            rig.Click(view.Scenes[1], MouseButton.Right);
            Fits(view.LastMenu, rig.Window, "the scene's menu");
            view.LastMenu.Close();
            rig.Click(view.Headers[0], MouseButton.Right);
            Fits(view.LastMenu, rig.Window, "the track's menu");
            view.LastMenu.Close();

            // + Track: a heading, then the machines without a track; never the Master, never one that has a track.
            rig.Click(view.AddTrackButton);
            var add = view.LastMenu;
            Fits(add, rig.Window, "the + Track menu");
            var names = Headers(add).ToList();
            Assert.That(names, Does.Contain("Add a Track for").And.Contain("Delay"));
            Assert.That(names, Has.None.EqualTo("Master").And.None.EqualTo("Drums").And.None.EqualTo("Lead"));
            Assert.That(names.IndexOf("Add a Track for"), Is.LessThan(names.IndexOf("Delay")), "the heading is over the machines");
            Assert.That(add.Items.OfType<MenuItem>().Single(i => (i.Header as string) == "Add a Track for").IsEnabled, Is.False, "the heading is not a command");
            add.Close();

            // ⚙: the Session Options. The mixer toggle is the toolbar's; the MIDI commands are one submenu; each option has a line of help.
            rig.Click(view.SettingsButton);
            var options = view.LastMenu;
            Fits(options, rig.Window, "the ⚙ menu");
            var tags = options.Items.OfType<MenuItem>().Select(i => i.Tag as string).ToList();
            Assert.That(tags, Does.Contain("heading").And.Contain("New clip length").And.Contain("Sync").And.Contain("Controllers").And.Contain("Return tracks").And.Contain("MIDI Map"));
            Assert.That(tags, Has.None.EqualTo("Show mixer"), "Show Mixer is the toolbar's Mixer button");
            Assert.That(options.Items.OfType<MenuItem>().Select(i => i.Tag as string), Has.None.StartsWith("MIDI learn"), "the learn items are in MIDI Map ▸");
            var withHelp = options.Items.OfType<MenuItem>().Where(i => i.Header is StackPanel).ToList();
            Assert.That(withHelp.Count, Is.GreaterThanOrEqualTo(8));
            foreach (var item in withHelp)
            {
                var texts = ((StackPanel)item.Header!).Children.OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.That(texts, Has.Count.EqualTo(2), "a name and one line of help");
                Assert.That(texts[1], Does.EndWith("."), "the help is a sentence");
            }
            Assert.That(view.ClickMenuItem("Record length/1 bar"), Is.True, "the paths the tests use still work");
            rig.Settle();
            Assert.That(rig.Layout.Document.RecordBars, Is.EqualTo(1));
        }

        [AvaloniaTest]
        public void OpeningAMenuClosesTheOneBeforeAndItsFlyout()
        {
            using var rig = new SessionRig("Drums");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            rig.Clip(rig.Machine("Drums"), "Fill", Bar);
            rig.Layout.Ensure();
            var view = rig.Show();

            rig.Click(view.SlotAt(0, 0), MouseButton.Right, fx: 0.6);
            var first = view.LastMenu;
            var flyout = Sub(first, "Use Another Clip of Drums");
            flyout.IsSubMenuOpen = true;
            rig.Settle();
            Assert.That(flyout.IsSubMenuOpen, Is.True, "the flyout is open");

            // A second menu, opened while the first is still up (a menu key, a second right click on a control that doesn't dismiss): the first goes with its flyout.
            view.ShowSceneMenu(view.Scenes[1]);
            rig.Settle();
            Assert.That(view.LastMenu, Is.Not.SameAs(first));
            Assert.That(first.IsOpen, Is.False, "the first menu closed");
            Assert.That(flyout.IsSubMenuOpen, Is.False, "and its flyout with it");
            Assert.That(view.LastMenu.IsOpen, Is.True);
            view.LastMenu.Close();
        }

        // ------------------------------------------------------------------ the Arrangement (A-037, A-038)

        sealed class ArrangementRig : IDisposable
        {
            readonly bool looping;
            public MainWindow Window { get; }
            public SequenceView View { get; }

            public ArrangementRig(bool arrangement)
            {
                var core = Studio.Host.Core;
                looping = core.Looping;
                core.ExecuteCommand(BuzzCommand.Stop);
                core.Modified = false;
                core.ExecuteCommand(BuzzCommand.NewFile);
                Settle();
                var song = core.SongCore;
                var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                foreach (var name in new[] { "Lead", "Bass" })
                {
                    song.CreateMachine("Neo Poly", null, name, null, null, null, -1, -0.3f + 0.2f * song.MachinesList.Count, 0.3f);
                    var machine = song.MachinesList.Last(m => m.Name == name);
                    song.ConnectMachines(machine, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                    if (name == "Lead") song.AddSequence(machine, song.SequencesList.Count);
                }
                Window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                ToolTip.SetServiceEnabled(Window, false);
                Window.Show();
                var tab = Window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Arrangement");
                tab.IsSelected = true;
                Settle();
                View = (SequenceView)tab.Content!;
                if (arrangement)
                {
                    var button = View.ArrangementModeButton;
                    var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), Window)!.Value;
                    Window.MouseMove(p);
                    Window.MouseDown(p, MouseButton.Left);
                    Window.MouseUp(p, MouseButton.Left);
                    Settle();
                    Assert.That(View.IsArrangementMode, Is.True);
                }
            }

            public void RightClick(Control on, double fx, double fy)
            {
                Settle();
                var p = on.TranslatePoint(new Point(on.Bounds.Width * fx, on.Bounds.Height * fy), Window)!.Value;
                Window.MouseMove(p);
                Window.MouseDown(p, MouseButton.Right);
                Window.MouseUp(p, MouseButton.Right);
                Settle();
            }

            public void Dispose()
            {
                View.OpenMenu?.Close();
                Window.Close();
                Studio.Host.Core.Looping = looping;
            }
        }

        [AvaloniaTest]
        public void TheArrangementClipMenuGroupsItsCommands()
        {
            using var rig = new ArrangementRig(arrangement: true);
            var canvas = rig.View.Arrangement;
            var lane = Studio.Host.Core.Song.Sequences.First(q => q.Machine.Name == "Lead");
            var row = canvas.RowOf(lane);
            Assert.That(row, Is.Not.Null);
            var p = canvas.TranslatePoint(new Point(canvas.Geometry.XOf(0) + 40, canvas.YOf(row) + 0.55 * row.Height), rig.Window)!.Value;
            rig.Window.MouseMove(p);
            rig.Window.MouseDown(p, MouseButton.Right);
            rig.Window.MouseUp(p, MouseButton.Right);
            Settle();
            var menu = rig.View.OpenMenu;
            Assert.That(menu, Is.Not.Null);
            Fits(menu, rig.Window, "the Arrangement's menu");
            var top = Headers(menu).ToList();
            Assert.That(top, Does.Contain("Clip").And.Contain("Loop").And.Contain("Track").And.Contain("Edit Clip").And.Contain("Auto-warp"));
            Assert.That(Headers(Sub(menu, "Loop")), Is.EqualTo(new[] { "Set Loop Start", "Set Loop End" }));
            Assert.That(Headers(Sub(menu, "Track")), Does.Contain("Add Track").And.Contain("Add Lane").And.Contain("Rename Machine…"));
            var addTrack = Sub(Sub(menu, "Track"), "Add Track");
            var machines = Headers(addTrack).ToList();
            Assert.That(machines[0], Is.EqualTo("Add a Track for"));
            Assert.That(machines, Does.Contain("Bass").And.Not.Contain("Lead").And.Not.Contain("Master"), "Bass has no track yet, Lead has one, and the Master never gets one");
            Assert.That(Headers(menu), Has.None.EqualTo("Set Start").And.None.EqualTo("Rename Machine..."), "the old wording is gone");
        }

        [AvaloniaTest]
        public void TheSequenceGridMenuIsShortAndSaysWhatItDoes()
        {
            using var rig = new ArrangementRig(arrangement: false);
            rig.View.Focus();
            var canvas = rig.View.Canvas;
            var geo = canvas.Geometry;
            var p = canvas.TranslatePoint(new Point(geo.XOf(2 * 16) + 6, geo.YOf(0) + geo.TrackHeight * 0.6), rig.Window)!.Value;
            rig.Window.MouseMove(p);
            rig.Window.MouseDown(p, MouseButton.Left);
            rig.Window.MouseUp(p, MouseButton.Left);
            rig.Window.MouseDown(p, MouseButton.Right);
            rig.Window.MouseUp(p, MouseButton.Right);
            Settle();
            var menu = rig.View.OpenMenu;
            Assert.That(menu, Is.Not.Null);
            Fits(menu, rig.Window, "the Sequence grid's menu");
            Assert.That(Headers(Sub(menu, "Time")), Is.EqualTo(new[] { "Insert Time on All Tracks", "Delete Time on All Tracks" }));
            Assert.That(Headers(Sub(menu, "Loop")), Is.EqualTo(new[] { "Set Loop Start", "Set Loop End" }));
            Assert.That(Headers(Sub(menu, "Clip")), Does.Contain("Color").And.Contain("Quick Create Clips"));
            Assert.That(Headers(Sub(menu, "Track")), Does.Contain("Delete Track").And.Contain("Rename Machine…"));
            Assert.That(Headers(menu), Does.Contain("Set Time Signature…"));
        }

        // ------------------------------------------------------------------ the Audio page's waveform (A-041)

        [AvaloniaTest]
        public void TheWaveformMenuHasConvertToMidiAndNoSecondMenuOpensBehindIt()
        {
            var clip = new Func<IClip>(() => null);
            var pageMenu = ConvertFlow.ButtonMenu(clip);
            var wave = new WarpEditor();
            var frame = new DockPanel { ContextMenu = pageMenu };
            frame.Children.Add(wave);
            var window = new Window { Width = 600, Height = 300, Content = frame };
            ToolTip.SetServiceEnabled(window, false);
            window.Show();
            Settle();
            try
            {
                var convert = ConvertFlow.MenuFor(wave);
                Assert.That(convert, Is.Not.Null, "the waveform finds the page's clip");
                Assert.That(convert!.Header, Is.EqualTo("Convert to MIDI"));
                Assert.That(convert.Items.OfType<MenuItem>().Select(i => i.Tag as string),
                    Is.EqualTo(new[] { "Convert to MIDI: Melody", "Convert to MIDI: Harmony", "Convert to MIDI: Drums" }));

                // A context request on the waveform stops there: the page's menu (Melody…, Harmony…, Drums…, Slice) does not open under the waveform's own.
                var args = new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = wave };
                wave.RaiseEvent(args);
                Settle();
                Assert.That(args.Handled, Is.True, "the waveform took the request");
                Assert.That(pageMenu.IsOpen, Is.False, "the page's menu stays shut");

                // Anywhere else on the page it still opens.
                var other = new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = frame };
                frame.RaiseEvent(other);
                Settle();
                Assert.That(pageMenu.IsOpen, Is.True, "the page's own menu works elsewhere");
            }
            finally
            {
                pageMenu.Close();
                window.Close();
            }
        }
    }
}
