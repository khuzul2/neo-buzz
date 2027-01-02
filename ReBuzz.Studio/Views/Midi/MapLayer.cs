// Fork (docs/specs/midi-mapping.md, MM-A and MM-B): the layer over the main window that draws MIDI mapping on the controls under it, so no view
// needs to know about it. Every control marked mappable (MidiMap.SetTarget) gets
//  - a badge when it is mapped ("K3", "Pad 5", "CC 21 · Name"; right-click: edit or unmap),
//  - a small MIDI button while the pointer is over it (opens the popover: scope, range, takeover, listening),
//  - in map mode an outline (accent for the control waiting for a controller, with "Listening…"), and the map-mode banner.
// Out of map mode the layer is not hit-testable: the window's own pointer handlers (tunnelled) feed it.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.VisualTree;
using ReBuzz.Core;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell.Design;
using AvControl = Avalonia.Controls.Control;

namespace ReBuzz.Studio.Views.Midi
{
    internal sealed class MapLayer : Grid
    {
        /// <summary>A mappable control now: where it is on the layer, what it maps to and what badge it shows.</summary>
        internal sealed record Spot(AvControl Control, Rect Bounds, MapTarget Target, string Badge, string BadgeFull = null);

        const double ButtonW = 34, ButtonH = 15;

        readonly ReBuzzCore core;
        readonly MapMode mode;
        readonly Visual scan;
        readonly Surface surface;
        readonly Border banner;
        // One line (it is a row under the top bar): the text gives way, with an ellipsis, before the scope and Done do.
        readonly TextBlock bannerText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Border tip = new Border { IsVisible = false, IsHitTestVisible = false, Padding = new Thickness(6, 3), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = StudioTokens.SurfaceBorderBrush, Background = StudioTokens.SurfacePanelBrush, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        readonly TextBlock tipText = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextPrimaryBrush };
        readonly RadioButton trackScope = new RadioButton { GroupName = "MapScope", VerticalAlignment = VerticalAlignment.Center };
        readonly RadioButton globalScope = new RadioButton { GroupName = "MapScope", Content = "Global", VerticalAlignment = VerticalAlignment.Center };
        readonly Button controllerPageButton = new Button { Content = "Controller Page", VerticalAlignment = VerticalAlignment.Center };
        readonly Button done = new Button { Content = "Done", VerticalAlignment = VerticalAlignment.Center };
        readonly List<Spot> spots = new List<Spot>();
        AvControl hover;
        bool dirty = true;
        bool updating;
        MovesPanel panel;
        MapList mapList;

        public MapLayer(ReBuzzCore core, Visual scan)
        {
            this.core = core;
            this.scan = scan;
            mode = MapMode.For(core);
            IsHitTestVisible = false;
            Background = null;
            ClipToBounds = true;
            AutomationProperties.SetName(this, "MIDI map layer");
            surface = new Surface(this);
            Children.Add(surface);
            tip.Child = tipText;
            Children.Add(tip);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 10 };
            AutomationProperties.SetName(tip, "Badge tooltip");
            AutomationProperties.SetName(trackScope, "Scope: This track");
            AutomationProperties.SetName(globalScope, "Scope: Global");
            AutomationProperties.SetName(controllerPageButton, "Open MIDI Controller Page");
            AutomationProperties.SetName(done, "End map mode");
            ToolTip.SetTip(controllerPageButton, "Open the selected track's controller knob page (K1..K8, Teach knobs)");
            Grid.SetColumn(trackScope, 1);
            Grid.SetColumn(globalScope, 2);
            Grid.SetColumn(controllerPageButton, 3);
            Grid.SetColumn(done, 4);
            row.Children.Add(bannerText);
            row.Children.Add(trackScope);
            row.Children.Add(globalScope);
            row.Children.Add(controllerPageButton);
            row.Children.Add(done);
            banner = new Border
            {
                Child = row,
                Padding = new Thickness(12, 5),
                BorderThickness = new Thickness(0, 0, 0, 2),
                IsVisible = false,
                BorderBrush = StudioTokens.AccentBrush,
                Background = StudioTokens.SurfacePanelBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(banner, "Map mode");      // the main window docks it under the top bar (Banner); it is not part of the layer
            trackScope.IsCheckedChanged += (s, e) => { if (!updating && trackScope.IsChecked == true) mode.Scope = MapScope.Track; };
            globalScope.IsCheckedChanged += (s, e) => { if (!updating && globalScope.IsChecked == true) mode.Scope = MapScope.Global; };
            controllerPageButton.Click += (s, e) => Inspector.MidiControllerPageWindow.Open(Shell.StudioHost.Current, TopLevel.GetTopLevel(this) as Window);
            done.Click += (s, e) => mode.Exit();
            mode.Changed += OnModeChanged;
            if (core.MidiMapping is { } mm) mm.SelectionChanged += OnSelectionMoved;
            Sync();
        }

