// Fork (docs/specs/ux-overhaul.md P3a, decisions 31-34): the detail panel under the main view. Its one page today is the Tracker
// (the clip editor); the piano roll, Device and Mixer come in later steps. A 28 pt bar when closed and a panel of a height
// the user drags when open (both remembered in the settings); the Tracker button maximises it over the whole window.

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Detail
{
    internal sealed class DetailPanel : Border
    {
        public const string TrackerTab = "Tracker";
        public const string RollTab = "Piano Roll";      // UX44 (A-070): one spelling, the menu's
        public const string DeviceTab = "Device";
        public const string AudioTab = "Audio";
        public const string MixerTab = "Mixer";

        internal const string RegistrySection = "Studio";
        internal const string OpenKey = "DetailOpen";
        internal const string HeightKey = "DetailHeight";
        internal const string RollKey = "DetailPianoRoll";       // the Piano roll page is the one shown (P3b)
        internal const string DeviceKey = "DetailDevice";        // the Device page is the one shown (P3e)
        internal const string AudioKey = "DetailAudio";          // the Audio page is the one shown (NA3)
        internal const string MixerKey = "DetailMixer";          // the Mixer page is the one shown (MX1)

        public const double DefaultHeight = 340;
        public const double MinPanelHeight = 120;
        public const double MaxPanelHeight = 1200;
        public const double BarHeight = 28;

        readonly IRegistryEx registry;
        readonly Avalonia.Controls.Control page;
        readonly Border grip, gripPill;
        readonly Avalonia.Controls.Control device;
        readonly Avalonia.Controls.Control audio;
        readonly Mixer.MixerView mixer;
        readonly Button trackerButton, rollButton, deviceButton, audioButton, mixerButton, clipPropsButton, maximiseButton, collapseButton, floatButton;
        readonly Border clipPropsBorder;
        readonly DockPanel bodyDock;
        readonly Panel content;
        Session.SessionView.ClipPanel clipPanel;
        bool open, maximised, rollPage, devicePage, audioPage, mixerPage, sessionClipContext, clipPropsCollapsed, gripDragging;
        double height;

        public DetailPanel(IRegistryEx registry, Avalonia.Controls.Control tracker, Avalonia.Controls.Control deviceView = null, Avalonia.Controls.Control audioView = null, Mixer.MixerView mixerView = null)
        {
            this.registry = registry;
            page = tracker;
            device = deviceView;
            audio = audioView;
            mixer = mixerView;
            open = Read(OpenKey, false);
            height = Math.Clamp(Read(HeightKey, DefaultHeight), MinPanelHeight, MaxPanelHeight);
            rollPage = Read(RollKey, false);
            devicePage = device != null && Read(DeviceKey, false);
            audioPage = audio != null && !devicePage && Read(AudioKey, false);
            mixerPage = mixer != null && !devicePage && !audioPage && Read(MixerKey, false);

            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 1, 0, 0);
            ClipToBounds = true;
            AutomationProperties.SetName(this, "Detail");

            trackerButton = StudioButtons.KeepFocus(new Button { Content = TrackerTab, BorderThickness = new Thickness(1) });
            AutomationProperties.SetName(trackerButton, TrackerTab);
            ToolTip.SetTip(trackerButton, Shell.Commands.StudioKeymap.Tip("view.pattern"));
            trackerButton.Click += (s, e) => Choose(false);

            // Fork (ux-overhaul.md P3b): Tracker | Piano roll, two views of the one clip the page's choosers name.
            rollButton = StudioButtons.KeepFocus(new Button { Content = RollTab, BorderThickness = new Thickness(1) });
            AutomationProperties.SetName(rollButton, RollTab);
            ToolTip.SetTip(rollButton, Shell.Commands.StudioKeymap.Tip("view.pianoroll"));
            rollButton.Click += (s, e) => Choose(true);

            // Fork (ux-overhaul.md P3e): Tracker | Piano roll | Device; the Device page follows the selected machine.
            deviceButton = StudioButtons.KeepFocus(new Button { Content = DeviceTab, BorderThickness = new Thickness(1), IsVisible = device != null });
            AutomationProperties.SetName(deviceButton, DeviceTab);
            ToolTip.SetTip(deviceButton, Shell.Commands.StudioKeymap.Tip("view.device"));
            deviceButton.Click += (s, e) => ChooseDevice();

            // Fork (neo-audio.md NA3): the Audio page, the clip panel of an audio clip selected in the Session or the Arrangement.
            audioButton = StudioButtons.KeepFocus(new Button { Content = AudioTab, BorderThickness = new Thickness(1), IsVisible = audio != null });
            AutomationProperties.SetName(audioButton, AudioTab);
            ToolTip.SetTip(audioButton, "The selected audio clip: warp, tempo, pitch, gain, fades, loop and the warp markers");
            audioButton.Click += (s, e) => ChooseAudio();

            // Fork (ux-overhaul.md §11, MX1): the Mixer page: the one mixer, Compact in the panel and Full when the panel is maximised.
            mixerButton = StudioButtons.KeepFocus(new Button { Content = MixerTab, BorderThickness = new Thickness(1), IsVisible = mixer != null });
            AutomationProperties.SetName(mixerButton, MixerTab);
            ToolTip.SetTip(mixerButton, Shell.Commands.StudioKeymap.Tip("view.detailmixer"));
            mixerButton.Click += (s, e) => ChooseMixer();

            clipPropsButton = StudioButtons.KeepFocus(new Button { Content = "Launch", BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, IsVisible = false });
            AutomationProperties.SetName(clipPropsButton, "Toggle Session Clip Properties");
            ToolTip.SetTip(clipPropsButton, "Show or hide the Session clip Launch, Region, Follow Action, and Scene properties pane");
            clipPropsButton.Click += (s, e) => { IsClipPropertiesCollapsed = !IsClipPropertiesCollapsed; };

            maximiseButton = Glyph("⤢", Shell.Commands.StudioKeymap.Tip(Shell.Commands.StudioKeymap.MaximizeId), "Maximize Tracker", ToggleMaximised);
            collapseButton = Glyph("⌄", "Hide the detail (" + Shell.Commands.StudioKeymap.Get("view.detail").KeyLabel() + ")", "Hide detail", Toggle);
            // UX45: the piano roll can float in a window of its own (the one roll, not a second one); its button shows on that page only.
            floatButton = StudioButtons.KeepFocus(new Button { Content = "Float", BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, IsVisible = false });
            AutomationProperties.SetName(floatButton, "Float Piano Roll");
            ToolTip.SetTip(floatButton, "Open this piano roll in a window of its own");
            floatButton.Click += (s, e) => FloatRoll();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { clipPropsButton, floatButton, maximiseButton, collapseButton } };
            var bar = new DockPanel { Height = BarHeight, Margin = new Thickness(8, 0, 6, 0), LastChildFill = true, Background = Brushes.Transparent };
            bar.PointerPressed += (s, e) =>
            {
                if (e.ClickCount == 2 && e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed && ReferenceEquals(e.Source, bar))
                {
                    Toggle();
                    e.Handled = true;
                }
            };
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            var tabsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { trackerButton, rollButton, deviceButton, audioButton, mixerButton } };
            bar.Children.Add(tabsRow);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(tabsRow, 0);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(buttons, 1);
            DockPanel.SetDock(bar, Dock.Top);

            // Session Clip Properties pane (~230 px, collapsible), docked left beside Piano Roll / Tracker / Audio when editing a Session clip or scene.
            clipPropsBorder = new Border
            {
                Width = Session.SessionView.ClipPanel.DetailWidth,
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                IsVisible = false,
            };
            AutomationProperties.SetName(clipPropsBorder, "Session Clip Properties");
            DockPanel.SetDock(clipPropsBorder, Dock.Left);

            content = new Panel { Children = { page } };
            bodyDock = new DockPanel { LastChildFill = true };
            bodyDock.Children.Add(clipPropsBorder);
            bodyDock.Children.Add(content);

            var frame = new DockPanel { LastChildFill = true };
            frame.Children.Add(bar);
            frame.Children.Add(bodyDock);

            gripPill = new Border
            {
                Width = 36, Height = 3, CornerRadius = new CornerRadius(1.5),
                Background = StudioTokens.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            grip = new Border
            {
                Height = 7,
                Background = Brushes.Transparent,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
                VerticalAlignment = VerticalAlignment.Top,
                Child = gripPill,
            };
            ToolTip.SetTip(grip, "Drag up or down to resize the bottom panel · double-click to collapse");
            AutomationProperties.SetName(grip, "Resize detail");
            grip.PointerEntered += (s, e) => UpdateGripVisual(hover: true);
            grip.PointerExited += (s, e) => UpdateGripVisual(hover: false);
            grip.PointerPressed += GripPressed;
            grip.PointerMoved += GripMoved;
            grip.PointerReleased += GripReleased;
            Child = new Grid { Children = { frame, grip } };
            if (page is ClipPage pp) pp.SetRollMode(rollPage);
            Apply();
        }

        /// <summary>Mounts the Session Clip Properties pane beside the clip editor in the Detail panel.</summary>
        internal void SetClipProperties(Session.SessionView.ClipPanel panel)
        {
            if (ReferenceEquals(clipPanel, panel)) return;
            clipPanel = panel;
            if (panel != null) panel.UseInDetail();
            clipPropsBorder.Child = panel;
            Apply();
        }

        /// <summary>True when a Session clip or scene is active (shows Launch/Region/Follow Action/Scene pane); false hides it so Arrangement clips get 100% width.</summary>
        internal void SetSessionClipContext(bool active)
        {
            if (sessionClipContext == active) return;
            sessionClipContext = active;
            Apply();
        }

        internal bool IsSessionClipContext => sessionClipContext;
        internal Session.SessionView.ClipPanel ClipProperties => clipPanel;
        internal Button ClipPropertiesButton => clipPropsButton;
        internal bool IsClipPropertiesVisible => clipPropsBorder.IsVisible;

        internal bool IsClipPropertiesCollapsed
        {
            get => clipPropsCollapsed;
            set
            {
                if (clipPropsCollapsed == value) return;
                clipPropsCollapsed = value;
                Apply();
            }
        }

        /// <summary>Number of secondary pages (Device, Audio, Mixer) currently mounted in the visual tree (0 when closed or on Tracker/Roll, 1 otherwise).</summary>
        internal int MountedSecondaryPages =>
            (device != null && content.Children.Contains(device) ? 1 : 0)
            + (audio != null && content.Children.Contains(audio) ? 1 : 0)
            + (mixer != null && content.Children.Contains(mixer) ? 1 : 0);

        /// <summary>A page's button: shows that page; clicking the page that is shown hides the panel.</summary>
        void Choose(bool roll)
        {
            if (open && !devicePage && !audioPage && !mixerPage && rollPage == roll) Close();
            else ShowPage(roll, maximised);
        }

        void ChooseMixer()
        {
            if (open && mixerPage) Close();
            else ShowMixer(maximised);
        }

        /// <summary>Opens the panel on the Mixer page: Compact docked, Full when maximised.</summary>
        public void ShowMixer(bool maximise = false)
        {
            if (mixer == null) return;
            SetMixerPage(true);
            Set(true, maximise);
        }

        void SetMixerPage(bool on)
        {
            if (mixerPage == on || on && mixer == null) return;
            mixerPage = on;
            if (on) { if (devicePage) { devicePage = false; Write(DeviceKey, false); } if (audioPage) { audioPage = false; Write(AudioKey, false); } }
            Write(MixerKey, on);
            Apply();
        }

        /// <summary>Whether the Mixer page is the one shown.</summary>
        public bool IsMixer => mixerPage;

        public Mixer.MixerView MixerPage => mixer;

        internal Button MixerButton => mixerButton;

        void ChooseAudio()
        {
            if (open && audioPage) Close();
            else ShowAudio(maximised);
        }

        /// <summary>Opens the panel on the Audio page (the selected audio clip), docked or maximised.</summary>
        public void ShowAudio(bool maximise = false)
        {
            if (audio == null) return;
            SetAudioPage(true);
            Set(true, maximise);
        }

        void SetAudioPage(bool on)
        {
            if (audioPage == on || on && audio == null) return;
            audioPage = on;
            if (on && devicePage) { devicePage = false; Write(DeviceKey, false); }
            if (on && mixerPage) { mixerPage = false; Write(MixerKey, false); }
            Write(AudioKey, on);
            Apply();
        }

        /// <summary>Back to the Tracker or the piano roll, whichever was shown before the Audio page.</summary>
        public void LeaveAudio() => SetAudioPage(false);

        /// <summary>Whether the Audio page is the one shown.</summary>
        public bool IsAudio => audioPage;

        public Avalonia.Controls.Control AudioPage => audio;

        internal Button AudioButton => audioButton;

        void ChooseDevice()
        {
            if (open && devicePage) Close();
            else ShowDevice(maximised);
        }

        /// <summary>Opens the panel on the Device page (the selected machine's parameters), docked or maximised.</summary>
        public void ShowDevice(bool maximise = false)
        {
            if (device == null) return;
            SetDevice(true);
            Set(true, maximise);
        }

        void SetDevice(bool on)
        {
            if (devicePage == on || on && device == null) return;
            devicePage = on;
            if (on && audioPage) { audioPage = false; Write(AudioKey, false); }
            if (on && mixerPage) { mixerPage = false; Write(MixerKey, false); }
            Write(DeviceKey, on);
            Apply();
        }

        /// <summary>Whether the Device page is the one shown.</summary>
        public bool IsDevice => devicePage;

        public Avalonia.Controls.Control DevicePage => device;

        internal Button DeviceButton => deviceButton;

        /// <summary>Opens the panel on the Tracker (false) or the piano roll (true), docked or maximised.</summary>
        public void ShowPage(bool roll, bool maximise)
        {
            SetPage(roll);
            Set(true, maximise);
        }

        /// <summary>Which page is shown: the piano roll (true) or the Tracker. Remembered.</summary>
        public void SetPage(bool roll)
        {
            SetDevice(false);
            SetAudioPage(false);
            SetMixerPage(false);
            if (rollPage == roll) return;
            rollPage = roll;
            Write(RollKey, roll);
            if (page is ClipPage pp) pp.SetRollMode(roll);
            Apply();
        }

        public bool IsPianoRoll => rollPage && !devicePage && !audioPage && !mixerPage;

        /// <summary>The roll of the clip the page shows, in a window of its own (UX45); null when there is no clip.</summary>
        public FloatingRoll FloatRoll() => page is ClipPage { Clip: not null } cp ? cp.Roll.Float(TopLevel.GetTopLevel(this) as Window) : null;

        internal Button FloatButton => floatButton;

        /// <summary>The layout around it changed (shown, hidden, maximised, sized): the window rearranges its rows.</summary>
        public event Action Changed;

        public bool IsOpen => open;

        public bool IsMaximised => open && maximised;

        public Avalonia.Controls.Control Page => page;

        /// <summary>The height when open and docked; remembered.</summary>
        public double PanelHeight
        {
            get => height;
            set
            {
                value = Math.Clamp(value, MinPanelHeight, MaxPanelHeight);
                if (value == height) return;
                height = value;
                Write(HeightKey, height);
                Apply();
            }
        }

        internal Button TrackerButton => trackerButton;
        internal Button RollButton => rollButton;
        internal Button MaximiseButton => maximiseButton;
        internal Button CollapseButton => collapseButton;
        internal Avalonia.Controls.Control Grip => grip;

        public void Open() => Set(true, maximised);

        public void Close() => Set(false, false);

        public void Toggle() { if (open) Close(); else Open(); }

        /// <summary>Open, over the whole window or docked.</summary>
        public void Show(bool maximise) => Set(true, maximise);

        /// <summary>Maximised, or back to what it was before: docked if it was open, a bar if it was closed.</summary>
        public void ToggleMaximised()
        {
            if (open && maximised) Restore();
            else Show(true);
        }

        /// <summary>Out of the maximised state, back to the bar or the panel it came from; nothing if it isn't maximised.</summary>
        public void Restore()
        {
            if (open && maximised) Set(openBeforeMaximise, false);
        }

        bool openBeforeMaximise;

        void Set(bool newOpen, bool newMaximised)
        {
            if (open == newOpen && maximised == newMaximised) return;
            if (newOpen && newMaximised && !maximised) openBeforeMaximise = open;
            bool openChanged = open != newOpen;
            open = newOpen;
            maximised = newOpen && newMaximised;
            if (openChanged) Write(OpenKey, open);
            Apply();
        }

        void Mount(Avalonia.Controls.Control child, bool show)
        {
            if (child == null) return;
            bool mounted = content.Children.Contains(child);
            if (show)
            {
                child.IsVisible = true;
                if (!mounted) content.Children.Add(child);
            }
            else
            {
                child.IsVisible = false;
                if (mounted) content.Children.Remove(child);
            }
        }

        void Apply()
        {
            bool showClipEditor = open && !devicePage && !audioPage && !mixerPage;
            bool showDevice = open && devicePage && device != null;
            bool showAudio = open && audioPage && audio != null;
            bool showMixer = open && mixerPage && mixer != null;
            bool allowSessionClipProps = open && clipPanel != null && sessionClipContext && (showClipEditor || showAudio);

            bodyDock.IsVisible = open;
            content.IsVisible = open;
            page.IsVisible = showClipEditor;
            if (page is ClipPage cp) cp.SetPanelActive(showClipEditor);
            Mount(device, showDevice);
            Mount(audio, showAudio);
            if (mixer != null)
            {
                mixer.IsShown = showMixer;
                // The one mixer, Full where there is room for it (the panel maximised), else Compact.
                mixer.Density = maximised ? Mixer.MixerDensity.Full : Mixer.MixerDensity.Compact;
                Mount(mixer, showMixer);
            }
            clipPropsBorder.IsVisible = allowSessionClipProps && !clipPropsCollapsed;
            clipPropsButton.IsVisible = allowSessionClipProps;
            Mark(clipPropsButton, allowSessionClipProps && !clipPropsCollapsed);

            grip.IsVisible = open && !maximised;
            Height = !open ? BarHeight : maximised ? double.NaN : height;
            maximiseButton.Content = maximised ? "⤡" : "⤢";
            ToolTip.SetTip(maximiseButton, maximised ? "Back to the panel (" + Shell.Commands.StudioKeymap.Get(Shell.Commands.StudioKeymap.MaximizeId).KeyLabel() + ")" : Shell.Commands.StudioKeymap.Tip(Shell.Commands.StudioKeymap.MaximizeId));
            string what = mixerPage ? "Mixer" : audioPage ? "Audio" : devicePage ? "Device" : rollPage ? RollTab : "Tracker";
            AutomationProperties.SetName(maximiseButton, maximised ? "Restore " + what : "Maximize " + what);
            string detailKey = Shell.Commands.StudioKeymap.Get("view.detail").KeyLabel();
            collapseButton.Content = open ? "⌄" : "⌃";
            AutomationProperties.SetName(collapseButton, open ? "Hide detail" : "Show detail");
            ToolTip.SetTip(collapseButton, (open ? "Hide the detail (" : "Show the detail (") + detailKey + ")");
            floatButton.IsVisible = showClipEditor && rollPage;
            Mark(floatButton, false);
            Mark(trackerButton, showClipEditor && !rollPage);
            Mark(rollButton, showClipEditor && rollPage);
            Mark(deviceButton, showDevice);
            Mark(audioButton, showAudio);
            Mark(mixerButton, showMixer);
            Changed?.Invoke();
        }

        T Read<T>(string key, T def)
        {
            try { return registry == null ? def : registry.Read(key, def, RegistrySection); }
            catch { return def; }
        }

        void Write<T>(string key, T value)
        {
            try { registry?.Write(key, value, RegistrySection); }
            catch { /* a setting that can't be saved is not worth a failed click */ }
        }

        // ------------------------------------------------------------------ resizing

        double gripStartHeight, gripStartY;

        void UpdateGripVisual(bool hover)
        {
            bool active = hover || gripDragging;
            grip.BorderBrush = active ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            gripPill.Background = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
        }

        void GripPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                Toggle();
                e.Handled = true;
                return;
            }
            if (Parent is not Visual parent) return;
            gripDragging = true;
            gripStartHeight = height;
            gripStartY = e.GetPosition(parent).Y;
            e.Pointer.Capture(grip);
            UpdateGripVisual(hover: true);
            e.Handled = true;
        }

        void GripMoved(object sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip) || Parent is not Visual parent) return;
            PanelHeight = gripStartHeight + (gripStartY - e.GetPosition(parent).Y);
        }

        void GripReleased(object sender, PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip)) return;
            gripDragging = false;
            e.Pointer.Capture(null);
            UpdateGripVisual(hover: grip.IsPointerOver);
            e.Handled = true;
        }

        static void Mark(Button b, bool on)
        {
            b.Background = on ? StudioTokens.SelectionFillBrush : Brushes.Transparent;
            b.BorderBrush = on ? StudioTokens.AccentBrush : Brushes.Transparent;
            b.Foreground = on ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
        }

        static Button Glyph(string glyph, string tip, string name, Action run)
        {
            var b = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = glyph, VerticalAlignment = VerticalAlignment.Center }, name, tip));
            b.Click += (s, e) => run();
            return b;
        }
    }
}
