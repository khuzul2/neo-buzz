// #371: Selected-notes inspector panel in the left sidebar (same width as Clip Box so switching
// never moves the grid). Shows Pitch, Length, Velocity (plus Chance and Repeat when supported),
// mixed values as "–", typing + Enter to set all, Up/Down arrows and vertical drag to nudge
// preserving differences, and Quantize / Slide / Select All / Delete — each edit in one undo step.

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
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Detail
{
    using Control = Avalonia.Controls.Control;

    internal sealed class NotesPanel : StackPanel
    {
        internal const string MixedMarker = "–";

        readonly ReBuzzCore core;
        readonly TextBlock countText;
        readonly TextBox pitchBox, lengthBox, velocityBox;
        readonly Button quantizeButton, selectAllButton, deleteButton;
        readonly ToggleButton slideButton;
        readonly DockPanel chanceRow, repeatRow;
        readonly TextBox chanceBox, repeatBox;

        PianoRoll roll;
        bool refreshing;

        public NotesPanel(ReBuzzCore core)
        {
            this.core = core;
            Spacing = 4;
            IsVisible = false;
            AutomationProperties.SetName(this, "Selected notes");

            var title = new TextBlock
            {
                Text = "Notes",
                FontWeight = FontWeight.SemiBold,
                FontSize = StudioTokens.FontBody,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            countText = new TextBlock
            {
                Text = "",
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(countText, Dock.Right);
            header.Children.Add(countText);
            header.Children.Add(title);

            var sectionLabel = new TextBlock
            {
                Text = "SELECTED NOTES",
                FontSize = StudioTokens.FontCaption,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 2),
            };

            pitchBox = MakeField("Note pitch",
                "Pitch of the selected notes (e.g. C3 or 60). Type and press Enter to set all; Up/Down or drag vertically to nudge",
                CommitPitch, NudgePitch, FormatPitchPreview, pixelsPerStep: 6);
            lengthBox = MakeField("Note length",
                "Length of the selected notes (e.g. 0.1.0, 1b, 4t). Type and press Enter to set all; Up/Down or drag vertically to nudge",
                CommitLength, NudgeLength, FormatLengthPreview, pixelsPerStep: 6);
            velocityBox = MakeField("Note velocity",
                "Velocity of the selected notes (1–127). Type and press Enter to set all; Up/Down or drag vertically to nudge",
                CommitVelocity, NudgeVelocity, FormatVelocityPreview, pixelsPerStep: 3);

            // #371: Chance and Repeat rows are shown only when the active note source supports them.
            chanceBox = MakeStubField("Note chance", "Note play chance (not supported by this note source)");
            repeatBox = MakeStubField("Note repeat", "Note repeat count (not supported by this note source)");
            chanceRow = FieldRow("Chance", chanceBox);
            repeatRow = FieldRow("Repeat", repeatBox);
            chanceRow.IsVisible = false;
            repeatRow.IsVisible = false;

            string mod = SessionView.ModName;
            quantizeButton = StudioButtons.KeepFocus(new Button { Content = "Quantize", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center });
            AutomationProperties.SetName(quantizeButton, "Quantize");
            ToolTip.SetTip(quantizeButton, "Quantize the selected notes to the grid (Q)");
            quantizeButton.Click += (s, e) => { roll?.Quantize(); roll?.Focus(); };

            slideButton = StudioButtons.KeepFocus(new ToggleButton { Content = "Slide", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center });
            AutomationProperties.SetName(slideButton, "Slide");
            ToolTip.SetTip(slideButton, "Slide: the selected notes glide into their pitch from the note before (L)");
            slideButton.Click += (s, e) => { roll?.ToggleSlide(); Refresh(); roll?.Focus(); };

            selectAllButton = StudioButtons.KeepFocus(new Button { Content = "Select All", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center });
            AutomationProperties.SetName(selectAllButton, "Select All");
            ToolTip.SetTip(selectAllButton, $"Select every note ({mod}+A)");
            selectAllButton.Click += (s, e) => { roll?.SelectAll(); roll?.Focus(); };

            deleteButton = StudioButtons.KeepFocus(new Button { Content = "Delete", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center });
            AutomationProperties.SetName(deleteButton, "Delete");
            ToolTip.SetTip(deleteButton, "Delete the selected notes (Delete)");
            deleteButton.Click += (s, e) => { roll?.DeleteSelected(); roll?.Focus(); };

            var actions = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(0, 8, 0, 0),
                Children = { quantizeButton, slideButton, selectAllButton, deleteButton },
            };

            Children.Add(header);
            Children.Add(sectionLabel);
            Children.Add(FieldRow("Pitch", pitchBox));
            Children.Add(FieldRow("Length", lengthBox));
            Children.Add(FieldRow("Velocity", velocityBox));
            Children.Add(chanceRow);
            Children.Add(repeatRow);
            Children.Add(actions);
        }

        internal TextBox PitchBox => pitchBox;
        internal TextBox LengthBox => lengthBox;
        internal TextBox VelocityBox => velocityBox;
        internal TextBox ChanceBox => chanceBox;
        internal TextBox RepeatBox => repeatBox;
        internal Button QuantizeButton => quantizeButton;
        internal ToggleButton SlideButton => slideButton;
        internal Button SelectAllButton => selectAllButton;
        internal Button DeleteButton => deleteButton;
        internal TextBlock CountText => countText;

        /// <summary>Whether the current note source supports per-note Chance (false for current ClipNote sources).</summary>
        internal bool SupportsChance => false;

        /// <summary>Whether the current note source supports per-note Repeat (false for current ClipNote sources).</summary>
        internal bool SupportsRepeat => false;

        internal void Bind(PianoRoll target)
        {
            roll = target;
            Refresh();
        }

        internal void Refresh()
        {
            if (roll == null || roll.Selection.Count == 0)
            {
                countText.Text = "";
                return;
            }
            var sel = SelectedNotes();
            if (sel.Count == 0) return;

            refreshing = true;
            try
            {
                countText.Text = sel.Count == 1 ? "1 note" : $"{sel.Count} notes";

                int p0 = sel[0].Note;
                bool samePitch = sel.All(n => n.Note == p0);
                if (!pitchBox.IsFocused) pitchBox.Text = samePitch ? ClipNotes.Name(p0) : MixedMarker;

                int d0 = sel[0].Duration;
                bool sameLen = sel.All(n => n.Duration == d0);
                if (!lengthBox.IsFocused) lengthBox.Text = sameLen ? FormatDuration(d0) : MixedMarker;

                int v0 = sel[0].Velocity;
                bool sameVel = sel.All(n => n.Velocity == v0);
                if (!velocityBox.IsFocused) velocityBox.Text = sameVel ? v0.ToString(CultureInfo.InvariantCulture) : MixedMarker;

                chanceRow.IsVisible = SupportsChance;
                repeatRow.IsVisible = SupportsRepeat;

                slideButton.IsVisible = roll.CanSlide;
                if (roll.CanSlide)
                {
                    bool allSlide = sel.All(n => n.Slide);
                    bool anySlide = sel.Any(n => n.Slide);
                    slideButton.IsChecked = allSlide ? true : anySlide ? null : false;
                }
            }
            finally
            {
                refreshing = false;
            }
        }

        List<ClipNote> SelectedNotes()
        {
            if (roll == null) return new List<ClipNote>();
            var notes = roll.Notes;
            return roll.Selection.OrderBy(i => i).Where(i => i >= 0 && i < notes.Count).Select(i => notes[i]).ToList();
        }

        int TicksPerBeat => Math.Max(1, core?.TPB ?? 4);
        int BeatsPerBar => Math.Max(1, core?.Session?.BeatsPerBar ?? 4);

        string FormatDuration(int units)
        {
            if (units % ClipNotes.TimeBase == 0)
                return ClipBoxEdits.FormatLength(units / ClipNotes.TimeBase, TicksPerBeat, BeatsPerBar);
            double ticks = units / (double)ClipNotes.TimeBase;
            return ticks.ToString("0.##", CultureInfo.InvariantCulture) + "t";
        }

        bool TryParseDuration(string text, out int units)
        {
            units = 0;
            text = text?.Trim() ?? "";
            if (text.Length == 0 || text == MixedMarker) return false;
            if (text.EndsWith("t", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(text[..^1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dt) && dt > 0)
            {
                units = Math.Max(ClipNotes.MinDuration, (int)Math.Round(dt * ClipNotes.TimeBase));
                return true;
            }
            if (ClipBoxEdits.TryParseLength(text, TicksPerBeat, BeatsPerBar, out int ticks))
            {
                units = Math.Max(ClipNotes.MinDuration, ticks * ClipNotes.TimeBase);
                return true;
            }
            return false;
        }

        static bool TryParsePitch(string text, out int midi)
        {
            midi = 0;
            text = text?.Trim() ?? "";
            if (text.Length == 0 || text == MixedMarker) return false;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
            {
                if (num < 0 || num > 127) return false;
                midi = num;
                return true;
            }
            // Match against the active note naming convention (e.g. C3 = 60 or C4 = 60).
            for (int n = 0; n <= 127; n++)
            {
                if (string.Equals(ClipNotes.Name(n), text, StringComparison.OrdinalIgnoreCase))
                {
                    midi = n;
                    return true;
                }
            }
            // Also accept flat spellings like Db3, Eb4, Bb2 by mapping to sharp equivalent.
            if (text.Length >= 3 && (text[1] == 'b' || text[1] == 'B'))
            {
                string sharp = char.ToUpperInvariant(text[0]) switch
                {
                    'D' => "C#",
                    'E' => "D#",
                    'G' => "F#",
                    'A' => "G#",
                    'B' => "A#",
                    _ => null,
                };
                if (sharp != null)
                {
                    string alt = sharp + text[2..];
                    for (int n = 0; n <= 127; n++)
                    {
                        if (string.Equals(ClipNotes.Name(n), alt, StringComparison.OrdinalIgnoreCase))
                        {
                            midi = n;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        // ---- Absolute commits (type + Enter)

        void CommitPitch()
        {
            if (refreshing || roll == null) return;
            var from = SelectedNotes();
            if (from.Count == 0 || !TryParsePitch(pitchBox.Text, out int midi)) { Refresh(); return; }
            var to = from.Select(n => n with { Note = midi }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        void CommitLength()
        {
            if (refreshing || roll == null) return;
            var from = SelectedNotes();
            if (from.Count == 0 || !TryParseDuration(lengthBox.Text, out int dur)) { Refresh(); return; }
            int clipLen = roll.Source.Length;
            var to = from.Select(n => n with { Duration = Math.Clamp(dur, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, clipLen - n.Time)) }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        void CommitVelocity()
        {
            if (refreshing || roll == null) return;
            var from = SelectedNotes();
            if (from.Count == 0 || !int.TryParse(velocityBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int vel)) { Refresh(); return; }
            vel = Math.Clamp(vel, 1, 127);
            var to = from.Select(n => n with { Velocity = vel }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        // ---- Relative nudges (Up/Down arrows or vertical drag), preserving differences in one undo step

        void NudgePitch(List<ClipNote> from, int steps, bool coarse)
        {
            if (roll == null || from.Count == 0 || steps == 0) return;
            int delta = steps * (coarse ? 12 : 1);
            var to = from.Select(n => n with { Note = Math.Clamp(n.Note + delta, 0, 127) }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        void NudgeLength(List<ClipNote> from, int steps, bool coarse)
        {
            if (roll == null || from.Count == 0 || steps == 0) return;
            int unit = roll.Grid > 1 ? roll.Grid : ClipNotes.TimeBase;
            int delta = steps * (coarse ? unit * 4 : unit);
            int clipLen = roll.Source.Length;
            var to = from.Select(n => n with { Duration = Math.Clamp(n.Duration + delta, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, clipLen - n.Time)) }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        void NudgeVelocity(List<ClipNote> from, int steps, bool coarse)
        {
            if (roll == null || from.Count == 0 || steps == 0) return;
            int delta = steps * (coarse ? 10 : 1);
            var to = from.Select(n => n with { Velocity = Math.Clamp(n.Velocity + delta, 1, 127) }).ToList();
            if (!from.SequenceEqual(to)) roll.ApplyEdit(from, to);
            Refresh();
        }

        string FormatPitchPreview(List<ClipNote> from, int steps, bool coarse)
        {
            int delta = steps * (coarse ? 12 : 1);
            var next = from.Select(n => Math.Clamp(n.Note + delta, 0, 127)).Distinct().ToList();
            return next.Count == 1 ? ClipNotes.Name(next[0]) : MixedMarker;
        }

        string FormatLengthPreview(List<ClipNote> from, int steps, bool coarse)
        {
            if (roll == null) return MixedMarker;
            int unit = roll.Grid > 1 ? roll.Grid : ClipNotes.TimeBase;
            int delta = steps * (coarse ? unit * 4 : unit);
            int clipLen = roll.Source.Length;
            var next = from.Select(n => Math.Clamp(n.Duration + delta, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, clipLen - n.Time))).Distinct().ToList();
            return next.Count == 1 ? FormatDuration(next[0]) : MixedMarker;
        }

        string FormatVelocityPreview(List<ClipNote> from, int steps, bool coarse)
        {
            int delta = steps * (coarse ? 10 : 1);
            var next = from.Select(n => Math.Clamp(n.Velocity + delta, 1, 127)).Distinct().ToList();
            return next.Count == 1 ? next[0].ToString(CultureInfo.InvariantCulture) : MixedMarker;
        }

        // ---- Field construction with Enter commit, Up/Down nudge, and vertical pointer drag nudge

        TextBox MakeField(
            string name,
            string tip,
            Action commit,
            Action<List<ClipNote>, int, bool> nudge,
            Func<List<ClipNote>, int, bool, string> preview,
            double pixelsPerStep)
        {
            var box = new TextBox
            {
                Width = 96,
                MinHeight = 24,
                FontSize = StudioTokens.FontBody,
                Padding = new Thickness(4, 2, 4, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(box, name);
            ToolTip.SetTip(box, tip);

            box.AddHandler(KeyDownEvent, (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    commit();
                    roll?.Focus();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    Refresh();
                    roll?.Focus();
                    e.Handled = true;
                }
                else if (e.Key is Key.Up or Key.Down)
                {
                    var from = SelectedNotes();
                    if (from.Count > 0)
                    {
                        bool coarse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                        nudge(from, e.Key == Key.Up ? 1 : -1, coarse);
                    }
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);

            double pressY = 0;
            bool dragging = false;
            int lastSteps = 0;
            bool dragCoarse = false;
            List<ClipNote> dragFrom = null;

            box.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
                pressY = e.GetPosition(box).Y;
                dragging = false;
                lastSteps = 0;
                dragCoarse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                dragFrom = SelectedNotes();
            }, RoutingStrategies.Tunnel);

            box.AddHandler(PointerMovedEvent, (s, e) =>
            {
                if (dragFrom == null || dragFrom.Count == 0) return;
                if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
                double dy = pressY - e.GetPosition(box).Y;
                if (!dragging)
                {
                    if (Math.Abs(dy) < 4) return;
                    dragging = true;
                    e.Pointer.Capture(box);
                }
                dragCoarse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                int steps = (int)Math.Round(dy / pixelsPerStep);
                if (steps != lastSteps)
                {
                    lastSteps = steps;
                    refreshing = true;
                    try { box.Text = preview(dragFrom, steps, dragCoarse); }
                    finally { refreshing = false; }
                }
                e.Handled = true;
            }, RoutingStrategies.Tunnel);

            void FinishDrag(bool apply)
            {
                if (dragFrom == null) return;
                var from = dragFrom;
                bool wasDragging = dragging;
                int steps = lastSteps;
                bool coarse = dragCoarse;
                dragFrom = null;
                dragging = false;
                lastSteps = 0;
                if (wasDragging)
                {
                    if (apply && steps != 0) nudge(from, steps, coarse);
                    else Refresh();
                }
            }

            box.AddHandler(PointerReleasedEvent, (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                bool wasDragging = dragging;
                FinishDrag(apply: true);
                if (wasDragging) e.Handled = true;
            }, RoutingStrategies.Tunnel);

            box.AddHandler(PointerCaptureLostEvent, (s, e) =>
            {
                if (ReferenceEquals(e.Source, box)) FinishDrag(apply: false);
            }, RoutingStrategies.Tunnel);

            return box;
        }

        static TextBox MakeStubField(string name, string tip)
        {
            var box = new TextBox
            {
                Width = 96,
                MinHeight = 24,
                FontSize = StudioTokens.FontBody,
                Padding = new Thickness(4, 2, 4, 2),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = false,
            };
            AutomationProperties.SetName(box, name);
            ToolTip.SetTip(box, tip);
            return box;
        }

        static DockPanel FieldRow(string labelText, Control control)
        {
            var label = new TextBlock
            {
                Text = labelText,
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 66,
            };
            var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 1, 0, 1) };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            DockPanel.SetDock(control, Dock.Left);
            row.Children.Add(control);
            return row;
        }
    }
}