        public MapMode Mode => mode;

        public IReadOnlyList<Spot> Spots => spots;

        public Border Banner => banner;

        internal Button ControllerPageButton => controllerPageButton;

        /// <summary>The control the pointer is over (a MIDI button is drawn on it), for tests.</summary>
        public AvControl Hovered => hover;

        /// <summary>The open "What Moves It" panel, or null (#374).</summary>
        public MovesPanel Panel => panel;

        /// <summary>The docked/overlay "Everything Mapped" list hosted beside the workspace while Map mode is on (#374).</summary>
        internal MapList MapList
        {
            get => mapList;
            set => mapList = value;
        }

        void OnSelectionMoved(object source) => OnModeChanged();

        /// <summary>The window closed: the engine's long-lived mapping and map mode no longer reach the layer.</summary>
        public void Detach()
        {
            mode.Changed -= OnModeChanged;
            if (core.MidiMapping is { } mm) mm.SelectionChanged -= OnSelectionMoved;
            panel?.Hide();
        }

        void OnModeChanged()
        {
            dirty = true;
            Sync();
            surface.InvalidateVisual();
        }

        /// <summary>The window feeds the layer: <paramref name="window"/>'s pointer and keys, before the controls take them (tunnelled).</summary>
        public void Attach(TopLevel window)
        {
            window.AddHandler(InputElement.PointerMovedEvent, OnWindowMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            window.AddHandler(InputElement.PointerPressedEvent, OnWindowPressed, RoutingStrategies.Tunnel);
            window.AddHandler(InputElement.KeyDownEvent, OnWindowKey, RoutingStrategies.Tunnel);
        }

        // ------------------------------------------------------------------ the spots

        /// <summary>Scans registered mappable controls (O(registered targets), zero full visual-tree walk).</summary>
        public void Refresh()
        {
            if (mode.Mapping == null) return;
            bool any = mode.Active || panel != null || mode.Mapping.Active().Count > 0 || hover != null;
            if (!any && spots.Count == 0) return;
            Rescan();
        }

        /// <summary>Scans registered mappable controls now.</summary>
        public void Rescan()
        {
            var next = new List<Spot>();
            var mm = mode.Mapping;
            if (mm != null && scan != null)
            {
                foreach (var c in MidiMap.TargetsUnder(scan))
                {
                    if (!c.IsVisible || c.Bounds.Width < 4 || c.Bounds.Height < 4) continue;
                    if (!c.IsEffectivelyVisible) continue;
                    var target = MidiMap.GetTarget(c);
                    if (target == null) continue;
                    var origin = c.TranslatePoint(default, this);
                    if (origin == null) continue;
                    var rect = new Rect(origin.Value, c.Bounds.Size);
                    if (rect.Right < 0 || rect.Bottom < 0 || rect.X > Bounds.Width || rect.Y > Bounds.Height) continue;
                    if (!InsideClips(c, ref rect)) continue;
                    next.Add(new Spot(c, rect, target, mm.BadgeOf(target), mm.BadgeFullOf(target)));
                }
            }
            if (!next.SequenceEqual(spots))
            {
                spots.Clear();
                spots.AddRange(next);
                surface.InvalidateVisual();
            }
            dirty = false;
            var under = SpotAt(lastPointer)?.Control;
            if (!ReferenceEquals(under, hover)) { hover = under; surface.InvalidateVisual(); }
        }

        /// <summary>Whether the control's rectangle is in view: not scrolled out of a scroll viewer (or any clipping panel) it sits in.</summary>
        bool InsideClips(AvControl c, ref Rect rect)
        {
            var full = rect;
            foreach (var a in c.GetVisualAncestors())
            {
                if (ReferenceEquals(a, scan)) break;
                if (a is not AvControl ac || (ac is not ScrollViewer && !ac.ClipToBounds)) continue;
                var at = ac.TranslatePoint(default, this);
                if (at == null) continue;
                var view = new Rect(at.Value, ac.Bounds.Size);
                if (ac is ScrollViewer sv) view = new Rect(at.Value, sv.Viewport.Width > 0 ? new Size(Math.Min(sv.Viewport.Width, ac.Bounds.Width), Math.Min(sv.Viewport.Height, ac.Bounds.Height)) : ac.Bounds.Size);
                var overlap = view.Intersect(rect);
                if (overlap.Width < full.Width * 0.6 || overlap.Height < full.Height * 0.6) return false;
                rect = overlap;                                       // outlined as far as it is in view
            }
            return true;
        }

        Spot SpotAt(Point p) => spots.LastOrDefault(s => s.Bounds.Contains(p));

        // A control may be rebuilt under its target: the spot of a control is found by it, else by what it maps.
        Spot SpotOf(AvControl control)
        {
            if (spots.FirstOrDefault(s => ReferenceEquals(s.Control, control)) is { } same) return same;
            var target = MidiMap.GetTarget(control);
            return target == null ? null : spots.FirstOrDefault(s => s.Target.Equals(target));
        }

        Point lastPointer;

        Rect ButtonOf(Spot s) => new Rect(s.Bounds.X + 1, s.Bounds.Y + 1, ButtonW, ButtonH);

        /// <summary>
        /// Whether the hover MIDI button fits on a control without lying on the middle of it, where a click acts (a transport button 30 px high would lose
        /// its click to the button): a small control is mapped in map mode, or from the Device menu, instead.
        /// </summary>
        bool HasButton(Spot s) => !ButtonOf(s).Inflate(4).Contains(new Point(s.Bounds.X + s.Bounds.Width / 2, s.Bounds.Y + s.Bounds.Height / 2)) && s.Bounds.Width >= 50 && s.Bounds.Height >= 20;

        const double BadgeH = 15;

        /// <summary>
        /// The badge's rectangle: anchored cleanly at the top-right inside the control's own bounds (short form: "K3", "CC74", "N36"),
        /// so it never covers centered toggle button labels or reaches a neighbor.
        /// </summary>
        Rect BadgeOf(Spot s)
        {
            if (s.Badge == null) return default;
            var t = Text(s.Badge, StudioTokens.FontCaption, StudioTokens.TextPrimaryBrush);
            var b = s.Bounds;
            bool compact = b.Height < 40;
            double h = Math.Min(compact ? 12 : BadgeH, Math.Max(6, b.Height - 2));
            double desiredW = compact && b.Width < 64 ? t.Width + 6 : t.Width + 8;
            double w = b.Width < 64 ? Math.Min(desiredW, Math.Max(8, b.Width - 2)) : desiredW;
            double padX = compact ? 1 : 2;
            double padY = compact ? 1 : 2;
            return new Rect(b.Right - w - padX, b.Y + padY, w, h);
        }

        /// <summary>The "Listening…" chip: inside the card (never over a header above it), at its top left; on a small control a dot-sized one.</summary>
        Rect ListeningOf(Spot s)
        {
            var b = s.Bounds;
            double badge = s.Badge != null ? BadgeOf(s).Width + 4 : 0;
            double w = Math.Min(74, b.Width - 4 - badge);
            if (w < 30) w = Math.Min(16, Math.Max(8, b.Width - 4));
            double h = Math.Min(15, Math.Max(6, b.Height - 2));
            bool small = b.Height < 40 || b.Width < 64;
            return small ? new Rect(b.X + 2, b.Y + 1, w, h) : new Rect(b.X + 3, b.Y + 2, w, h);
        }

        /// <summary>The "Listening…" chip's rectangle of a control, for tests.</summary>
        internal Rect ListeningRect(AvControl control) => SpotOf(control) is { } s ? ListeningOf(s) : default;

        /// <summary>The text of the badge's tooltip now (the full source), or null while the pointer is not on a badge.</summary>
        internal string TipText => tip.IsVisible ? tipText.Text : null;

        /// <summary>The badge's rectangle of a control, for tests.</summary>
        internal Rect BadgeRect(AvControl control) => SpotOf(control) is { } s ? BadgeOf(s) : default;

        /// <summary>The MIDI button's rectangle of a control, for tests.</summary>
        internal Rect ButtonRect(AvControl control) => SpotOf(control) is { } s ? ButtonOf(s) : default;

        static FormattedText Text(string text, double size, IBrush brush) =>
            new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(StudioTokens.UiFont), size, brush);

