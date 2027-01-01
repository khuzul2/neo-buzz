// Fork (docs/specs/ux-overhaul.md, #368): the one top bar and the bottom line's switches. Every control of the old bar and of the old row of views is
// pressed here where it is now.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;

namespace ReBuzz.Studio.Tests
{
    public class OneBarTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        static MainWindow Open(double width = 1440)
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            var window = new MainWindow(Studio.Host) { Width = width, Height = 900 };
            window.Show();
            window.RefreshNow();
            Settle();
            return window;
        }

        static void Close(MainWindow window)
        {
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Looping = false;
            Core.Modified = false;
            window.Close();
            Dialogs.Responder = null;
        }

        static Point Middle(Avalonia.Controls.Control c, Window window) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value;

        static void Click(Avalonia.Controls.Control c, MainWindow window)
        {
            var at = Middle(c, window);
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Settle();
            window.RefreshNow();
            Settle();
        }

        [AvaloniaTest]
        public void TheBarsSwitchesDoWhatTheirMenuEntriesDo()
        {
            var window = Open();
            try
            {
                var bar = window.Transport;
                foreach (string view in new[] { "Arrangement", "Session", "Machines" })
                {
                    Click(window.Switcher.Segments[view], window);
                    Assert.That((window.Tabs.SelectedItem as TabItem)?.Header, Is.EqualTo(view));
                }
                Click(bar.LoopButton, window);
                Assert.That(Core.Looping, Is.True, "Loop");
                Click(bar.MetronomeButton, window);
                Assert.That(bar.MetronomeOn, Is.True, "Metronome");
                Click(bar.MetronomeButton, window);
                bool browser = bar.Browser.IsChecked == true;
                Click(bar.Browser, window);
                Assert.That(bar.Browser.IsChecked, Is.EqualTo(!browser), "Browser");
                Click(bar.Browser, window);
                Click(bar.Map, window);
                Assert.That(bar.Map.IsChecked, Is.True, "Map is lit while the mode is on");
                window.ToggleMapMode();
                window.RefreshNow();
                Assert.That(bar.Map.IsChecked, Is.False, "and not after it");
                Click(bar.Search, window);
                Assert.That(window.SearchBox, Is.Not.Null, "Search");
                Avalonia.Headless.HeadlessWindowExtensions.KeyPressQwerty(window, PhysicalKey.Escape, RawInputModifiers.None); Settle(); Assert.That(window.SearchBox, Is.Null, "Esc closes it");
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void OverdubIsTheSessionsOrTheArrangementsByTheViewShown()
        {
            var window = Open();
            try
            {
                var bar = window.Transport;
                window.ShowView("Session");
                Settle();
                Click(bar.OverdubButton, window);
                Assert.That(Core.SessionLayout.IsSessionRecording, Is.True);
                Assert.That(Core.Arrangement.Takes.Overdub, Is.False);
                Assert.That(bar.OverdubButton.IsChecked, Is.True);
                Click(bar.OverdubButton, window);
                Assert.That(Core.SessionLayout.IsSessionRecording, Is.False);
                window.ShowView("Arrangement");
                Settle();
                Click(bar.OverdubButton, window);
                Assert.That(Core.Arrangement.Takes.Overdub, Is.True);
                Assert.That(Core.SessionLayout.IsSessionRecording, Is.False);
                Click(bar.OverdubButton, window);
                Assert.That(Core.Arrangement.Takes.Overdub, Is.False);
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void ADoubleClickOnStopGoesToTheStart()
        {
            var window = Open();
            try
            {
                Core.SongCore.SongEnd = 64;
                Core.SongCore.LoopEnd = 64;
                Core.SongCore.PlayPosition = 16;
                Click(window.Transport.StopButton, window);
                Assert.That(Core.SongCore.PlayPosition, Is.EqualTo(16), "one click stops where it is");
                var at = Middle(window.Transport.StopButton, window);
                MachineViewTests.DoubleClick(window, at);
                Settle();
                Assert.That(Core.SongCore.PlayPosition, Is.Zero);
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TapShowsAtTheTempoWithTheMouseOrTheKeyboardAndMovesNothing()
        {
            var window = Open();
            try
            {
                var bar = window.Transport;
                window.MouseMove(new Point(700, 600));
                Settle();
                double signature = bar.SignatureBox.Bounds.X;
                Assert.That(bar.TapButton.IsVisible, Is.False);
                window.MouseMove(Middle(bar.Tempo, window));
                Settle();
                Assert.That(bar.TapButton.IsVisible, Is.True, "the mouse");
                Assert.That(bar.SignatureBox.Bounds.X, Is.EqualTo(signature), "nothing beside it moved");
                window.MouseMove(new Point(700, 600));
                Settle();
                Assert.That(bar.TapButton.IsVisible, Is.False);
                var field = bar.Tempo.GetVisualDescendants().OfType<InputElement>().Prepend(bar.Tempo).First(c => c.Focusable);
                field.Focus(NavigationMethod.Tab);
                Settle();
                Assert.That(bar.TapButton.IsVisible, Is.True, "the keyboard");
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void AClickOnThePositionShowsMinutesAndIsRemembered()
        {
            var window = Open();
            try
            {
                Assert.That(Shown(window), Is.EqualTo("1.1.1"));
                Click(window.Transport.ClockButton, window);
                Assert.That(Shown(window), Is.EqualTo("0:00"));
                window.Close();
                window = Open();
                Assert.That(Shown(window), Is.EqualTo("0:00"), "the next window too");
                Click(window.Transport.ClockButton, window);
                Assert.That(Shown(window), Is.EqualTo("1.1.1"));
            }
            finally { Close(window); }
            static string Shown(MainWindow w) => w.Transport.ClockButton.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible).Text;
        }

        [AvaloniaTest]
        public void TheMorePanelHoldsTheMidiTargetAndTheWindowsTools()
        {
            var window = Open();
            try
            {
                var bar = window.Transport;
                Click(bar.More, window);
                foreach (var c in new Avalonia.Controls.Control[] { bar.MidiFocus.Machines, bar.MidiFocus.Lock, bar.MidiFocus.Keys, window.HistoryButton, window.NotesButton, window.MidiPageButton })
                    Assert.That(c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Bounds.Width > 0, Is.True, AutomationProperties.GetName(c));
                window.HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(Views.Inspector.HistoryWindow.IsOpenNow, Is.True);
                window.HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(Views.Inspector.HistoryWindow.IsOpenNow, Is.False);
                bar.More.Flyout!.Hide();
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TheBottomSwitchesOpenAndCloseTheirPanelsAndLightWithThem()
        {
            var window = Open();
            try
            {
                foreach (var (button, command) in new[] { (window.ClipSwitch, "view.clip"), (window.DeviceSwitch, "view.device"), (window.MixerWindowButton, "view.mixerwindow") })
                {
                    Assert.That(ToolTip.GetTip(button) as string, Does.Contain(StudioKeymap.Get(command).KeyLabel()));
                    if (button.IsChecked == true) Click(button, window);
                    Assert.That(button.IsChecked, Is.False, command);
                    Click(button, window);
                    Assert.That(button.IsChecked, Is.True, command + " opens");
                    Click(button, window);
                    Assert.That(button.IsChecked, Is.False, command + " closes");
                }
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TheDevicesUnderAClipAreItsMachinesWithNothingSelected()
        {
            var window = Open();
            try
            {
                var machine = ArrangementViewTests.Rig.Machine("Lead");
                machine.CreateClip("Hook", 16);
                Views.ClipView.Edit(machine.Clips.Single(c => c.Name == "Hook"));
                window.ShowView("Machines");
                window.Detail.Close();
                Views.StudioSelection.For(Core).Clear(this);
                Settle();
                window.Detail.ShowClip();
                window.Detail.ShowDevice();
                Settle();
                Assert.That(Views.ClipView.Page?.Clip?.Name, Is.EqualTo("Hook"));
                Assert.That(window.GetVisualDescendants().OfType<Views.Device.DeviceDock>().First().Machine, Is.SameAs(machine));
            }
            finally { window.Detail.Close(); Close(window); }
        }

        [AvaloniaTest]
        public void ClipAndDevicesTogetherLeaveTheSessionThreeRowsAt900Points()
        {
            var window = Open();
            try
            {
                window.ShowView("Session");
                Click(window.ClipSwitch, window);
                Click(window.DeviceSwitch, window);
                Assert.That(window.Detail.BothShown, Is.True);
                var session = window.GetVisualDescendants().OfType<Views.Session.SessionView>().First();
                double panel = window.Detail.TranslatePoint(new Point(0, 0), window)!.Value.Y;
                int rows = 0;
                for (int scene = 0; scene < 8; scene++)
                    if (session.GetVisualDescendants().OfType<Views.Session.SessionView.SceneCell>().ElementAtOrDefault(scene) is { } cell
                        && cell.TranslatePoint(new Point(0, cell.Bounds.Height), window) is { } end && end.Y <= panel) rows++;
                Assert.That(rows, Is.GreaterThanOrEqualTo(3));
                TestContext.Out.WriteLine($"rows {rows}");
            }
            finally { window.Detail.Close(); Close(window); }
        }

        [AvaloniaTest]
        public void EveryControlOfTheBarHasANameAndATooltip()
        {
            var window = Open();
            try
            {
                var bar = window.Transport;
                foreach (var c in bar.GetVisualDescendants().OfType<Avalonia.Controls.Control>().Where(c => c is Button or ComboBox && c.TemplatedParent == null))
                {
                    Assert.That(AutomationProperties.GetName(c), Is.Not.Null.And.Not.Empty, c.ToString());
                    Assert.That(ToolTip.GetTip(c), Is.Not.Null, AutomationProperties.GetName(c));
                }
            }
            finally { Close(window); }
        }
    }
}
