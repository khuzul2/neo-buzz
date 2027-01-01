// #368: DetailPanel stacks Clip above Device so either or both can be shown together.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Detail;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class DetailStackTests
    {
        sealed class MemoryRegistry : IRegistryEx
        {
            readonly Dictionary<(string Path, string Key), object> store = new();

            public void Write<T>(string key, T x, string path = "BuzzGUI") => store[(path, key)] = x;

            public T Read<T>(string key, T def, string path = "BuzzGUI")
            {
                if (!store.TryGetValue((path, key), out var val)) return def;
                if (val is T typed) return typed;
                try { return (T)Convert.ChangeType(val, typeof(T)); }
                catch { return def; }
            }

            public IEnumerable<T> ReadNumberedList<T>(string key, string path = "BuzzGUI") => Array.Empty<T>();
            public Dictionary<string, object> ReadDictionary(string path = "BuzzGUI") => new();
            public void DeleteCurrentUserSubKey(string key) { }
            public IRegistryKey CreateCurrentUserSubKey(string subKey) => null;
            public void DeleteCurrentUserValue(string value, string path) => store.Remove((path, value));
        }

        sealed class PanelHost : IDisposable
        {
            public MemoryRegistry Registry { get; }
            public Border ClipView { get; }
            public Border DeviceView { get; }
            public Border AudioView { get; }
            public DetailPanel Panel { get; }
            public Window Window { get; }

            public PanelHost(MemoryRegistry registry = null, double width = 1440, double height = 900)
            {
                Registry = registry ?? new MemoryRegistry();
                ClipView = new Border { Background = Brushes.DarkSlateBlue };
                DeviceView = new Border { Background = Brushes.DarkSlateGray };
                AudioView = new Border { Background = Brushes.DarkOliveGreen };
                Panel = new DetailPanel(Registry, ClipView, DeviceView, AudioView);

                var root = new Grid
                {
                    RowDefinitions =
                    {
                        new RowDefinition(GridLength.Star),
                        new RowDefinition(GridLength.Auto),
                    }
                };
                var top = new Border { Background = Brushes.Black };
                Grid.SetRow(top, 0);
                Grid.SetRow(Panel, 1);
                root.Children.Add(top);
                root.Children.Add(Panel);

                Panel.Changed += () =>
                {
                    bool max = Panel.IsMaximised;
                    top.IsVisible = !max;
                    root.RowDefinitions[0].Height = max ? new GridLength(0) : GridLength.Star;
                    root.RowDefinitions[1].Height = max ? GridLength.Star : GridLength.Auto;
                };

                Window = new Window { Width = width, Height = height, Content = root };
                Window.Show();
                Settle();
            }

            public void Click(Button b)
            {
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
            }

            public void Dispose()
            {
                Window.Close();
                Settle();
            }
        }

        static void ResetMainDetail()
        {
            var r = Studio.Host.Registry;
            r.Write(DetailPanel.OpenKey, false, DetailPanel.RegistrySection);
            r.Write(DetailPanel.HeightKey, DetailPanel.DefaultHeight, DetailPanel.RegistrySection);
            r.Write(DetailPanel.DeviceKey, false, DetailPanel.RegistrySection);
            r.Write(DetailPanel.BothKey, false, DetailPanel.RegistrySection);
            r.Write(DetailPanel.DeviceHeightKey, DetailPanel.DefaultDeviceHeight, DetailPanel.RegistrySection);
        }

        // ------------------------------------------------------------------ 1 & 2: states and additive Show*

        [AvaloniaTest]
        public void ShowClipDeviceAudioAreAdditiveWhileOpenAndRestorePagesWhenClosed()
        {
            using var host = new PanelHost();
            var p = host.Panel;

            // Default: closed, Clip is remembered, at least one page is true.
            Assert.That(p.IsOpen, Is.False);
            Assert.That(p.ClipShown, Is.True);
            Assert.That(p.DeviceShown, Is.False);
            Assert.That(p.BothShown, Is.False);

            // ShowClip opens Clip only; ShowDevice while open keeps Clip on.
            p.ShowClip();
            Settle();
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown, Is.True);
            Assert.That(p.DeviceShown, Is.False);
            Assert.That(p.BothShown, Is.False);

            p.ShowDevice();
            Settle();
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown, Is.True);
            Assert.That(p.DeviceShown, Is.True);
            Assert.That(p.BothShown, Is.True);

            // Close with both on -> BothShown is false while closed, pages remembered.
            p.Close();
            Settle();
            Assert.That(p.IsOpen, Is.False);
            Assert.That(p.BothShown, Is.False);
            Assert.That(p.ClipShown && p.DeviceShown, Is.True);

            // The panel's own key brings both back.
            p.Toggle();
            Settle();
            Assert.That(p.BothShown, Is.True);

            // Closed, neither switch is lit: the page that is asked for opens alone.
            p.Close();
            p.ShowClip();
            Settle();
            Assert.That(p.ClipShown && !p.DeviceShown, Is.True);
            p.Close();
            p.ToggleDevice();
            Settle();
            Assert.That(p.DeviceShown && !p.ClipShown, Is.True);
            p.ShowClip();
            Settle();

            // Turn Clip off so only Device is on, then close.
            p.ToggleClip();
            Settle();
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown, Is.False);
            Assert.That(p.DeviceShown, Is.True);
            p.Close();
            Settle();

            p.ShowAudio();
            Settle();
            Assert.That(p.IsOpen && p.IsAudio, Is.True);
            Assert.That(p.DeviceShown, Is.False);
        }

        // ------------------------------------------------------------------ 3: ToggleClip / ToggleDevice & bar buttons

        [AvaloniaTest]
        public void ToggleButtonsControlEachPageIndependentlyAndCloseOnLastPageOff()
        {
            using var host = new PanelHost();
            var p = host.Panel;

            // Closed -> clicking Clip opens Clip only; Clip button is marked, Device is not.
            p.ToggleClip();      // as the switch on the window's bottom line does: the closed panel has no bar
            Settle();
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown, Is.True);
            Assert.That(p.DeviceShown, Is.False);
            Assert.That(p.ClipButton.FontWeight, Is.EqualTo(FontWeight.SemiBold));
            Assert.That(p.ClipButton.BorderBrush, Is.SameAs(StudioTokens.AccentBrush));
            Assert.That(p.DeviceButton.FontWeight, Is.EqualTo(FontWeight.Normal));
            Assert.That(p.DeviceButton.BorderBrush, Is.SameAs(Brushes.Transparent));

            // Clicking Device adds Device; both buttons are marked.
            host.Click(p.DeviceButton);
            Assert.That(p.BothShown, Is.True);
            Assert.That(p.ClipButton.FontWeight, Is.EqualTo(FontWeight.SemiBold));
            Assert.That(p.ClipButton.BorderBrush, Is.SameAs(StudioTokens.AccentBrush));
            Assert.That(p.DeviceButton.FontWeight, Is.EqualTo(FontWeight.SemiBold));
            Assert.That(p.DeviceButton.BorderBrush, Is.SameAs(StudioTokens.AccentBrush));

            // Clicking Clip turns Clip off; Device stays open and marked.
            host.Click(p.ClipButton);
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown, Is.False);
            Assert.That(p.DeviceShown, Is.True);
            Assert.That(p.ClipButton.FontWeight, Is.EqualTo(FontWeight.Normal));
            Assert.That(p.DeviceButton.FontWeight, Is.EqualTo(FontWeight.SemiBold));

            // Clicking Device turns off the last page -> panel closes and neither button is marked.
            host.Click(p.DeviceButton);
            Assert.That(p.IsOpen, Is.False);
            Assert.That(p.ClipButton.FontWeight, Is.EqualTo(FontWeight.Normal));
            Assert.That(p.DeviceButton.FontWeight, Is.EqualTo(FontWeight.Normal));

            // Symmetric path: Clip only -> ToggleClip closes panel.
            p.ShowClip();
            Settle();
            Assert.That(p.IsOpen, Is.True);
            Assert.That(p.ClipShown && !p.DeviceShown, Is.True);
            p.ToggleClip();
            Settle();
            Assert.That(p.IsOpen, Is.False);
        }

        // ------------------------------------------------------------------ 4: IsDevice/IsClip vs IsPianoRoll/IsAudio

        [AvaloniaTest]
        public void IsClipAndIsDeviceTrackLastChosenWhileIsPianoRollAndIsAudioTrackVisibility()
        {
            using var host = new PanelHost();
            var p = host.Panel;

            // Closed: neither editor is visible.
            Assert.That(p.IsPianoRoll, Is.False);
            Assert.That(p.IsAudio, Is.False);
            Assert.That(p.IsClip, Is.EqualTo(!p.IsDevice));

            // Show Clip (Piano Roll), then Show Device -> Device was chosen last, yet Piano Roll is still visible.
            p.ShowClip();
            p.ShowDevice();
            Settle();
            Assert.That(p.BothShown, Is.True);
            Assert.That(p.IsDevice, Is.True, "Device was chosen last");
            Assert.That(p.IsClip, Is.False, "IsClip == !IsDevice");
            Assert.That(p.IsPianoRoll, Is.True, "Piano Roll is still visible even though Device was chosen last");
            Assert.That(p.IsAudio, Is.False);

            // Switch to Audio, then call ShowDevice -> Device chosen last, yet Audio is still visible.
            p.ShowAudio();
            p.ShowDevice();
            Settle();
            Assert.That(p.BothShown, Is.True);
            Assert.That(p.IsDevice, Is.True);
            Assert.That(p.IsClip, Is.False);
            Assert.That(p.IsAudio, Is.True, "Audio is visible regardless of last-chosen page");
            Assert.That(p.IsPianoRoll, Is.False);

            // Turn off Device -> remaining page (Clip) becomes last chosen.
            p.ToggleDevice();
            Settle();
            Assert.That(p.IsClip, Is.True);
            Assert.That(p.IsDevice, Is.False);
            Assert.That(p.IsAudio, Is.True);

            // Turn Device back on, then turn Clip off -> remaining page (Device) becomes last chosen; editors hidden.
            p.ShowDevice();
            p.ToggleClip();
            Settle();
            Assert.That(p.IsDevice, Is.True);
            Assert.That(p.IsClip, Is.False);
            Assert.That(p.IsPianoRoll, Is.False);
            Assert.That(p.IsAudio, Is.False);
        }

        // ------------------------------------------------------------------ 5: Layout, divider, minimums, drag, double-click

        [AvaloniaTest]
        public void StackedLayoutDoesNotOverlapMeetsMinimumsAt1440x900AndDividerDragChangesOnlySplit()
        {
            using var host = new PanelHost(width: 1440, height: 900);
            var p = host.Panel;
            p.ShowClip();
            p.ShowDevice();
            Settle();

            // Divider metadata.
            Assert.That(p.Divider.IsVisible, Is.True);
            Assert.That(p.Divider.Bounds.Height, Is.EqualTo(DetailPanel.DividerHeight).Within(0.5));
            Assert.That(AutomationProperties.GetName(p.Divider), Is.EqualTo("Resize devices"));
            Assert.That(ToolTip.GetTip(p.Divider), Is.EqualTo("Drag to give the devices or the clip more room · double-click to reset"));

            // Clip is above divider, divider is above Device, no overlap, both strictly > minimums at 1440 x 900.
            var clipTop = host.ClipView.TranslatePoint(new Point(0, 0), host.Window)!.Value.Y;
            var clipBottom = clipTop + host.ClipView.Bounds.Height;
            var divTop = p.Divider.TranslatePoint(new Point(0, 0), host.Window)!.Value.Y;
            var divBottom = divTop + p.Divider.Bounds.Height;
            var devTop = host.DeviceView.TranslatePoint(new Point(0, 0), host.Window)!.Value.Y;

            Assert.That(clipBottom, Is.LessThanOrEqualTo(divTop + 0.5), "Clip sits above divider without overlap");
            Assert.That(divBottom, Is.LessThanOrEqualTo(devTop + 0.5), "Divider sits above Device without overlap");
            Assert.That(host.ClipView.Bounds.Height, Is.GreaterThan(DetailPanel.MinClipHeight), "Clip > MinClipHeight (140)");
            Assert.That(host.DeviceView.Bounds.Height, Is.GreaterThan(DetailPanel.MinDeviceHeight), "Device > MinDeviceHeight (120)");

            // Give extra panel room so we can drag divider freely up and down and confirm PanelHeight stays fixed.
            p.PanelHeight = 460;
            Settle();
            double panelHBefore = p.PanelHeight;
            double panelBoundsBefore = p.Bounds.Height;
            double devHBefore = host.DeviceView.Bounds.Height;
            double clipHBefore = host.ClipView.Bounds.Height;

            // Drag divider UP by 40 points -> Device grows by ~40, Clip shrinks by ~40, panel height unchanged.
            var start = p.Divider.TranslatePoint(new Point(200, 3), host.Window)!.Value;
            host.Window.MouseDown(start, MouseButton.Left);
            host.Window.MouseMove(start - new Vector(0, 40), RawInputModifiers.LeftMouseButton);
            host.Window.MouseUp(start - new Vector(0, 40), MouseButton.Left);
            Settle();

            Assert.That(p.PanelHeight, Is.EqualTo(panelHBefore).Within(0.5), "divider drag does not change PanelHeight");
            Assert.That(p.Bounds.Height, Is.EqualTo(panelBoundsBefore).Within(0.5), "divider drag does not change panel bounds");
            Assert.That(p.DeviceHeight, Is.EqualTo(devHBefore + 40).Within(4));
            Assert.That(host.DeviceView.Bounds.Height, Is.EqualTo(devHBefore + 40).Within(4));
            Assert.That(host.ClipView.Bounds.Height, Is.EqualTo(clipHBefore - 40).Within(4));

            // Double-click the divider -> resets DeviceHeight back to its default.
            var resetPt = p.Divider.TranslatePoint(new Point(200, 3), host.Window)!.Value;
            DoubleClick(host.Window, resetPt);
            Settle();
            Assert.That(p.DeviceHeight, Is.EqualTo(DetailPanel.DefaultDeviceHeight).Within(0.5));
            Assert.That(host.DeviceView.Bounds.Height, Is.EqualTo(DetailPanel.DefaultDeviceHeight).Within(1));
        }

        [AvaloniaTest]
        public void PanelGrowsToSumOfMinimumsPlusBarWhenSmallAndKeepsLargerSavedHeight()
        {
            // Small saved height (180) grows to at least BarHeight + MinClipHeight + MinDeviceHeight when both show.
            var smallReg = new MemoryRegistry();
            smallReg.Write(DetailPanel.HeightKey, 180.0, DetailPanel.RegistrySection);
            using (var host = new PanelHost(smallReg))
            {
                var p = host.Panel;
                p.ShowClip();
                Settle();
                Assert.That(p.Bounds.Height, Is.EqualTo(180).Within(1));

                p.ShowDevice();
                Settle();
                Assert.That(p.Bounds.Height, Is.GreaterThanOrEqualTo(DetailPanel.BarHeight + DetailPanel.MinClipHeight + DetailPanel.MinDeviceHeight));
                Assert.That(host.ClipView.Bounds.Height, Is.GreaterThanOrEqualTo(DetailPanel.MinClipHeight - 0.5));
                Assert.That(host.DeviceView.Bounds.Height, Is.GreaterThanOrEqualTo(DetailPanel.MinDeviceHeight - 0.5));
            }

            // Larger saved height (480) is preserved when both show.
            var largeReg = new MemoryRegistry();
            largeReg.Write(DetailPanel.HeightKey, 480.0, DetailPanel.RegistrySection);
            using (var host = new PanelHost(largeReg))
            {
                var p = host.Panel;
                p.ShowClip();
                p.ShowDevice();
                Settle();
                Assert.That(p.PanelHeight, Is.EqualTo(480).Within(0.5));
                Assert.That(p.Bounds.Height, Is.EqualTo(480).Within(1));
            }
        }

        // ------------------------------------------------------------------ 6: Persistence & backward compatibility

        [AvaloniaTest]
        public void ChoiceAndDeviceHeightSurviveNewDetailPanelAndOldSettingsWithoutDetailBothStillWork()
        {
            // Old settings file without DetailBoth -> Device=false opens Clip only; Device=true opens Device only.
            var oldClip = new MemoryRegistry();
            oldClip.Write(DetailPanel.OpenKey, true, DetailPanel.RegistrySection);
            oldClip.Write(DetailPanel.DeviceKey, false, DetailPanel.RegistrySection);
            using (var host = new PanelHost(oldClip))
            {
                Assert.That(host.Panel.IsOpen, Is.True);
                Assert.That(host.Panel.ClipShown, Is.True);
                Assert.That(host.Panel.DeviceShown, Is.False);
                Assert.That(host.Panel.BothShown, Is.False);
            }

            var oldDevice = new MemoryRegistry();
            oldDevice.Write(DetailPanel.OpenKey, true, DetailPanel.RegistrySection);
            oldDevice.Write(DetailPanel.DeviceKey, true, DetailPanel.RegistrySection);
            using (var host = new PanelHost(oldDevice))
            {
                Assert.That(host.Panel.IsOpen, Is.True);
                Assert.That(host.Panel.ClipShown, Is.False);
                Assert.That(host.Panel.DeviceShown, Is.True);
                Assert.That(host.Panel.BothShown, Is.False);
            }

            // Choice (both shown + last chosen = Clip) and custom DeviceHeight survive a new DetailPanel on the same registry.
            var reg = new MemoryRegistry();
            using (var first = new PanelHost(reg))
            {
                first.Panel.PanelHeight = 460;
                first.Panel.ShowDevice();
                first.Panel.ShowClip();
                first.Panel.DeviceHeight = 235;
                Settle();
                Assert.That(reg.Read(DetailPanel.BothKey, false, DetailPanel.RegistrySection), Is.True);
                Assert.That(reg.Read(DetailPanel.DeviceKey, true, DetailPanel.RegistrySection), Is.False);
                Assert.That(reg.Read(DetailPanel.DeviceHeightKey, 0.0, DetailPanel.RegistrySection), Is.EqualTo(235).Within(0.5));
            }

            using (var second = new PanelHost(reg))
            {
                Assert.That(second.Panel.IsOpen, Is.True);
                Assert.That(second.Panel.BothShown, Is.True);
                Assert.That(second.Panel.IsClip, Is.True);
                Assert.That(second.Panel.DeviceHeight, Is.EqualTo(235).Within(0.5));
                Assert.That(second.DeviceView.Bounds.Height, Is.EqualTo(235).Within(1));
            }
        }

        // ------------------------------------------------------------------ 7: Maximize and restore

        [AvaloniaTest]
        public void MaximizeFillsWindowWithBothShownAndRestoreReturnsToDockedHeight()
        {
            using var host = new PanelHost(width: 1440, height: 900);
            var p = host.Panel;
            p.ShowClip();
            p.ShowDevice();
            Settle();
            double dockedHeight = p.Bounds.Height;

            p.ToggleMaximised();
            Settle();
            Assert.That(p.IsMaximised, Is.True);
            Assert.That(p.BothShown, Is.True);
            Assert.That(p.Bounds.Height, Is.GreaterThan(800), "maximized panel fills the 900-high window");
            Assert.That(host.ClipView.IsVisible && host.DeviceView.IsVisible, Is.True);
            Assert.That(host.ClipView.Bounds.Height, Is.GreaterThan(500));
            Assert.That(host.DeviceView.Bounds.Height, Is.EqualTo(DetailPanel.DefaultDeviceHeight).Within(1));

            p.Restore();
            Settle();
            Assert.That(p.IsMaximised, Is.False);
            Assert.That(p.BothShown, Is.True);
            Assert.That(p.Bounds.Height, Is.EqualTo(dockedHeight).Within(1));
        }

        // ------------------------------------------------------------------ 8: Tree mounting (MountedSecondaryPages)

        [AvaloniaTest]
        public void UnshownPagesAreRemovedFromVisualTree()
        {
            using var host = new PanelHost();
            var p = host.Panel;

            Assert.That(p.MountedSecondaryPages, Is.EqualTo(0));
            Assert.That(host.DeviceView.Parent, Is.Null);
            Assert.That(host.AudioView.Parent, Is.Null);

            p.ShowClip();
            Settle();
            Assert.That(p.MountedSecondaryPages, Is.EqualTo(0));
            Assert.That(host.DeviceView.Parent, Is.Null);

            p.ShowDevice();
            Settle();
            Assert.That(p.MountedSecondaryPages, Is.EqualTo(1));
            Assert.That(host.DeviceView.Parent, Is.Not.Null);
            Assert.That(host.AudioView.Parent, Is.Null);

            p.ShowAudio();
            Settle();
            Assert.That(p.MountedSecondaryPages, Is.EqualTo(2));
            Assert.That(host.DeviceView.Parent, Is.Not.Null);
            Assert.That(host.AudioView.Parent, Is.Not.Null);

            p.ToggleDevice();
            Settle();
            Assert.That(p.MountedSecondaryPages, Is.EqualTo(1));
            Assert.That(host.DeviceView.Parent, Is.Null);
            Assert.That(host.AudioView.Parent, Is.Not.Null);

            p.ToggleClip();
            Settle();
            Assert.That(p.IsOpen, Is.False);
            Assert.That(p.MountedSecondaryPages, Is.EqualTo(0));
            Assert.That(host.DeviceView.Parent, Is.Null);
            Assert.That(host.AudioView.Parent, Is.Null);
        }

        // ------------------------------------------------------------------ MainWindow menu ticks reflect both shown

        [AvaloniaTest]
        public void MainWindowMenuTicksReflectBothClipAndDeviceWhenBothAreShown()
        {
            using var restore = Studio.AfterTest(ResetMainDetail);
            ResetMainDetail();
            using var song = new SessionRig("Lead");
            var w = new MainWindow(Studio.Host) { Width = 1440, Height = 900 };
            w.Show();
            try
            {
                w.Detail.ShowClip();
                w.Detail.ShowDevice();
                Settle();

                var viewItems = AppMenu.Find(w.MenuModel(mac: false), "View").Items().ToList();
                var topClip = viewItems.Single(e => e.Text == "Clip");
                var detailItems = viewItems.Single(e => e.Text == "Detail").Items().ToList();
                var detailClip = detailItems.Single(e => e.Text == "Clip");
                var detailDevice = detailItems.Single(e => e.Text == "Device");

                Assert.That(topClip.IsChecked(), Is.True, "View > Clip ticked when both shown");
                Assert.That(detailClip.IsChecked(), Is.True, "View > Detail > Clip ticked when both shown");
                Assert.That(detailDevice.IsChecked(), Is.True, "View > Detail > Device ticked when both shown");

                w.Detail.ToggleClip();
                Settle();
                Assert.That(topClip.IsChecked(), Is.False);
                Assert.That(detailClip.IsChecked(), Is.False);
                Assert.That(detailDevice.IsChecked(), Is.True);
            }
            finally
            {
                w.Close();
                Settle();
            }
        }
    }
}
