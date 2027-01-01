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
        // #368: stack Clip above Device with a saved split height.
        internal const string BothKey = "DetailBoth";
        internal const string DeviceHeightKey = "DetailDeviceHeight";

        public const double DefaultHeight = 370;
        public const double MinPanelHeight = 120;
        public const double MaxPanelHeight = 1200;
        public const double BarHeight = 30;
        public const double DefaultDeviceHeight = 220;
        public const double MinDeviceHeight = 120;
        public const double MinClipHeight = 140;
        public const double DividerHeight = 7;
        internal const double ComfortableClipHeight = 190;
        // Bar + top/bottom borders (2) + minimums + divider so both panes meet their floors.
        public const double MinBothHeight = BarHeight + 2 + MinClipHeight + DividerHeight + MinDeviceHeight;

        readonly IRegistryEx registry;
        readonly Avalonia.Controls.Control page;
        readonly Border grip, gripPill, divider, dividerPill;
        readonly Avalonia.Controls.Control device;
        readonly Avalonia.Controls.Control audio;
        readonly Button clipButton, deviceButton, clipPropsButton, maximiseButton, collapseButton, floatButton;
        readonly Border clipPropsBorder;
        readonly DockPanel bodyDock;
        readonly Panel content, deviceHost;
        readonly Grid stackGrid;
        readonly RowDefinition clipRow, dividerRow, deviceRow;
        Session.SessionView.ClipPanel clipPanel;
        bool open, maximised, devicePage, clipShown, deviceShown, audioMode, sessionClipContext, clipPropsCollapsed, gripDragging, dividerDragging;
        double height, deviceHeight;

        public DetailPanel(IRegistryEx registry, Avalonia.Controls.Control clipView, Avalonia.Controls.Control deviceView = null, Avalonia.Controls.Control audioView = null)
        {
            this.registry = registry;
            page = clipView;
            device = deviceView;
            audio = audioView;
            open = Read(OpenKey, false);
            height = Math.Clamp(Read(HeightKey, DefaultHeight), MinPanelHeight, MaxPanelHeight);
            deviceHeight = Math.Clamp(Read(DeviceHeightKey, DefaultDeviceHeight), MinDeviceHeight, MaxPanelHeight);
            devicePage = device != null && Read(DeviceKey, false);
            bool both = device != null && Read(BothKey, false);
            clipShown = both || !devicePage;
            deviceShown = device != null && (both || devicePage);
            GrowForBoth();

            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 1, 0, 0);
            ClipToBounds = true;
            AutomationProperties.SetName(this, "Detail");

            clipButton = StudioButtons.KeepFocus(TabButton(ClipTab));
            AutomationProperties.SetName(clipButton, ClipTab);
            ToolTip.SetTip(clipButton, Shell.Commands.StudioKeymap.Tip("view.clip"));
            clipButton.Click += (s, e) => ToggleClip();

            deviceButton = StudioButtons.KeepFocus(TabButton(DeviceTab));
            deviceButton.IsVisible = device != null;
            AutomationProperties.SetName(deviceButton, DeviceTab);
            ToolTip.SetTip(deviceButton, Shell.Commands.StudioKeymap.Tip("view.device"));
            deviceButton.Click += (s, e) => ToggleDevice();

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

            // #368: 7-point divider between Clip (top) and Device (bottom) when both are shown.
            dividerPill = new Border
            {
                Width = 36, Height = 3, CornerRadius = new CornerRadius(1.5),
                Background = StudioTokens.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            divider = new Border
            {
                Height = DividerHeight,
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 1),
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
                VerticalAlignment = VerticalAlignment.Stretch,
                IsVisible = false,
                Child = dividerPill,
            };
            ToolTip.SetTip(divider, "Drag to give the devices or the clip more room · double-click to reset");
            AutomationProperties.SetName(divider, "Resize devices");
            divider.PointerEntered += (s, e) => UpdateDividerVisual(hover: true);
            divider.PointerExited += (s, e) => UpdateDividerVisual(hover: false);
            divider.PointerPressed += DividerPressed;
            divider.PointerMoved += DividerMoved;
            divider.PointerReleased += DividerReleased;

            deviceHost = new Panel { IsVisible = false };

            clipRow = new RowDefinition(GridLength.Star);
            dividerRow = new RowDefinition(new GridLength(0));
            deviceRow = new RowDefinition(new GridLength(0));
            stackGrid = new Grid { RowDefinitions = { clipRow, dividerRow, deviceRow } };
            Grid.SetRow(bodyDock, 0);
            Grid.SetRow(divider, 1);
            Grid.SetRow(deviceHost, 2);
            stackGrid.Children.Add(bodyDock);
            stackGrid.Children.Add(divider);
            stackGrid.Children.Add(deviceHost);
            stackGrid.SizeChanged += (s, e) => { if (BothShown) UpdateSplit(); };

            var frame = new DockPanel { LastChildFill = true };
            frame.Children.Add(barBorder);
            frame.Children.Add(stackGrid);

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
            if (!open || maximised || !IsPianoRoll) return;
            if (page is not ClipPage cp) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!open || maximised || !IsPianoRoll) return;
                double headerH = BarHeight + 34; // Detail bar + ClipPage Machine/Clip chooser bar
                // #368: leave room for the stacked Device pane and divider when both are visible.
                double extra = BothShown ? DividerHeight + deviceHeight : 0;
                double need = Math.Ceiling(headerH + cp.Roll.NeededHeight() + 6 + extra);
                double maxAllowed = TopLevel.GetTopLevel(this) is { Bounds.Height: > 260 } top
                    ? Math.Min(MaxPanelHeight, top.Bounds.Height - 160)
                    : MaxPanelHeight;
                double target = Math.Min(need, maxAllowed);
                if (target > EffectiveHeight + 0.5)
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
            (device != null && deviceHost.Children.Contains(device) ? 1 : 0)
            + (audio != null && content.Children.Contains(audio) ? 1 : 0);

        /// <summary>Whether the Clip page is enabled (remembered across close/open; at least one page is always on).</summary>
        public bool ClipShown => clipShown;

        /// <summary>Whether the Device page is enabled (remembered across close/open; at least one page is always on).</summary>
        public bool DeviceShown => deviceShown;

        /// <summary>True when the panel is open and showing both Clip (above) and Device (below).</summary>
        public bool BothShown => IsOpen && ClipShown && DeviceShown;

        /// <summary>Turns the Clip page on or off; turning off the last shown page closes the panel.</summary>
        public void ToggleClip()
        {
            if (!open || !clipShown)
            {
                ShowClip(maximised);
                return;
            }
            if (!deviceShown)
            {
                Close();
                return;
            }
            // #368: turning Clip off leaves Device as the remaining (and last-chosen) page.
            clipShown = false;
            devicePage = true;
            SavePages();
            Apply();
        }

        /// <summary>Turns the Device page on or off; turning off the last shown page closes the panel.</summary>
        public void ToggleDevice()
        {
            if (device == null) return;
            if (!open || !deviceShown)
            {
                ShowDevice(maximised);
                return;
            }
            if (!clipShown)
            {
                Close();
                return;
            }
            // #368: turning Device off leaves Clip as the remaining (and last-chosen) page.
            deviceShown = false;
            devicePage = false;
            SavePages();
            Apply();
        }

        /// <summary>Turns the Clip page on (keeping Device as it was) and opens the panel.</summary>
        public void ShowClip(bool maximise = false)
        {
            bool changed = !clipShown || devicePage || !open && deviceShown;
            if (!open) deviceShown = false;      // #368: closed, neither switch is lit: the one that is asked for opens alone
            clipShown = true;
            devicePage = false;
            if (changed) SavePages();
            bool setChanged = !open || maximised != maximise;
            Set(true, maximise);
            if (!setChanged && changed) Apply();
            if (!audioMode && page is ClipPage cp && (cp.Roll.Envelopes?.Lanes.Count ?? 0) > 0) EnsureRoomForRoll();
        }

        /// <summary>Turns the Clip page on in Audio mode (keeping Device as it was) and opens the panel.</summary>
        public void ShowAudio(bool maximise = false)
        {
            if (audio == null) return;
            bool changed = !clipShown || devicePage || !audioMode || !open && deviceShown;
            if (!open) deviceShown = false;
            clipShown = true;
            devicePage = false;
            audioMode = true;
            if (changed) SavePages();
            bool setChanged = !open || maximised != maximise;
            Set(true, maximise);
            if (!setChanged && changed) Apply();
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

        /// <summary>Turns the Device page on (keeping Clip as it was) and opens the panel.</summary>
        public void ShowDevice(bool maximise = false)
        {
            if (device == null) return;
            bool changed = !deviceShown || !devicePage || !open && clipShown;
            if (!open) clipShown = false;
            deviceShown = true;
            devicePage = true;
            if (changed) SavePages();
            bool setChanged = !open || maximised != maximise;
            Set(true, maximise);
            if (!setChanged && changed) Apply();
        }

        // The height one page had, while both have grown it: it comes back with one page, unless the edge was dragged meanwhile.
        double? heightOfOne;

        /// <summary>#368: two pages get the room two need; the window still caps it (MainWindow.FitPanels).</summary>
        void GrowForBoth()
        {
            double comfortable = BarHeight + 2 + ComfortableClipHeight + DividerHeight + deviceHeight;
            if (clipShown && deviceShown)
            {
                if (height >= comfortable) return;
                heightOfOne ??= height;
                height = comfortable;
            }
            else if (heightOfOne is { } one)
            {
                height = one;
                heightOfOne = null;
            }
        }

        void SavePages()
        {
            GrowForBoth();
            Write(DeviceKey, devicePage);
            Write(BothKey, clipShown && deviceShown);
        }

        /// <summary>True when the Clip page was chosen last (kept for existing callers; IsClip == !IsDevice).</summary>
        public bool IsClip => !devicePage;

        /// <summary>True when the Piano Roll is visible in the panel.</summary>
        public bool IsPianoRoll => open && clipShown && !(audioMode && audio != null);

        /// <summary>True when the Audio editor is visible in the panel.</summary>
        public bool IsAudio => open && clipShown && audioMode && audio != null;

        /// <summary>True when the Device page was chosen last (kept for existing callers; IsClip == !IsDevice).</summary>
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
        internal Avalonia.Controls.Control Divider => divider;

        /// <summary>Floats the Piano Roll in its own window when a note clip is shown.</summary>
        public FloatingRoll FloatRoll() => page is ClipPage { Clip: not null } cp ? cp.Roll.Float(TopLevel.GetTopLevel(this) as Window) : null;

        /// <summary>The layout around it changed (shown, hidden, maximised, sized): the window rearranges its rows.</summary>
        public event Action Changed;

        public bool IsOpen => open;
        public bool IsMaximised => open && maximised;

        double EffectiveHeight => BothShown ? Math.Max(height, MinBothHeight) : height;

        public double PanelHeight
        {
            get => EffectiveHeight;
            set
            {
                double min = BothShown ? MinBothHeight : MinPanelHeight;
                value = Math.Clamp(value, min, MaxPanelHeight);
                if (value == height && (!BothShown || height >= MinBothHeight)) return;
                height = value;
                heightOfOne = null;
                Write(HeightKey, height);
                Apply();
            }
        }

        public double DeviceHeight
        {
            get => deviceHeight;
            set => SetDeviceHeight(Math.Clamp(value, MinDeviceHeight, MaxPanelHeight));
        }

        void SetDeviceHeight(double value)
        {
            if (Math.Abs(value - deviceHeight) < 0.01) return;
            deviceHeight = value;
            Write(DeviceHeightKey, deviceHeight);
            UpdateSplit();
            Changed?.Invoke();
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

        static void Mount(Panel host, Avalonia.Controls.Control child, bool show)
        {
            if (child == null) return;
            bool mounted = host.Children.Contains(child);
            if (show)
            {
                child.IsVisible = true;
                if (!mounted) host.Children.Add(child);
            }
            else
            {
                child.IsVisible = false;
                if (mounted) host.Children.Remove(child);
            }
        }

        double MaxDeviceHeightFor(double stackHeight)
        {
            double avail = stackHeight > 0
                ? stackHeight
                : Math.Max(0, (maximised ? MaxPanelHeight : EffectiveHeight) - BarHeight - 2);
            double space = Math.Max(0, avail - DividerHeight);
            return Math.Max(MinDeviceHeight, space - MinClipHeight);
        }

        double ClampedDeviceHeight(double stackHeight)
        {
            double avail = stackHeight > 0
                ? stackHeight
                : Math.Max(0, (maximised ? MaxPanelHeight : EffectiveHeight) - BarHeight - 2);
            double space = Math.Max(0, avail - DividerHeight);
            double maxDev = Math.Max(0, space - MinClipHeight);
            if (maxDev < MinDeviceHeight)
                return Math.Min(deviceHeight, Math.Max(0, space * 0.5));
            return Math.Clamp(deviceHeight, MinDeviceHeight, maxDev);
        }

        void UpdateSplit()
        {
            if (!open)
            {
                clipRow.Height = new GridLength(0);
                dividerRow.Height = new GridLength(0);
                deviceRow.Height = new GridLength(0);
                return;
            }
            if (BothShown)
            {
                clipRow.Height = GridLength.Star;
                dividerRow.Height = new GridLength(DividerHeight);
                deviceRow.Height = new GridLength(ClampedDeviceHeight(stackGrid.Bounds.Height));
            }
            else if (clipShown)
            {
                clipRow.Height = GridLength.Star;
                dividerRow.Height = new GridLength(0);
                deviceRow.Height = new GridLength(0);
            }
            else
            {
                clipRow.Height = new GridLength(0);
                dividerRow.Height = new GridLength(0);
                deviceRow.Height = GridLength.Star;
            }
        }

        void Apply()
        {
            bool showClip = open && clipShown;
            bool showAudio = showClip && audioMode && audio != null;
            bool showRoll = showClip && !showAudio;
            bool showDevice = open && deviceShown && device != null;
            bool allowSessionClipProps = showClip && clipPanel != null && sessionClipContext;

            stackGrid.IsVisible = open;
            bodyDock.IsVisible = showClip;
            content.IsVisible = showClip;
            divider.IsVisible = BothShown;
            deviceHost.IsVisible = showDevice;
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
            Mount(deviceHost, device, showDevice);
            Mount(content, audio, showAudio);
            UpdateSplit();

            clipPropsButton.IsVisible = allowSessionClipProps;
            MarkButton(clipPropsButton, allowSessionClipProps && !clipPropsCollapsed);

            grip.IsVisible = open && !maximised;
            IsVisible = open;      // #368: closed it takes no room: the switches on the window's bottom line open it
            Height = !open ? 0 : maximised ? double.NaN : EffectiveHeight;
            maximiseButton.Content = maximised ? "⤡" : "⤢";
            ToolTip.SetTip(maximiseButton, maximised ? "Back to the panel (" + Shell.Commands.StudioKeymap.Get(Shell.Commands.StudioKeymap.MaximizeId).KeyLabel() + ")" : Shell.Commands.StudioKeymap.Tip(Shell.Commands.StudioKeymap.MaximizeId));
            string what = BothShown ? "Detail" : deviceShown ? DeviceTab : ClipTab;
            AutomationProperties.SetName(maximiseButton, maximised ? "Restore " + what : "Maximize " + what);
            string detailKey = Shell.Commands.StudioKeymap.Get("view.detail").KeyLabel();
            collapseButton.Content = open ? "⌄" : "⌃";
            AutomationProperties.SetName(collapseButton, open ? "Hide detail" : "Show detail");
            ToolTip.SetTip(collapseButton, (open ? "Hide the detail (" : "Show the detail (") + detailKey + ")");
            floatButton.IsVisible = showRoll;
            MarkButton(floatButton, false);
            MarkTab(clipButton, showClip);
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
            gripStartHeight = PanelHeight;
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

        // #368: inner split drag between Clip (top) and Device (bottom); changes only the split.
        double dividerStartHeight, dividerStartY;

        void UpdateDividerVisual(bool hover)
        {
            bool active = hover || dividerDragging;
            divider.BorderBrush = active ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            dividerPill.Background = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
        }

        void DividerPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                DeviceHeight = DefaultDeviceHeight;
                e.Handled = true;
                return;
            }
            dividerDragging = true;
            dividerStartHeight = ClampedDeviceHeight(stackGrid.Bounds.Height);
            dividerStartY = e.GetPosition(stackGrid).Y;
            e.Pointer.Capture(divider);
            UpdateDividerVisual(hover: true);
            e.Handled = true;
        }

        void DividerMoved(object sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, divider)) return;
            double delta = dividerStartY - e.GetPosition(stackGrid).Y;
            double target = Math.Clamp(dividerStartHeight + delta, MinDeviceHeight, MaxDeviceHeightFor(stackGrid.Bounds.Height));
            SetDeviceHeight(target);
        }

        void DividerReleased(object sender, PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, divider)) return;
            dividerDragging = false;
            e.Pointer.Capture(null);
            UpdateDividerVisual(hover: divider.IsPointerOver);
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
            b.Foreground = on ? StudioTokens.SelectionTextBrush : StudioTokens.TextSecondaryBrush;
        }

        static Button Glyph(string glyph, string tip, string name, Action run)
        {
            var b = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = glyph, VerticalAlignment = VerticalAlignment.Center }, name, tip));
            b.Click += (s, e) => run();
            return b;
        }
    }
}
