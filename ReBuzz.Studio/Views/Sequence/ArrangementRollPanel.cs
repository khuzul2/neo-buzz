// Fork (docs/specs/daw-modes.md AR2): the piano roll under the arrangement. A clip opened in the Arrangement mode (a double click, P)
// shows its clip's notes here, in the store the machine plays (SongNotes: the engine's MIDI column, or the Note columns of a
// machine that takes notes in its tracks), so what is drawn plays in the clip's session slot as well. Edits are steps of the song's
// history. It is the detail panel's piano roll control (TrackerRoll) in its song-only form: velocity and controller lanes, key and
// scale, fold, step input and the ghosts of the other clips.

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Detail;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    internal sealed class ArrangementRollPanel : DockPanel
    {
        public const double DefaultHeight = 300;
        public const double MinPanelHeight = 140;
        public const double CollapsedHeight = 36;

        readonly TrackerRoll roll;
        readonly TextBlock title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), FontSize = StudioTokens.FontBody, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        readonly Button collapse, close, editor;
        readonly Border grip, gripPill;
        IClip clip;
        double expandedHeight = DefaultHeight;
        bool collapsed, userSized, gripDragging;
        double gripStartHeight, gripStartY;

        public ArrangementRollPanel(ReBuzzCore core)
        {
            roll = new TrackerRoll(core, songOnly: true);
            Height = DefaultHeight;
            Background = StudioTokens.SurfaceViewBrush;
            AutomationProperties.SetName(this, "Piano roll panel");
            title.Foreground = StudioTokens.TextPrimaryBrush;
            AutomationProperties.SetName(title, "Piano roll title");

            collapse = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = "⌄", VerticalAlignment = VerticalAlignment.Center }, "Collapse piano roll", "Collapse or expand the piano roll"));
            collapse.Click += (s, e) => ToggleCollapsed();
            close = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = "✕", VerticalAlignment = VerticalAlignment.Center }, "Close piano roll", "Close the piano roll"));
            close.Click += (s, e) => Close();
            editor = StudioButtons.KeepFocus(new Button { Content = "Clip tab", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            ToolTip.SetTip(editor, "Edit this clip in the Clip tab (Return)");
            AutomationProperties.SetName(editor, "Edit in the Clip tab");
            editor.Click += (s, e) => { if (clip != null) ClipEditorRequested?.Invoke(clip); };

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
                Height = 6,
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeNorthSouth),
                Child = gripPill,
            };
            ToolTip.SetTip(grip, "Drag up or down to resize the piano roll · double-click to collapse or expand");
            AutomationProperties.SetName(grip, "Resize piano roll");
            grip.PointerEntered += (s, e) => UpdateGripVisual(hover: true);
            grip.PointerExited += (s, e) => UpdateGripVisual(hover: false);
            grip.PointerPressed += GripPressed;
            grip.PointerMoved += GripMoved;
            grip.PointerReleased += GripReleased;
            SetDock(grip, Dock.Top);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { editor, collapse, close } };
            var bar = new DockPanel { Height = 30, Background = StudioTokens.SurfacePanelBrush, LastChildFill = true };
            bar.PointerPressed += (s, e) =>
            {
                if (e.ClickCount == 2 && e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed)
                {
                    ToggleCollapsed();
                    e.Handled = true;
                }
            };
            SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(title);
            SetDock(bar, Dock.Top);
            Children.Add(grip);
            Children.Add(bar);
            Children.Add(roll);
            // UX19 (A-007): the note grid keeps TrackerRoll.MinGridHeight: when toolbar, ruler and lanes leave it less, the panel grows (unless collapsed or custom-sized by dragging).
            roll.LayoutUpdated += (s, e) => Grow();
        }

        const double GrowLimit = 720;
        bool growPosted, scrollPosted;

        void UpdateGripVisual(bool hover)
        {
            bool active = hover || gripDragging;
            grip.BorderBrush = active ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            gripPill.Background = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
        }

        void GripPressed(object sender, Avalonia.Input.PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                ToggleCollapsed();
                e.Handled = true;
                return;
            }
            if (Parent is not Visual parent) return;
            if (collapsed) SetCollapsed(false);
            gripDragging = true;
            userSized = true;
            gripStartHeight = Height;
            gripStartY = e.GetPosition(parent).Y;
            e.Pointer.Capture(grip);
            UpdateGripVisual(hover: true);
            e.Handled = true;
        }

        void GripMoved(object sender, Avalonia.Input.PointerEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip) || Parent is not Visual parent) return;
            double max = parent.Bounds.Height > 220 ? Math.Max(MinPanelHeight, parent.Bounds.Height - 100) : GrowLimit;
            double next = Math.Clamp(gripStartHeight + (gripStartY - e.GetPosition(parent).Y), MinPanelHeight, max);
            expandedHeight = next;
            Height = next;
        }

        void GripReleased(object sender, Avalonia.Input.PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip)) return;
            gripDragging = false;
            e.Pointer.Capture(null);
            UpdateGripVisual(hover: grip.IsPointerOver);
            e.Handled = true;
        }

        public bool IsCollapsed => collapsed;
        public Border Grip => grip;
        public Button CollapseButton => collapse;

        public void ToggleCollapsed() => SetCollapsed(!collapsed);

        public void SetCollapsed(bool value)
        {
            if (collapsed == value) return;
            if (value && Height > CollapsedHeight) expandedHeight = Height;
            collapsed = value;
            roll.IsVisible = !collapsed;
            Height = collapsed ? CollapsedHeight : Math.Max(MinPanelHeight, expandedHeight);
            collapse.Content = collapsed ? "⌃" : "⌄";
            AutomationProperties.SetName(collapse, collapsed ? "Expand piano roll" : "Collapse piano roll");
            ToolTip.SetTip(collapse, collapsed ? "Expand the piano roll" : "Collapse the piano roll");
            if (!collapsed) ScrollWhenSized();
        }

        void Grow()
        {
            if (!IsVisible || collapsed || userSized || roll.Roll == null || growPosted || roll.Scroll.Bounds.Height <= 0 || Height >= GrowLimit) return;
            if (Deficit() <= 0.5) return;
            growPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                growPosted = false;
                double deficit = Deficit();
                if (IsVisible && !collapsed && !userSized && roll.Roll != null && roll.Scroll.Bounds.Height > 0 && deficit > 0.5)
                {
                    Height = Math.Min(GrowLimit, Height + Math.Ceiling(deficit));
                    expandedHeight = Height;
                }
            });
        }

        double Deficit() => Math.Max(roll.NeededHeight() - roll.Bounds.Height, TrackerRoll.MinGridHeight - roll.Scroll.Viewport.Height);

        // The grid scrolls to the clip's notes once the panel has its size.
        void ScrollWhenSized()
        {
            if (scrollPosted) return;
            scrollPosted = true;
            Dispatcher.UIThread.Post(() => { scrollPosted = false; if (IsVisible && !collapsed) roll.ScrollToNotes(); }, DispatcherPriority.Loaded);
        }

        /// <summary>The roll under the header (tests, hosts).</summary>
        public TrackerRoll Roll => roll;

        /// <summary>The clip the roll shows, or null when closed.</summary>
        public IClip Clip => IsVisible ? clip : null;

        public Button CloseButton => close;

        public Button EditorButton => editor;

        public string TitleText => title.Text;

        /// <summary>The clip editor was asked for (the Clip tab button).</summary>
        public event Action<IClip> ClipEditorRequested;

        /// <summary>Shows a clip's notes.</summary>
        public void Open(IClip p)
        {
            if (p == null) return;
            bool wasOpen = IsVisible;
            clip = p;
            if (collapsed) SetCollapsed(false);
            else if (!wasOpen) Height = userSized ? expandedHeight : DefaultHeight;
            IsVisible = true;
            title.Text = $"Piano roll · {p.Machine?.Name} · {p.Name}";
            roll.Show(p);
            roll.FocusRoll();
            ScrollWhenSized();
        }

        /// <summary>Hides the roll; it lets go of the song's clip.</summary>
        public void Close()
        {
            clip = null;
            IsVisible = false;
            roll.Show(null);
        }
    }
}