        // ------------------------------------------------------------------ pointer and keys

        Point OnLayer(PointerEventArgs e) => e.GetPosition(this);

        void OnWindowMoved(object sender, PointerEventArgs e)
        {
            if (mode.Mapping == null) return;
            lastPointer = OnLayer(e);
            if (dirty) Rescan();
            UpdateTip();
            var spot = SpotAt(lastPointer);
            var now = spot?.Control;
            if (!ReferenceEquals(now, hover))
            {
                hover = now;
                surface.InvalidateVisual();
            }
        }

        /// <summary>The badge's tooltip: the full source (with the device) beside the badge the pointer is on.</summary>
        void UpdateTip()
        {
            var on = spots.FirstOrDefault(s => s.Badge != null && BadgeOf(s).Contains(lastPointer));
            if (on == null || on.BadgeFull == null) { tip.IsVisible = false; return; }
            tipText.Text = on.BadgeFull;
            tip.IsVisible = true;
            var r = BadgeOf(on);
            tip.Measure(Size.Infinity);
            double x = Math.Max(0, Math.Min(r.X, Bounds.Width - tip.DesiredSize.Width - 2));
            double y = r.Bottom + 4 + tip.DesiredSize.Height > Bounds.Height ? r.Y - tip.DesiredSize.Height - 4 : r.Bottom + 4;
            tip.Margin = new Thickness(x, Math.Max(0, y), 0, 0);
        }

