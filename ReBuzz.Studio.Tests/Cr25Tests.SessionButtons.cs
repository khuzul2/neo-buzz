// Fork (CR25, #329, UI-16): the Session toolbar's buttons are buttons: Tab reaches Stop all, Space and Enter press it, a screen reader finds a button.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.SessionRig;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class Cr25Tests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        // ------------------------------------------------------------------ UI-16: the toolbar's buttons

        [AvaloniaTest]
        public void TabReachesStopAllAndSpaceAndEnterPressIt()
        {
            using var rig = new SessionRig("Drums");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            Quiet(window);
            window.Show();
            try
            {
                var tab = window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Session");
                window.Tabs.SelectedItem = tab;
                rig.Settle();
                var view = (SessionView)tab.Content;
                window.UpdateLayout();
                var stopAll = view.StopAllCell;
                Assert.That(stopAll, Is.InstanceOf<Button>(), "a button, not a border with a handler");

                var peer = ControlAutomationPeer.CreatePeerForElement(stopAll);
                Assert.That(peer.GetAutomationControlType(), Is.EqualTo(AutomationControlType.Button), "a screen reader finds a button");
                Assert.That(peer.GetName(), Is.Not.Empty, "named");
                foreach (var b in new[] { view.BackButton, view.SettingsButton, view.AddSceneButton, view.AddTrackButton })
                    Assert.That(ControlAutomationPeer.CreatePeerForElement(b).GetAutomationControlType(), Is.EqualTo(AutomationControlType.Button));
                Assert.That(ControlAutomationPeer.CreatePeerForElement(view.BackButton).GetName(), Is.EqualTo("To Arrangement"), "a glyph button says what it does");

                // Tab from the view reaches Stop all.
                void Launch()
                {
                    rig.Click(view.SlotAt(0, 0).LaunchArea);
                    rig.RunTicks(Bar);
                    Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(0)), Is.Not.Null, "the clip plays");
                }
                Launch();
                view.Focus();
                int tabs = 0;
                while (!stopAll.IsFocused && tabs++ < 12) rig.Key(PhysicalKey.Tab, RawInputModifiers.None, window);
                Assert.That(stopAll.IsFocused, Is.True, "Tab reaches Stop all");
                Console.WriteLine($"CR25 gate: Stop all took the focus after {tabs} Tab presses");
                Assert.That(tabs, Is.LessThanOrEqualTo(8), "after the scene head, + Track and + Scene (#371: the bar that had it first is gone)");

                // Space presses it (and is not the transport's: the song keeps its state).
                bool requested = rig.Core.PlayRequested;
                rig.Key(PhysicalKey.Space, RawInputModifiers.None, window);
                rig.RunTicks(Bar);
                Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(0)), Is.Null, "Space on Stop all stops every clip");
                Assert.That(rig.Core.PlayRequested, Is.EqualTo(requested), "and does not also play or stop the song");
                Assert.That(stopAll.IsFocused, Is.True, "the keyboard stays on the button");

                // Enter presses it too, and does not launch the selected slot.
                Launch();
                rig.Click(view.SlotAt(0, 0), fx: 0.6);                     // the slot is selected: Enter would launch it
                stopAll.Focus(NavigationMethod.Tab);
                rig.Settle();
                rig.Key(PhysicalKey.Enter, RawInputModifiers.None, window);
                rig.RunTicks(Bar);
                Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(0)), Is.Null, "Enter on Stop all stops every clip");

                // A click still presses it (on the press, as before), and leaves the keyboard where it was.
                Launch();
                view.Focus();
                rig.Click(stopAll);
                rig.RunTicks(Bar);
                Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(0)), Is.Null, "a click stops every clip");
                Assert.That(stopAll.IsFocused, Is.False, "a click leaves the keyboard on the view");
            }
            finally
            {
                rig.Core.Playing = false;
                window.Close();
            }
        }
    }
}
