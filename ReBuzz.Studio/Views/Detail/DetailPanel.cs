// Fork (UX pass 2, Options 5A & 7A): the unified bottom Detail panel.
// Strictly two tabs: "Clip" (auto-switching between Piano Roll for note clips and Audio editor
// for audio clips) and "Device" (the selected machine's controls). No Tracker tab, no Mixer tab
// (Session owns its inline mixer; Full Mixer opens in MixerWindow).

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
        public const string ClipTab = "Clip";
        public const string DeviceTab = "Device";

        internal const string RegistrySection = "Studio";
        internal const string OpenKey = "DetailOpen";
        internal const string HeightKey = "DetailHeight";
        internal const string DeviceKey = "DetailDevice";

        public const double DefaultHeight = 370;
        public const double MinPanelHeight = 120;
        public const double MaxPanelHeight = 1200;
        public const double BarHeight = 30;

        readonly IRegistryEx registry;
        readonly Avalonia.Controls.Control page;
        readonly Border grip, gripPill;
        readonly Avalonia.Controls.Control device;
        readonly Avalonia.Controls.Control audio;
        readonly Button clipButton, deviceButton, clipPropsButton, maximiseButton, collapseButton, floatButton;
        readonly Border clipPropsBorder;
        readonly DockPanel bodyDock;
        readonly Panel content;
        Session.SessionView.ClipPanel clipPanel;
        bool open, maximised, devicePage, audioMode, sessionClipContext, clipPropsCollapsed, gripDragging;
        double height;

        public DetailPanel(IRegistryEx registry, Avalonia.Controls.Control clipView, Avalonia.Controls.Control deviceView = null, Avalonia.Controls.Control audioView = null)
        {
            this.registry = registry;
            page = clipView;
            device = deviceView;
            audio = audioView;
            open = Read(OpenKey, false);
            height = Math.Clamp(Read(HeightKey, DefaultHeight), MinPanelHeight, MaxPanelHeight);
            devicePage = device != null && Read(DeviceKey, false);

            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 1, 0, 0);
            ClipToBounds = true;
            AutomationProperties.SetName(this, "Detail");

            clipButton = StudioButtons.KeepFocus(TabButton(ClipTab));
            AutomationProperties.SetName(clipButton, ClipTab);
            ToolTip.SetTip(clipButton, Shell.Commands.StudioKeymap.Tip("view.clip"));
            clipButton.Click += (s, e) => ChooseClip();

            deviceButton = StudioButtons.KeepFocus(TabButton(DeviceTab));
            deviceButton.IsVisible = device != null;
            AutomationProperties.SetName(deviceButton, DeviceTab);
            ToolTip.SetTip(deviceButton, Shell.Commands.StudioKeymap.Tip("view.device"));
            deviceButton.Click += (s, e) => ChooseDevice();

            clipPropsButton = StudioButtons.KeepFocus(new Button { Content = "Launch", BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, IsVisible = false });
            AutomationProperties.SetName(clipPropsButton, "Toggle Session Clip Properties");
            ToolTip.SetTip(clipPropsButton, "Show or hide the Session clip Launch, Region, Follow Action, and Scene properties pane");
            clipPropsButton.Click += (s, e) => { IsClipPropertiesCollapsed = !IsClipPropertiesCollapsed; };

            maximiseButton = Glyph("⤢", Shell.Commands.StudioKeymap.Tip(Shell.Commands.StudioKeymap.MaximizeId), "Maximize Detail Panel", ToggleMaximised);
            collapseButton = Glyph("⌄", "Hide the detail (" + Shell.Commands.StudioKeymap.Get("view.detail").KeyLabel() + ")", "Hide detail", Toggle);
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
            var tabsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Stretch, Children = { clipButton, deviceButton } };
            bar.Children.Add(tabsRow);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(tabsRow, 0);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(buttons, 1);
            var barBorder = new Border
            {
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = bar,
            };
            DockPanel.SetDock(barBorder, Dock.Top);

            // Session Clip Properties pane (~230 px, collapsible), docked left beside the Clip editor in Session context.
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
            frame.Children.Add(barBorder);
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
            if (page is ClipPage initCp) initCp.Roll.HeightNeeded += EnsureRoomForRoll;
            Apply();
        }

        void EnsureRoomForRoll()
        {
            if (!open || maximised || devicePage || audioMode) return;
            if (page is not ClipPage cp) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!open || maximised || devicePage || audioMode) return;
                double headerH = BarHeight + 34; // Detail bar + ClipPage Machine/Clip chooser bar
                double need = Math.Ceiling(headerH + cp.Roll.NeededHeight() + 6);
                double maxAllowed = TopLevel.GetTopLevel(this) is { Bounds.Height: > 260 } top
                    ? Math.Min(MaxPanelHeight, top.Bounds.Height - 160)
                    : MaxPanelHeight;
                double target = Math.Min(need, maxAllowed);
                if (target > height + 0.5)
                {
                    height = target;
                    Apply();
                }
            }, Avalonia.Threading.DispatcherPriority.Render);
        }

        sealed class DetailTabButton : Button
        {
            protected override Type StyleKeyOverride => typeof(Button);
        }

        static Button TabButton(string text) => new DetailTabButton
        {
            Content = text,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(0),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        /// <summary>Mounts the Session Clip Properties pane beside the clip editor in the Detail panel.</summary>
        internal void SetClipProperties(Session.SessionView.ClipPanel panel)
        {
            if (ReferenceEquals(clipPanel, panel)) return;
            if (page is ClipPage oldCp) oldCp.Roll.SetSessionPanel(null, false);
            clipPropsBorder.Child = null;
            clipPanel = panel;
            if (panel != null) panel.UseInDetail();
            Apply();
        }

        /// <summary>True when a Session clip or scene is active; false hides the Session Launch pane so Arrangement clips get full width.</summary>
        internal void SetSessionClipContext(bool active)
        {
            if (sessionClipContext == active) return;
            sessionClipContext = active;
            Apply();
        }

        internal bool IsSessionClipContext => sessionClipContext;
        internal Session.SessionView.ClipPanel ClipProperties => clipPanel;
        internal Button ClipPropertiesButton => clipPropsButton;
        internal bool IsClipPropertiesVisible => clipPropsBorder.IsVisible || (page is ClipPage cp && cp.Roll.IsSessionPanelVisible);

        internal bool IsClipPropertiesCollapsed
        {
            get => clipPropsCollapsed;
            set
            {
                if (clipPropsCollapsed == value) return;
                clipPropsCollapsed = value;
                if (!value && page is ClipPage cp) cp.Roll.IsClipBoxOpen = true;
                Apply();
            }
        }

        /// <summary>Number of secondary pages (Device, Audio) currently mounted in the visual tree.</summary>
        internal int MountedSecondaryPages =>
            (device != null && content.Children.Contains(device) ? 1 : 0)
            + (audio != null && content.Children.Contains(audio) ? 1 : 0);

        void ChooseClip()
        {
            if (open && !devicePage) Close();
            else ShowClip(maximised);
        }

        void ChooseDevice()
        {
            if (open && devicePage) Close();
            else ShowDevice(maximised);
        }

        /// <summary>Opens the panel on the Clip tab (auto-showing Piano Roll or Audio editor depending on the selected clip).</summary>
        public void ShowClip(bool maximise = false)
        {
            SetDevice(false);
            Set(true, maximise);
            if (!audioMode && page is ClipPage cp && (cp.Roll.Envelopes?.Lanes.Count ?? 0) > 0) EnsureRoomForRoll();
        }

        /// <summary>Opens the Clip tab in Audio mode for the selected audio clip.</summary>
        public void ShowAudio(bool maximise = false)
        {
            if (audio == null) return;
            SetDevice(false);
            SetAudioMode(true);
            Set(true, maximise);
        }

        /// <summary>Switches the Clip tab between Audio editor and Piano Roll without opening/closing the panel.</summary>
        public void SetAudioMode(bool on)
        {
            if (audioMode == on || (on && audio == null)) return;
            audioMode = on;
            Apply();
        }

        /// <summary>Back to the Piano Roll inside the Clip tab when leaving an audio clip.</summary>
        public void LeaveAudio() => SetAudioMode(false);

        /// <summary>Opens the panel on the Device tab.</summary>
        public void ShowDevice(bool maximise = false)
        {
            if (device == null) return;
            SetDevice(true);
            Set(true, maximise);
        }

        void SetDevice(bool on)
        {
            if (devicePage == on || (on && device == null)) return;
            devicePage = on;
            Write(DeviceKey, on);
            Apply();
        }

        /// <summary>True when the Clip tab is selected (showing either Piano Roll or Audio editor).</summary>
        public bool IsClip => !devicePage;

        /// <summary>True when the Clip tab is showing the Piano Roll (not Audio or Device).</summary>
        public bool IsPianoRoll => !devicePage && !audioMode;

        /// <summary>True when the Clip tab is showing the Audio editor.</summary>
        public bool IsAudio => !devicePage && audioMode && audio != null;

        /// <summary>True when the Device tab is selected.</summary>
        public bool IsDevice => devicePage;

        public Avalonia.Controls.Control Page => page;
        public Avalonia.Controls.Control DevicePage => device;
        public Avalonia.Controls.Control AudioPage => audio;

        internal Button ClipButton => clipButton;
        internal Button DeviceButton => deviceButton;
        internal Button FloatButton => floatButton;
        internal Button MaximiseButton => maximiseButton;
        internal Button CollapseButton => collapseButton;
        internal Avalonia.Controls.Control Grip => grip;

        /// <summary>Floats the Piano Roll in its own window when a note clip is shown.</summary>
        public FloatingRoll FloatRoll() => page is ClipPage { Clip: not null } cp ? cp.Roll.Float(TopLevel.GetTopLevel(this) as Window) : null;

        /// <summary>The layout around it changed (shown, hidden, maximised, sized): the window rearranges its rows.</summary>
        public event Action Changed;

        public bool IsOpen => open;
        public bool IsMaximised => open && maximised;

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

        public void Open() => Set(true, maximised);
        public void Close() => Set(false, false);
        public void Toggle() { if (open) Close(); else Open(); }
        public void Show(bool maximise) => Set(true, maximise);

        public void ToggleMaximised()
        {
            if (open && maximised) Restore();
            else Show(true);
        }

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
            bool showAudio = open && !devicePage && audioMode && audio != null;
            bool showRoll = open && !devicePage && !showAudio;
            bool showDevice = open && devicePage && device != null;
            bool allowSessionClipProps = open && clipPanel != null && sessionClipContext && (showRoll || showAudio);

            bodyDock.IsVisible = open;
            content.IsVisible = open;
            page.IsVisible = showRoll;
            if (page is ClipPage cp)
            {
                cp.SetPanelActive(showRoll);
                if (showRoll && allowSessionClipProps)
                {
                    if (ReferenceEquals(clipPropsBorder.Child, clipPanel)) clipPropsBorder.Child = null;
                    clipPropsBorder.IsVisible = false;
                    cp.Roll.SetSessionPanel(clipPanel, !clipPropsCollapsed);
                }
                else
                {
                    cp.Roll.SetSessionPanel(null, false);
                    if (showAudio && allowSessionClipProps)
                    {
                        if (!ReferenceEquals(clipPropsBorder.Child, clipPanel))
                        {
                            clipPanel.SetHideRegion(false);
                            clipPropsBorder.Child = clipPanel;
                        }
                        clipPropsBorder.IsVisible = !clipPropsCollapsed;
                    }
                    else
                    {
                        clipPropsBorder.IsVisible = false;
                    }
                }
            }
            else
            {
                if (allowSessionClipProps && !ReferenceEquals(clipPropsBorder.Child, clipPanel))
                    clipPropsBorder.Child = clipPanel;
                clipPropsBorder.IsVisible = allowSessionClipProps && !clipPropsCollapsed;
            }
            Mount(device, showDevice);
            Mount(audio, showAudio);

            clipPropsButton.IsVisible = allowSessionClipProps;
            MarkButton(clipPropsButton, allowSessionClipProps && !clipPropsCollapsed);

            grip.IsVisible = open && !maximised;
            Height = !open ? BarHeight : maximised ? double.NaN : height;
            maximiseButton.Content = maximised ? "⤡" : "⤢";
            ToolTip.SetTip(maximiseButton, maximised ? "Back to the panel (" + Shell.Commands.StudioKeymap.Get(Shell.Commands.StudioKeymap.MaximizeId).KeyLabel() + ")" : Shell.Commands.StudioKeymap.Tip(Shell.Commands.StudioKeymap.MaximizeId));
            string what = devicePage ? DeviceTab : ClipTab;
            AutomationProperties.SetName(maximiseButton, maximised ? "Restore " + what : "Maximize " + what);
            string detailKey = Shell.Commands.StudioKeymap.Get("view.detail").KeyLabel();
            collapseButton.Content = open ? "⌄" : "⌃";
            AutomationProperties.SetName(collapseButton, open ? "Hide detail" : "Show detail");
            ToolTip.SetTip(collapseButton, (open ? "Hide the detail (" : "Show the detail (") + detailKey + ")");
            floatButton.IsVisible = showRoll;
            MarkButton(floatButton, false);
            MarkTab(clipButton, open && !devicePage);
            MarkTab(deviceButton, showDevice);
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

        static void MarkTab(Button b, bool on)
        {
            b.Background = Brushes.Transparent;
            b.BorderBrush = on ? StudioTokens.AccentBrush : Brushes.Transparent;
            b.Foreground = on ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
            b.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        }

        static void MarkButton(Button b, bool on)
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