        void OnWindowPressed(object sender, PointerPressedEventArgs e)
        {
            if (mode.Mapping == null) return;
            var pos = lastPointer = OnLayer(e);
            var props = e.GetCurrentPoint(this).Properties;
            if (mode.Active)
            {
                if (IsInBanner(e) || IsInMapList(e)) return;
                Rescan();
                if (SpotAt(pos) is { } spot)
                {
                    if (props.IsRightButtonPressed && spot.Badge != null) ShowBadgeMenu(spot);
                    else if (props.IsLeftButtonPressed) Arm(spot);
                }
                else if (props.IsLeftButtonPressed && mode.Armed != null) mode.Disarm();
                e.Handled = true;                                            // nothing under it acts in map mode
                return;
            }
            Rescan();
            foreach (var spot in spots)
            {
                if (spot.Badge != null && BadgeOf(spot).Contains(pos) && props.IsRightButtonPressed) { ShowBadgeMenu(spot); e.Handled = true; return; }
                if (props.IsLeftButtonPressed && HasButton(spot) && ReferenceEquals(SpotAt(pos), spot) && ButtonOf(spot).Contains(pos) && panel == null) { Open(spot); e.Handled = true; return; }
                if (props.IsLeftButtonPressed && spot.Badge != null && BadgeOf(spot).Contains(pos)) { Open(spot); e.Handled = true; return; }
            }
            // #374: right-click on a mappable transport or mixer control with no context menu of its own opens MovesPanel.
            if (props.IsRightButtonPressed && SpotAt(pos) is { } rightSpot
                && rightSpot.Control is not Device.DeviceCell
                && rightSpot.Control.ContextMenu == null)
            {
                Open(rightSpot);
                e.Handled = true;
            }
        }

        bool IsInBanner(PointerEventArgs e)
        {
            if (!banner.IsVisible) return false;
            var p = e.GetPosition(banner);
            return new Rect(banner.Bounds.Size).Contains(p);
        }

        bool IsInMapList(PointerEventArgs e)
        {
            if (mapList == null || !mapList.IsVisible) return false;
            var p = e.GetPosition(mapList);
            return new Rect(mapList.Bounds.Size).Contains(p);
        }

        void OnWindowKey(object sender, KeyEventArgs e)
        {
            if (!mode.Active) return;
            if (e.Key == Key.Escape) { mode.Exit(); e.Handled = true; }
            else if (e.Key is Key.Delete or Key.Back && mode.Armed != null)
            {
                // Do not steal Backspace/Delete from text or number fields inside the Map list.
                if (e.Source is Visual v && IsTextInput(v)) return;
                mode.Unmap();
                e.Handled = true;
            }
        }

