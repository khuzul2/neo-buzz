// Fork (docs/specs/studio-mvp.md S5): the Session View's cells, ported from the WPF view's
// SessionCells.cs: clip slots, scene buttons, track headers, chips (mute, solo, arm) and flat buttons.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class SessionView
    {
        static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);

        static bool IsLeft(PointerPressedEventArgs e, Visual relativeTo) => e.GetCurrentPoint(relativeTo).Properties.IsLeftButtonPressed;

        /// <summary>
        /// One slot of the grid. A clip shows its clip name on its colour; its ▶ area launches
        /// on press (and releases on release, for Gate and Repeat clips), the rest selects
        /// (double-click edits, drag moves within the track). Clips with launch settings show
        /// them in short on the right (0.5). An empty slot has a small stop button for its
        /// track (a record button on an armed track); double-click creates a clip.
        /// </summary>
        internal sealed class SlotCell : Border
        {
            const double DragThreshold = 4;
            /// <summary>The stop square an empty slot draws, in points (UX16: it was 5).</summary>
            internal const double StopSquare = 8;

            readonly SessionView view;
            readonly Border progress;
            readonly Border chip;
            readonly TextBlock glyph;
            readonly TextBlock label;
            readonly TextBlock flags;
            readonly Audio.RecordingWave liveWave;   // NA4b: the growing waveform of a take being recorded
            readonly Audio.AudioSlotWave wave;        // NA3: an audio clip's mini waveform
            readonly SlotCurve curve;                 // EV1: the track's chosen envelope, read only
            readonly Control stopButton;      // empty slot: stops the track
            readonly Control recordButton;    // empty slot of an armed track: records a take (0.7)
            readonly bool isAudioClip;
            Point? pressPoint;
            bool dragging;

            public int Track { get; }
            public int Scene { get; }
            public ISequence Sequence { get; }
            public IClip Clip { get; }

            /// <summary>The ▶ area (tests press it).</summary>
            internal Control LaunchArea { get; }

            /// <summary>The empty slot's stop target (the whole slot) and the square drawn in it (tests).</summary>
            internal Control StopTarget => stopButton;
            internal Control StopMark => (stopButton as Border)?.Child as Control;

            /// <summary>The empty slot's ● (tests press it).</summary>
            internal Control RecordButton => recordButton;

            public SlotCell(SessionView view, int track, int scene, ISequence sequence, IClip clip, string midiText,
                            SessionDocument.ClipSettings settings = null)
            {
                this.view = view;
                Track = track;
                Scene = scene;
                Sequence = sequence;
                Clip = clip;
                isAudioClip = settings?.Audio != null;

                Margin = new Thickness(0, 0, Gap, Gap);
                BorderThickness = new Thickness(2);      // fork (ux-overhaul.md §3.1): a 2 pt outline for the state and the selection
                Background = SessionPalette.Empty;
                ToolTip.SetTip(this, Tip(view, clip, midiText, settings));

                progress = new Border
                {
                    Background = SessionPalette.Progress,
                    Height = 3,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Width = 0,
                    IsHitTestVisible = false
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // NA3: an audio clip's slot shows its waveform (from the peak cache, warped, times the gain), behind the rest.
                if (clip != null && settings?.Audio != null && view.layout.ViewOf(clip) is { } audioView)
                {
                    wave = new Audio.AudioSlotWave(audioView, clip.Length / (double)Math.Max(1, view.buzz.TPB)) { LowerHalf = true };
                    Grid.SetColumnSpan(wave, 3);
                    grid.Children.Add(wave);
                }

                if (clip != null && view.CurveKey(sequence?.Machine) is { } curveKey && SlotCurve.For(clip, curveKey) is { } slotCurve)
                {
                    curve = slotCurve;
                    Grid.SetColumnSpan(curve, 3);
                    grid.Children.Add(curve);
                }

                if (clip != null && settings?.Audio != null)
                {
                    liveWave = new Audio.RecordingWave { IsVisible = false, LowerHalf = true };
                    Grid.SetColumnSpan(liveWave, 3);
                    grid.Children.Add(liveWave);
                }

                if (clip != null)
                {
                    glyph = new TextBlock { Text = "▶", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                    // A dark chip under the glyph while the slot has a state (ux-overhaul.md §3.1): the state colour reads on any clip colour.
                    chip = new Border { Margin = new Thickness(2), CornerRadius = new CornerRadius(3), Background = SessionPalette.Transparent, Child = glyph, IsHitTestVisible = false };
                    var launchArea = new Border { Background = SessionPalette.Transparent, Cursor = Hand, Child = chip };
                    // Press launches; the release (button up, or the capture lost) is the clip's release.
                    bool held = false;
                    launchArea.PointerPressed += (s, e) =>
                    {
                        if (!IsLeft(e, launchArea)) return;
                        view.LaunchSlot(this);
                        e.Pointer.Capture(launchArea);
                        held = true;
                        e.Handled = true;
                    };
                    void Release()
                    {
                        if (!held) return;
                        held = false;
                        view.ReleaseSlot(this);
                    }
                    launchArea.PointerReleased += (s, e) =>
                    {
                        if (e.InitialPressMouseButton != MouseButton.Left) return;
                        Release();
                        e.Handled = true;
                    };
                    launchArea.PointerCaptureLost += (s, e) => Release();
                    Grid.SetColumn(launchArea, 0);
                    grid.Children.Add(launchArea);
                    LaunchArea = launchArea;

                    string marks = Flags(settings);
                    if (marks.Length > 0)
                    {
                        flags = new TextBlock
                        {
                            Text = marks,
                            FontSize = 11,
                            Margin = new Thickness(0, 0, 4, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Opacity = 0.75,
                            IsHitTestVisible = false
                        };
                        Grid.SetColumn(flags, 2);
                        grid.Children.Add(flags);
                    }

                    label = new TextBlock
                    {
                        Text = (settings?.Audio != null ? "∿ " : "") + clip.Name,         // 1.0: an audio clip
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        IsHitTestVisible = false
                    };
                    // FU2b: with a curve in the slot the name sits in the slot's top line and the curve has the band under it: both read.
                    if (curve != null)
                    {
                        label.VerticalAlignment = VerticalAlignment.Top;
                        label.FontSize = 11;
                        label.Margin = new Thickness(0, -1, 4, 0);
                    }
                    Grid.SetColumn(label, 1);
                    grid.Children.Add(label);
                }
                else
                {
                    // UX16 (A-110): the whole slot stops the track (the target was a 13 pt box), with an 8 pt square drawn in it.
                    var stop = new Border
                    {
                        Background = SessionPalette.Transparent,
                        Margin = new Thickness(-BorderThickness.Left),      // out to the slot's edge: the outline is part of the target
                        Cursor = Hand,
                        Child = new Border { Width = StopSquare, Height = StopSquare, Background = SessionPalette.DimText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }
                    };
                    ToolTip.SetTip(stop, "Stop this track");
                    stop.PointerPressed += (s, e) =>
                    {
                        // A double-click goes on to the slot: it makes a clip (the first press has stopped the track already).
                        if (!IsLeft(e, stop) || e.ClickCount > 1) return;
                        view.Select(Track, Scene);
                        view.StopTrack(Track);
                        e.Handled = true;
                    };
                    Grid.SetColumnSpan(stop, 3);
                    grid.Children.Add(stop);
                    stopButton = stop;

                    var record = new Border
                    {
                        Width = StudioTokens.HitTarget,
                        Height = StudioTokens.HitTarget,
                        Background = SessionPalette.Header,
                        Cursor = Hand,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsVisible = false,
                        Child = new Ellipse { Width = 7, Height = 7, Fill = SessionPalette.Record, IsHitTestVisible = false }
                    };
                    ToolTip.SetTip(record, "Record a take here (the track is armed): a new clip, recording what you play\n" +
                                           "from the next launch point (⚙: record length, count-in, metronome)");
                    record.PointerPressed += (s, e) =>
                    {
                        if (!IsLeft(e, record)) return;
                        view.RecordInto(this);
                        e.Handled = true;
                    };
                    Grid.SetColumnSpan(record, 3);
                    grid.Children.Add(record);
                    recordButton = record;
                }

                Grid.SetColumnSpan(progress, 3);
                grid.Children.Add(progress);
                Child = grid;

                PointerPressed += OnPressed;
                PointerMoved += OnMoved;
                PointerReleased += OnReleased;
                PointerCaptureLost += (s, e) => EndDrag(null, false);
            }

            static string Tip(SessionView view, IClip clip, string midiText, SessionDocument.ClipSettings settings)
            {
                // Fork (ux-overhaul.md §2): its length in bars and beats (it was ticks).
                string tip = clip != null
                    ? $"{clip.Name} ({Shell.TimeText.Length(clip.Length, view.buzz.TPB, view.session.BeatsPerBar)})\n▶ launches · double-click edits · drag moves ({ModName} copies) · right-click for more"
                    : "Empty slot\n■ stops the track · double-click creates a clip · right-click for more";
                if (clip != null && settings != null && !settings.IsDefault)
                    tip += "\n" + Summary(view, settings);
                return midiText == null ? tip : tip + "\n" + midiText;
            }

            /// <summary>Short marks for non-default clip settings: G T R (mode), L (legato), 1× (no loop), v (velocity), ◆ (markers), q (quantization), → (follow action).</summary>
            internal static string Flags(SessionDocument.ClipSettings c)
            {
                if (c == null || c.IsDefault) return "";
                var parts = new List<string>();
                if (c.Mode != nameof(ClipLaunchMode.Trigger) && c.Mode.Length > 0) parts.Add(c.Mode.Substring(0, 1));
                if (c.Legato) parts.Add("L");
                if (!c.Loop) parts.Add("1×");
                if (c.Start != 0 || c.LoopStart != 0 || c.LoopEnd != 0) parts.Add("◆");
                if (c.Velocity != 0) parts.Add("v");
                if (c.Quantization != SessionDocument.ClipSettings.GlobalQuantization) parts.Add("q");
                if (c.Follow?.On == true) parts.Add("→");
                return string.Join(" ", parts);
            }

            static string Summary(SessionView view, SessionDocument.ClipSettings c)
            {
                string Place(int t) => Shell.TimeText.Position(t, view.buzz.TPB, view.session.BeatsPerBar);
                var parts = new List<string> { c.Mode };
                if (c.Quantization != SessionDocument.ClipSettings.GlobalQuantization)
                {
                    int i = Array.FindIndex(ClipPanel.Quantizations, q => q.Value == c.Quantization);
                    parts.Add("quantize " + (i >= 0 ? ClipPanel.Quantizations[i].Label : c.Quantization));
                }
                if (c.Legato) parts.Add("legato");
                parts.Add(c.Loop ? "loop" : "one shot");
                if (c.Start != 0 || c.LoopStart != 0 || c.LoopEnd != 0)
                    parts.Add($"start {Place(c.Start)}, loop {Place(c.LoopStart)}–{(c.LoopEnd == 0 ? "end" : Place(c.LoopEnd))}");
                if (c.Velocity != 0) parts.Add($"velocity {c.Velocity}%");
                string text = "Clip: " + string.Join(" · ", parts);
                if (c.Audio is { } a)
                    text += $"\nAudio: wave {a.Wave + 1:X2} · {a.Bpm:0.##} BPM · {a.Warp}";
                if (c.Follow?.On == true) text += "\nFollow action: " + FollowSummary(c.Follow, true);
                return text;
            }

            /// <summary>"Next 70% / Other 30%, after 2 loops" (0.6).</summary>
            internal static string FollowSummary(SessionDocument.FollowSettings f, bool clip)
            {
                string Name(string action, int jump)
                {
                    int i = Array.FindIndex(ClipPanel.FollowEditor.Actions, x => x.Value == action);
                    string label = i >= 0 ? ClipPanel.FollowEditor.Actions[i].Label : action;
                    return action == "Jump" && jump >= 0 ? $"{label} to {jump + 1}" : label;
                }
                string actions = f.ChanceA >= 100 ? Name(f.A, f.JumpA)
                    : f.ChanceA <= 0 ? Name(f.B, f.JumpB)
                    : $"{Name(f.A, f.JumpA)} {f.ChanceA}% / {Name(f.B, f.JumpB)} {100 - f.ChanceA}%";
                string when = clip && f.Linked
                    ? (f.Multiplier > 1 ? $"after {f.Multiplier} loops" : "at the end")
                    : $"after {f.Time}";
                return actions + ", " + when;
            }

            // EV1: a clip with no curve yet draws one when its first envelope column appears.
            protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnAttachedToVisualTree(e);
                if (Clip != null && curve == null) Clip.ColumnAdded += OnColumnAdded;
            }

            protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
            {
                if (Clip != null) Clip.ColumnAdded -= OnColumnAdded;
                base.OnDetachedFromVisualTree(e);
            }

            void OnColumnAdded(IClipColumn c) => Avalonia.Threading.Dispatcher.UIThread.Post(view.RebuildWhenSeen);

            void OnPressed(object sender, PointerPressedEventArgs e)
            {
                if (!IsLeft(e, this)) return;
                view.Select(Track, Scene);
                if (e.ClickCount == 2)
                {
                    // EV1: a double click on the mini curve opens the clip's lane in the Detail panel.
                    var at = e.GetPosition(this);
                    if (curve != null && at.Y >= Bounds.Height - SlotCurve.Height - 5 && curve.DistanceAt(at.X, at.Y - (Bounds.Height - SlotCurve.Height - 5)) < 8
                        && Detail.EnvelopeOpener.Open?.Invoke(Clip, curve.Key) == true) { e.Handled = true; return; }
                    view.SlotDoubleClicked(this, Normalize(e.KeyModifiers));
                }
                else if (Clip != null)
                {
                    pressPoint = e.GetPosition(view);
                    e.Pointer.Capture(this);
                }
                e.Handled = true;
            }

            void OnMoved(object sender, PointerEventArgs e)
            {
                if (pressPoint is not Point start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                var p = e.GetPosition(view);
                if (!dragging && (Math.Abs(p.X - start.X) > DragThreshold || Math.Abs(p.Y - start.Y) > DragThreshold))
                    dragging = true;
                if (dragging)
                    view.DragOver(this, p);
            }

            void OnReleased(object sender, PointerReleasedEventArgs e)
            {
                if (e.InitialPressMouseButton == MouseButton.Right)
                {
                    view.ShowSlotMenu(this);
                    e.Handled = true;
                    return;
                }
                if (pressPoint == null) return;
                EndDrag(e.GetPosition(view), Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control));
                e.Handled = true;
            }

            void EndDrag(Point? drop, bool copy)
            {
                bool wasDragging = dragging;
                pressPoint = null;
                dragging = false;
                if (wasDragging)
                    view.EndDrag(this, drop, copy);
            }

            bool lastInit;
            bool lastHover;
            bool lastArmed;
            int lastColorIndex = int.MinValue;
            ClipState lastState = (ClipState)(-1);
            bool lastRecording;
            bool lastBlink;
            IBrush lastBorder;
            string lastLabel;
            int lastPos = int.MinValue;
            int lastLen = -1;
            double lastWidth = -1;

            public void Refresh(ISession session, bool blinkOn, IBrush border)
            {
                bool hover = IsPointerOver;
                if (Clip == null || Sequence == null)
                {
                    bool armed = Sequence != null && view.layout.IsArmedTrack(Sequence);
                    if (lastInit && lastHover == hover && lastArmed == armed && ReferenceEquals(lastBorder, border))
                        return;
                    lastInit = true;
                    lastHover = hover;
                    lastArmed = armed;
                    lastBorder = border;
                    Background = hover ? SessionPalette.EmptyHover : SessionPalette.Empty;
                    BorderBrush = border ?? SessionPalette.Transparent;
                    if (stopButton != null && recordButton != null)
                    {
                        stopButton.IsVisible = !armed;
                        recordButton.IsVisible = armed;
                    }
                    return;
                }

                int colorIndex = ClipColors.Get(Clip);
                var state = view.layout.SlotState(Sequence, Clip, Track, Scene);   // only the slot it plays from
                bool recording = view.layout.IsRecordingInto(Sequence, Clip);
                bool waitingState = state == ClipState.Queued || state == ClipState.Stopping || (recording && state != ClipState.Playing);
                bool effectiveBlink = waitingState && blinkOn;
                string shown = (isAudioClip ? "∿ " : "") + Clip.Name;
                if (recording && view.layout.TakeNameOf(Sequence, Clip) is { } takeName) shown = takeName;

                bool visualChanged = !lastInit || lastHover != hover || lastColorIndex != colorIndex || lastState != state
                    || lastRecording != recording || lastBlink != effectiveBlink || !ReferenceEquals(lastBorder, border)
                    || !string.Equals(lastLabel, shown, StringComparison.Ordinal);

                if (visualChanged)
                {
                    lastInit = true;
                    lastHover = hover;
                    lastColorIndex = colorIndex;
                    lastState = state;
                    lastRecording = recording;
                    lastBlink = effectiveBlink;
                    lastBorder = border;
                    lastLabel = shown;

                    var color = SessionPalette.ColorBrush(colorIndex);
                    // Fork (ux-overhaul.md §3.1): a clip keeps its own fill in every state; its state is the chip under ▶ or ●,
                    // a 2 pt outline and the progress bar, in the reserved state colours. Waiting for the launch point blinks.
                    // P3h (decision 86): a clip with no colour of its own wears its machine's identity colour (not written into the song).
                    var background = color ?? SessionPalette.DefaultFill(Sequence.Machine);
                    if (hover) background = SessionPalette.Lighten(background, 0.1);
                    var text = SessionPalette.TextOn(background);

                    Background = background;
                    label.Foreground = text;
                    if (flags != null) flags.Foreground = text;
                    if (wave != null) wave.Foreground = WaveShade(background);
                    if (curve != null) curve.Foreground = text;
                    IBrush stateBrush = null;
                    bool waiting = false;
                    switch (state)
                    {
                        case ClipState.Playing:
                            stateBrush = SessionPalette.Playing;
                            break;
                        case ClipState.Queued:
                        case ClipState.Stopping:
                            stateBrush = SessionPalette.Playing;
                            waiting = true;
                            break;
                    }
                    // 0.7: a take waiting or recording, or the clip an armed track overdubs: red.
                    if (recording)
                    {
                        stateBrush = SessionPalette.Record;
                        waiting = state != ClipState.Playing;
                        if (glyph.Text != "●") glyph.Text = "●";
                    }
                    else if (glyph.Text != "▶")
                    {
                        glyph.Text = "▶";
                    }
                    // PL1: while a take records the slot shows its real name ("Voice take 1"; the record dot is the chip before it), not "∿ 00".
                    if (label.Text != shown) label.Text = shown;
                    bool lit = stateBrush != null && (!waiting || blinkOn);
                    chip.Background = stateBrush != null ? SessionPalette.StateChip : SessionPalette.Transparent;
                    glyph.Foreground = lit ? stateBrush : stateBrush != null ? SessionPalette.LabelText : text;
                    bool sounding = state == ClipState.Playing || state == ClipState.Stopping;
                    var finalBorder = border ?? (stateBrush != null && (sounding || lit) ? stateBrush : null);
                    BorderBrush = finalBorder ?? SessionPalette.Transparent;
                    progress.Background = recording ? SessionPalette.Record : SessionPalette.Progress;
                    ShownState = stateBrush == null ? "" : (recording ? "recording" : state.ToString().ToLowerInvariant()) + (waiting ? (lit ? " (on)" : " (off)") : "");
                }

                if (liveWave != null)
                {
                    var cap = recording ? view.layout.LiveCaptureOf(Sequence, Clip) : null;
                    if (liveWave.IsVisible != (cap != null)) liveWave.IsVisible = cap != null;
                    if (!ReferenceEquals(liveWave.Source, cap)) liveWave.Source = cap;
                    if (cap != null) liveWave.InvalidateVisual();
                }

                if (state == ClipState.Playing || state == ClipState.Stopping)
                {
                    int pos = session.GetClipPosition(Sequence);
                    int len = Math.Max(1, Clip.Length);
                    double bw = Bounds.Width;
                    if (pos != lastPos || len != lastLen || Math.Abs(bw - lastWidth) > 0.5)
                    {
                        lastPos = pos;
                        lastLen = len;
                        lastWidth = bw;
                        progress.Width = pos < 0 ? 0 : Math.Max(0, bw - 4) * (pos + 1) / len;
                        wave?.SetPosition(pos < 0 ? -1 : (double)pos / len);
                    }
                }
                else if (lastPos != -1)
                {
                    lastPos = -1;
                    lastLen = -1;
                    progress.Width = 0;
                    wave?.SetPosition(-1);
                }
            }

            /// <summary>What the slot shows now, for tests: its glyph and outline.</summary>
            internal string Glyph => glyph?.Text;
            internal Audio.AudioSlotWave Wave => wave;
            internal SlotCurve Curve => curve;
            /// <summary>The name the slot shows now (tests).</summary>
            internal string LabelText => label?.Text;
            internal Audio.RecordingWave LiveWave => liveWave;

            /// <summary>The waveform's colour: a darker shade of the clip's own colour at about 45% alpha, so it sits behind the name and the glyph, which stay at full contrast.</summary>
            static IBrush WaveShade(IBrush background) =>
                background is ISolidColorBrush c
                    ? SessionPalette.BrushOf(Color.FromArgb(115, (byte)(c.Color.R * 0.4), (byte)(c.Color.G * 0.4), (byte)(c.Color.B * 0.4)))
                    : SessionPalette.Text;
            internal IBrush Outline => BorderBrush;
            internal IBrush GlyphColour => glyph?.Foreground;
            internal IBrush ChipColour => chip?.Background;

            /// <summary>The state drawn now (tests): "", "playing", "queued (on)", "stopping (off)", "recording"…</summary>
            internal string ShownState { get; private set; } = "";
        }

        /// <summary>Scene launch button: colour strip, ▶ and name.</summary>
        internal sealed class SceneCell : Border
        {
            public int Scene { get; }

            public SceneCell(SessionView view, int scene, SessionDocument.Scene info, string midiText)
            {
                Scene = scene;
                Margin = new Thickness(0, 0, 0, Gap);
                BorderThickness = new Thickness(1);
                Background = SessionPalette.Scene;
                Cursor = Hand;
                string name = info?.Name;
                string settings = Settings(info);
                ToolTip.SetTip(this, $"Scene {scene + 1}: click launches the row" + (scene < 9 ? $" (key {scene + 1})" : "") +
                                     (settings.Length > 0 ? $"\nSets {settings} on its launch beat" : "") +
                                     "\nright-click for more (name, color, tempo, beats per bar)" + (midiText == null ? "" : "\n" + midiText));

                var strip = new Border { Width = 4, Background = SessionPalette.ColorBrush(info?.ColorIndex ?? -1) ?? SessionPalette.Transparent, IsHitTestVisible = false };
                var text = new TextBlock
                {
                    Text = "▶  " + (string.IsNullOrEmpty(name) ? (scene + 1).ToString() : name),
                    Margin = new Thickness(6, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = string.IsNullOrEmpty(name) ? SessionPalette.DimText : SessionPalette.Text,
                    IsHitTestVisible = false
                };
                var panel = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(strip, Dock.Left);
                panel.Children.Add(strip);
                if (settings.Length > 0)
                {
                    var tag = new TextBlock
                    {
                        Text = settings,
                        FontSize = 11,
                        Foreground = SessionPalette.DimText,
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    };
                    DockPanel.SetDock(tag, Dock.Right);
                    panel.Children.Add(tag);
                }
                panel.Children.Add(text);
                Child = panel;

                PointerEntered += (s, e) => Background = SessionPalette.SceneHover;
                PointerExited += (s, e) => Background = SessionPalette.Scene;
                PointerPressed += (s, e) =>
                {
                    if (!IsLeft(e, this)) return;
                    view.LaunchScene(Scene);
                    e.Handled = true;
                };
                PointerReleased += (s, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Right) return;
                    view.ShowSceneMenu(this);
                    e.Handled = true;
                };
            }

            public void Refresh(IBrush border) => BorderBrush = border ?? SessionPalette.Transparent;

            /// <summary>"140 BPM · 3/4" for a scene's tempo and beats per bar (0.5); "" for none.</summary>
            internal static string Settings(SessionDocument.Scene info)
            {
                if (info == null) return "";
                string tempo = info.Tempo > 0 ? $"{info.Tempo} BPM" : "";
                string beats = info.BeatsPerBar > 0 ? $"{info.BeatsPerBar}/4" : "";
                string text = tempo.Length > 0 && beats.Length > 0 ? tempo + " · " + beats : tempo + beats;
                if (info.Follow?.On == true) text = text.Length > 0 ? text + " · →" : "→";     // 0.6: a follow action
                return text;
            }
        }

        /// <summary>Track header: colour strip, machine name, arm, mute and solo.</summary>
        internal sealed class TrackHeader : Border
        {
            readonly SessionView view;
            readonly Chip mute;
            readonly Chip solo;
            readonly Chip arm;         // 0.7: record arm (tracks only)
            readonly Chip openGui;
            readonly TextBlock title;
            readonly Control chips;

            /// <summary>Whether mute, solo, arm and the rest are in the header (#371: only while the mixer is not shown).</summary>
            public void ShowChips(bool on) => chips.IsVisible = on;
            internal bool ChipsShown => chips.IsVisible;

            /// <summary>The name as drawn, and whether it is cut (tests: no track name is trimmed, UX16).</summary>
            internal TextBlock TitleText => title;

            public int Track { get; }
            public IMachine Machine { get; }
            /// <summary>Index of the return this header is for, or -1 for a track.</summary>
            public int Return { get; init; } = -1;

            internal Chip Arm => arm;
            internal Chip Mute => mute;
            internal Chip Solo => solo;
            internal Chip OpenGui => openGui;

            public TrackHeader(SessionView view, int track, IMachine machine, string name, int colorIndex)
            {
                this.view = view;
                Track = track;
                Machine = machine;
                Background = SessionPalette.Header;
                Margin = new Thickness(0, 0, Gap, Gap);
                ToolTip.SetTip(this, name + (track < 0 ? "\ndouble-click opens device window · right-click for more" : "\ndouble-click opens device window · right-click: open window, color, rename, arm, stop, remove"));

                // UX16 (A-003): two rows. The colour bar and the whole name, then the chips under them: the name had the 25 pt that four chips left it.
                var strip = new Border { Height = 3, Background = SessionPalette.ColorBrush(colorIndex) ?? SessionPalette.IdentityBrush(machine) ?? SessionPalette.Transparent, IsHitTestVisible = false };
                mute = new Chip("M", SessionPalette.Mute, "Mute", () => { if (Machine != null) Machine.IsMuted = !Machine.IsMuted; });
                solo = new Chip("S", SessionPalette.Solo, "Solo", () => { if (Machine != null) Machine.IsSoloed = !Machine.IsSoloed; });
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                if (track >= 0)
                {
                    arm = new Chip("●", SessionPalette.Record,
                        "Arm for recording: MIDI you play goes to this track's machine and is recorded\n" +
                        "(● in its empty slots records a take; ◉ Overdub records into what it plays)",
                        () => view.ToggleArm(Track));
                    chips.Children.Add(arm);
                }
                if (track >= 0 && machine != null)
                {
                    var curve = new Chip("\u223F", SessionPalette.Scene, "The parameter this track's clips draw as a curve along their bottom", () => view.ChooseCurve(this));
                    chips.Children.Add(curve);
                }
                chips.Children.Add(mute);
                chips.Children.Add(solo);
                if (machine != null)
                {
                    openGui = new Chip("\u29C9", SessionPalette.On, $"Open {name} window (plug-in UI or editor)", () =>
                    {
                        StudioSelection.For(view.buzz).SelectMachine(Machine, view);
                        view.buzz.UiHost?.OpenGui(Machine, null);
                    });
                    Avalonia.Automation.AutomationProperties.SetName(openGui, $"Open {name} window");
                    chips.Children.Add(openGui);
                }
                var title = new TextBlock
                {
                    Text = name,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(6, 3, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                this.title = title;
                var panel = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(strip, Dock.Top);
                panel.Children.Add(strip);
                DockPanel.SetDock(title, Dock.Top);
                panel.Children.Add(title);
                panel.Children.Add(chips);
                this.chips = chips;
                chips.IsVisible = view.headerHeight == FullHeader;
                Child = panel;

                PointerPressed += (s, e) =>
                {
                    if (!IsLeft(e, this) || e.Handled) return;
                    if (Machine != null) StudioSelection.For(view.buzz).SelectMachine(Machine, view);
                    if (e.ClickCount == 2 && Machine != null)
                    {
                        view.buzz.UiHost?.OpenGui(Machine, null);
                        e.Handled = true;
                    }
                };
                PointerReleased += (s, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Right) return;
                    if (Return >= 0) view.ShowReturnMenu(this);
                    else view.ShowTrackMenu(this);
                    e.Handled = true;
                };
            }

            public void Refresh()
            {
                mute.SetActive(Machine?.IsMuted == true);
                solo.SetActive(Machine?.IsSoloed == true);
                arm?.SetActive(Track >= 0 && Return < 0 && view.layout.IsArmed(Track));
            }
        }

        /// <summary>Small toggle (arm, mute, solo, cue, crossfader side).</summary>
        internal sealed class Chip : Border
        {
            readonly IBrush activeBrush;
            readonly TextBlock text;
            bool active;
            bool shown;

            public Chip(string label, IBrush activeBrush, string tooltip, Action onClick)
            {
                this.activeBrush = activeBrush;
                // Fork (ux-overhaul.md §3.2): 20×20 pt, an 11 pt label at 4.6:1 (was 18×16 pt, 10 pt at 3.5:1, gallery mac-040).
                Width = StudioTokens.MinControl;
                Height = StudioTokens.MinControl;
                Margin = new Thickness(2, 0, 0, 0);
                Background = SessionPalette.Scene;
                Cursor = Hand;
                ToolTip.SetTip(this, tooltip);
                text = new TextBlock { Text = label, FontSize = StudioTokens.MinFontSize, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = SessionPalette.LabelText };
                Child = text;
                PointerPressed += (s, e) =>
                {
                    if (!IsLeft(e, this)) return;
                    onClick();
                    e.Handled = true;
                };
            }

            public bool IsActive => active;

            public void SetActive(bool value)
            {
                if (value == active && shown) return;
                shown = true;
                active = value;
                Background = active ? activeBrush : SessionPalette.Scene;
                text.Foreground = active ? SessionPalette.TextOn(activeBrush) : SessionPalette.LabelText;
            }
        }

        /// <summary>
        /// Flat dark button that fits the grid (the theme's buttons look out of place here). A real <see cref="Button"/>: Tab reaches
        /// it, Enter and Space press it, a screen reader finds a button. It acts on the press, as it always did (the nudges hold).
        /// <see cref="SetLit"/> gives it a colour, for buttons that show a state (Rec, Back to arrangement).
        /// </summary>
        internal sealed class FlatButton : Button
        {
            readonly Action onClick;
            readonly TextBlock text;
            IBrush baseBrush = SessionPalette.Scene;
            IBrush lit;

            public string Text
            {
                get => text.Text;
                set
                {
                    text.Text = value;
                    if (!namedByHand) Avalonia.Automation.AutomationProperties.SetName(this, value);
                }
            }
            bool namedByHand;

            /// <summary>The colour it is lit with, or null.</summary>
            public IBrush Lit => lit;

            /// <param name="name">What a screen reader says, for a button whose label is a glyph (default: the label).</param>
            public FlatButton(string label, Action onClick, string tooltip, string name = null)
            {
                this.onClick = onClick;
                Classes.Add("ghost");
                ClickMode = ClickMode.Press;
                Template = new Avalonia.Controls.Templates.FuncControlTemplate<FlatButton>((owner, scope) =>
                {
                    var presenter = new ContentPresenter { Name = "PART_ContentPresenter" };
                    presenter[!ContentPresenter.ContentProperty] = owner[!ContentControl.ContentProperty];
                    presenter[!ContentPresenter.BackgroundProperty] = owner[!TemplatedControl.BackgroundProperty];
                    presenter[!ContentPresenter.BorderBrushProperty] = owner[!TemplatedControl.BorderBrushProperty];
                    presenter[!ContentPresenter.BorderThicknessProperty] = owner[!TemplatedControl.BorderThicknessProperty];
                    presenter[!ContentPresenter.PaddingProperty] = owner[!TemplatedControl.PaddingProperty];
                    presenter[!ContentPresenter.HorizontalContentAlignmentProperty] = owner[!ContentControl.HorizontalContentAlignmentProperty];
                    presenter[!ContentPresenter.VerticalContentAlignmentProperty] = owner[!ContentControl.VerticalContentAlignmentProperty];
                    scope.Register(presenter.Name, presenter);
                    return presenter;
                });
                Background = baseBrush;
                BorderThickness = new Thickness(1);
                BorderBrush = SessionPalette.Transparent;
                CornerRadius = new CornerRadius(0);
                MinHeight = 0;
                Margin = new Thickness(0, 0, 3, 0);
                Padding = new Thickness(7, 3, 7, 3);
                HorizontalContentAlignment = HorizontalAlignment.Left;
                VerticalContentAlignment = VerticalAlignment.Center;
                Cursor = Hand;
                if (!string.IsNullOrEmpty(tooltip)) ToolTip.SetTip(this, tooltip);
                text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = SessionPalette.Text };
                Content = text;
                namedByHand = name != null;
                Avalonia.Automation.AutomationProperties.SetName(this, name ?? label);
                PointerEntered += (s, e) => UpdateBackground();
                PointerExited += (s, e) => UpdateBackground();
            }

            protected override void OnClick()
            {
                if (IsEnabled) onClick();
            }

            // A click acts on the press, and the focus it takes goes back to where it was (the view's keys, its selection and Space as the
            // transport stay as they were: StudioButtons.KeepFocus does this for a click on the release). Tab or an arrow puts the focus
            // here for good and draws a focus ring.
            protected override void OnGotFocus(FocusChangedEventArgs e)
            {
                base.OnGotFocus(e);
                if (e.NavigationMethod == NavigationMethod.Pointer)
                {
                    if (e.OldFocusedElement is Control back && back != this && back.IsEffectivelyVisible && back.Focusable) back.Focus();
                    return;
                }
                if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) BorderBrush = StudioTokens.AccentBrush;
            }

            protected override void OnLostFocus(FocusChangedEventArgs e)
            {
                base.OnLostFocus(e);
                BorderBrush = SessionPalette.Transparent;
            }

            protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
            {
                base.OnPropertyChanged(change);
                if (change.Property == IsEnabledProperty)
                {
                    Opacity = IsEnabled ? 1.0 : 0.4;
                    UpdateBackground();
                }
            }

            /// <summary>Colours the button (null: back to normal).</summary>
            public void SetLit(IBrush brush)
            {
                var b = brush ?? SessionPalette.Scene;
                if (ReferenceEquals(b, baseBrush)) return;
                lit = brush;
                baseBrush = b;
                text.Foreground = brush == null ? SessionPalette.Text : SessionPalette.TextOn(brush);
                UpdateBackground();
            }

            void UpdateBackground() =>
                Background = IsPointerOver && IsEnabled ? SessionPalette.Lighten(baseBrush, 0.12) : baseBrush;
        }
    }
}
