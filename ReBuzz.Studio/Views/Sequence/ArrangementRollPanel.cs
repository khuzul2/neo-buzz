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

        readonly TrackerRoll roll;
        readonly TextBlock title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), FontSize = StudioTokens.FontBody, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        readonly Button close, editor;
        IClip clip;

        public ArrangementRollPanel(ReBuzzCore core)
        {
            roll = new TrackerRoll(core, songOnly: true);
            Height = DefaultHeight;
            Background = StudioTokens.SurfaceViewBrush;
            AutomationProperties.SetName(this, "Piano roll panel");
            title.Foreground = StudioTokens.TextPrimaryBrush;
            AutomationProperties.SetName(title, "Piano roll title");

            close = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = "✕", VerticalAlignment = VerticalAlignment.Center }, "Close piano roll", "Close the piano roll"));
            close.Click += (s, e) => Close();
            editor = StudioButtons.KeepFocus(new Button { Content = "Clip tab", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            ToolTip.SetTip(editor, "Edit this clip in the Clip tab (Return)");
            AutomationProperties.SetName(editor, "Edit in the Clip tab");
            editor.Click += (s, e) => { if (clip != null) ClipEditorRequested?.Invoke(clip); };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { editor, close } };
            var bar = new DockPanel { Height = 30, Background = StudioTokens.SurfacePanelBrush, LastChildFill = true };
            SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(title);
            SetDock(bar, Dock.Top);
            var border = new Border { Height = 1, Background = StudioTokens.SurfaceBorderBrush };
            SetDock(border, Dock.Top);
            Children.Add(border);
            Children.Add(bar);
            Children.Add(roll);
            // UX19 (A-007): the note grid keeps TrackerRoll.MinGridHeight: when toolbar, ruler and lanes leave it less, the panel grows.
            roll.LayoutUpdated += (s, e) => Grow();
        }

        const double GrowLimit = 720;
        bool growPosted, scrollPosted;

        void Grow()
        {
            if (!IsVisible || roll.Roll == null || growPosted || roll.Scroll.Bounds.Height <= 0 || Height >= GrowLimit) return;
            if (Deficit() <= 0.5) return;
            growPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                growPosted = false;
                double deficit = Deficit();
                if (IsVisible && roll.Roll != null && roll.Scroll.Bounds.Height > 0 && deficit > 0.5) Height = Math.Min(GrowLimit, Height + Math.Ceiling(deficit));
            });
        }

        double Deficit() => Math.Max(roll.NeededHeight() - roll.Bounds.Height, TrackerRoll.MinGridHeight - roll.Scroll.Viewport.Height);

        // The grid scrolls to the clip's notes once the panel has its size.
        void ScrollWhenSized()
        {
            if (scrollPosted) return;
            scrollPosted = true;
            Dispatcher.UIThread.Post(() => { scrollPosted = false; if (IsVisible) roll.ScrollToNotes(); }, DispatcherPriority.Loaded);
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
            if (!wasOpen) Height = DefaultHeight;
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