        static bool IsTextInput(Visual v)
        {
            for (var cur = v; cur != null; cur = cur.GetVisualParent())
                if (cur is TextBox or StudioNumberField) return true;
            return false;
        }

        /// <summary>A click in map mode: the control waits for a controller (or stops waiting when it already did).</summary>
        public void Arm(Spot spot)
        {
            if (spot.Target.Equals(mode.Armed)) { mode.Disarm(); return; }
            mode.Arm(spot.Target, out _);
        }

        /// <summary>Arms a control by its marked target (for tests and the Device menu).</summary>
        public bool ArmControl(AvControl control)
        {
            if (dirty) Rescan();
            if (SpotOf(control) is not { } s) return false;
            Arm(s);
            return mode.Armed != null;
        }

        /// <summary>Arms the control that maps to a target, wherever it is on screen now (the gallery and the tests: cells are rebuilt, a target stays).</summary>
        public bool ArmTarget(MapTarget target)
        {
            Rescan();
            if (spots.FirstOrDefault(s => s.Target.Equals(target)) is not { } spot) return false;
            Arm(spot);
            return mode.Armed != null;
        }

        // ------------------------------------------------------------------ the "What Moves It" panel and the badge's menu

        /// <summary>Opens the "What Moves It" panel of a control (the MIDI button, a badge, or a right-click on a transport/mixer control) (#374).</summary>
        public MovesPanel Open(AvControl control)
        {
            if (dirty) Rescan();
            if (SpotOf(control) is { } s) return Open(s);
            var target = MidiMap.GetTarget(control);
            return target != null ? OpenFor(target, control) : null;
        }

        MovesPanel Open(Spot spot)
        {
            var cell = spot.Control as Device.DeviceCell;
            return OpenPanel(spot.Target, spot.Bounds, cell?.Param?.Machine, cell?.Param, cell != null ? cell.BeginType : null, null, spot.Control);
        }

        /// <summary>Opens the "What Moves It" panel for a device control (right-click, Menu key, Shift+F10) (#374).</summary>
        public MovesPanel OpenMoves(BuzzGUI.Interfaces.IMachine machine, Device.DeviceParam param, Action typeValue, Action onChanged, AvControl anchor)
        {
            var target = param?.Parameter != null ? ReBuzz.Core.MidiMapping.TargetOf(param.Parameter, param.Track) : null;
            Rect? around = anchor != null && anchor.TranslatePoint(default, this) is { } at ? new Rect(at, anchor.Bounds.Size) : null;
            return OpenPanel(target, around, machine, param, typeValue, onChanged, anchor);
        }

        /// <summary>Opens the panel of a target anchored to <paramref name="anchor"/> (#374).</summary>
        public MovesPanel OpenFor(MapTarget target, AvControl anchor)
        {
            Rect? around = anchor != null && anchor.TranslatePoint(default, this) is { } at ? new Rect(at, anchor.Bounds.Size) : null;
            return OpenPanel(target, around, null, null, null, null, anchor);
        }

        /// <summary>Opens the panel of a parameter or command wherever its control is on screen now (the Device menu's Bind item) (#374).</summary>
        public MovesPanel OpenForTarget(MapTarget target)
        {
            if (target == null) return null;
            Rescan();
            return spots.FirstOrDefault(s => s.Target.Equals(target)) is { } spot ? Open(spot) : OpenPanel(target, null, null, null, null, null, null);
        }

        MovesPanel OpenPanel(MapTarget target, Rect? around, BuzzGUI.Interfaces.IMachine machine, Device.DeviceParam param, Action typeValue, Action onChanged, AvControl returnFocus)
        {
            Close();
            var p = new MovesPanel(mode, target, this, around, machine, param, typeValue, onChanged, returnFocus);
            panel = p;
            p.Closed += () =>
            {
                Children.Remove(p.Host);
                if (ReferenceEquals(panel, p)) panel = null;
                surface.InvalidateVisual();
            };
            Children.Add(p.Host);
            p.Show();
            return p;
        }

        public void Close() => panel?.Hide();

        void ShowBadgeMenu(Spot spot)
        {
            var edit = new MenuItem { Header = "Edit…" };
            edit.Click += (s, e) => Open(spot);
            var unmap = new MenuItem { Header = "Unmap" };
            unmap.Click += (s, e) => mode.Unmap(spot.Target);
            var menu = new ContextMenu { ItemsSource = new object[] { edit, unmap } };
            menu.Open(spot.Control);
            BadgeMenu = menu;
        }

        /// <summary>The badge's right-click menu (tests).</summary>
        internal ContextMenu BadgeMenu { get; private set; }

        // ------------------------------------------------------------------ the banner

        void Sync()
        {
            updating = true;
            try
            {
                var mm = mode.Mapping;
                banner.IsVisible = mode.Active;
                IsHitTestVisible = mode.Active;
                Background = mode.Active ? Brushes.Transparent : null;
                string trackName = mm?.SelectedTrack?.Name;
                trackScope.Content = trackName != null ? "This track: " + trackName : "This track";
                trackScope.IsEnabled = trackName != null;
                trackScope.IsChecked = mode.Scope == MapScope.Track && trackName != null;
                globalScope.IsChecked = mode.Scope == MapScope.Global || trackName == null;
                bannerText.Text = BannerText();
            }
            finally
            {
                updating = false;
            }
        }

        string BannerText()
        {
            if (mode.Mapping?.Listening is { Teach: true }) return "Map mode · turn the knobs of a controller, in order · Esc: done";
            if (mode.Armed != null) return $"Listening for {mode.Armed.Text}: move any control or click a modulator · Delete: unmap · Esc: done";
            string last = mode.LastMapped;
            return (last != null ? last + " · " : "") + "Click an outlined control, then move a knob on your controller or click a modulator";
        }

        public string BannerMessage => bannerText.Text;

        /// <summary>The banner's one line of text (its height says whether it wrapped), for tests.</summary>
        internal TextBlock BannerLine => bannerText;

        // ------------------------------------------------------------------ drawing

        /// <summary>The layer's drawing: a control of its own, since a panel's Render is sealed.</summary>
        sealed class Surface : AvControl
        {
            readonly MapLayer layer;
            public Surface(MapLayer layer) { this.layer = layer; IsHitTestVisible = false; }
            public override void Render(DrawingContext ctx) => layer.Paint(ctx);
        }

        void Paint(DrawingContext ctx)
        {
            var accent = StudioTokens.Accent;
            var pen = new Pen(new ImmutableSolidColorBrush(Color.FromArgb(0xE0, accent.R, accent.G, accent.B)), 1.4, new DashStyle(new double[] { 3, 2 }, 0));
            var armedPen = new Pen(StudioTokens.AccentBrush, 2.4);
            foreach (var s in spots)
            {
                bool armed = mode.Armed != null && s.Target.Equals(mode.Armed);
                var r = s.Bounds.Inflate(1);
                if (mode.Active)
                {
                    if (armed)
                    {
                        ctx.DrawRectangle(new ImmutableSolidColorBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B)), armedPen, r, 5, 5);
                        DrawChip(ctx, ListeningOf(s), ListeningOf(s).Width < 40 ? "…" : "Listening…", true);
                    }
                    else ctx.DrawRectangle(null, pen, r, 5, 5);
                }
                if (s.Badge != null) DrawChip(ctx, BadgeOf(s), s.Badge, armed);
                if (!mode.Active && ReferenceEquals(s.Control, hover) && panel == null && HasButton(s)) DrawChip(ctx, ButtonOf(s), "MIDI", false);
            }
        }

        static void DrawChip(DrawingContext ctx, Rect rect, string text, bool strong)
        {
            var fill = strong ? StudioTokens.AccentBrush : StudioTokens.SurfaceControlBrush;
            var ink = strong ? StudioTokens.TextOnBrush(StudioTokens.Accent) : StudioTokens.TextPrimaryBrush;
            ctx.DrawRectangle(fill, new Pen(strong ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush, 1), rect, 7, 7);
            var t = Text(text, StudioTokens.FontCaption, ink);
            t.MaxTextWidth = Math.Max(1, rect.Width - 6);
            t.MaxLineCount = 1;          // UX11 (A-011): a badge is one line
            t.Trimming = TextTrimming.CharacterEllipsis;
            ctx.DrawText(t, new Point(rect.X + Math.Max(3, (rect.Width - t.Width) / 2), rect.Y + (rect.Height - t.Height) / 2));
        }
    }
}
