// Fork (docs/specs/studio-mvp.md S5): the Session View's clip properties pane: the launch settings
// of the selected slot's clip, its loop region and follow actions, and its scene row's name, tempo,
// beats per bar and follow action. Edits are undo steps of the session (SessionLayout); markers
// apply at once to a playing clip, the rest on its next launch.

using ReBuzz.Studio.Views.Mixer;
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using ReBuzz.Core.Session;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class SessionView
    {
        internal sealed class ClipPanel : Border
        {
            internal const double PanelWidth = 248;
            internal const double DetailWidth = 230;

            static readonly (string Value, string Label)[] Modes =
            {
                (nameof(ClipLaunchMode.Trigger), "Trigger"),
                (nameof(ClipLaunchMode.Gate), "Gate"),
                (nameof(ClipLaunchMode.Toggle), "Toggle"),
                (nameof(ClipLaunchMode.Repeat), "Repeat"),
            };

            internal static readonly (string Value, string Label)[] Quantizations =
            {
                (SessionDocument.ClipSettings.GlobalQuantization, "Global"),
                (nameof(LaunchQuantization.None), "None"),
                (nameof(LaunchQuantization.Sixteenth), "1/16"),
                (nameof(LaunchQuantization.Eighth), "1/8"),
                (nameof(LaunchQuantization.Beat), "1 beat"),
                (nameof(LaunchQuantization.HalfNote), "2 beats"),
                (nameof(LaunchQuantization.Bar), "1 bar"),
                (nameof(LaunchQuantization.TwoBars), "2 bars"),
                (nameof(LaunchQuantization.FourBars), "4 bars"),
                (nameof(LaunchQuantization.EightBars), "8 bars"),
            };

            readonly SessionView view;
            readonly Border colorSwatch;
            readonly TextBlock title;
            readonly TextBlock info;
            readonly TextBlock status;
            readonly TextBlock hint;
            readonly StackPanel body;
            readonly ComboBox mode;
            readonly ComboBox quantize;
            readonly CheckBox legato;
            readonly CheckBox loop;
            readonly TextBox start;
            readonly TextBox loopStart;
            readonly TextBox loopEnd;
            readonly TextBlock loopStartLabel;
            readonly TextBlock loopEndLabel;
            readonly TextBlock region;
            readonly MixerBar velocity;
            readonly FollowEditor clipFollow;
            readonly StackPanel sceneBody;
            readonly TextBlock sceneTitle;
            readonly TextBox sceneName;
            readonly TextBox sceneTempo;
            readonly TextBox sceneBeats;
            readonly FollowEditor sceneFollow;
            readonly FlatButton notesButton;
            readonly Control[] regionParts;
            bool inDetail;
            bool hideRegionOverride;
            bool loading;

            (int Track, int Scene)? shownSlot;
            ISequence shownSequence;
            IClip shownClip;
            int shownLength;
            int shownNotes;              // 0.7: notes recorded into the clip's engine MIDI column

            public ClipPanel(SessionView view)
            {
                this.view = view;
                Width = PanelWidth;
                Background = SessionPalette.Bar;
                BorderBrush = SessionPalette.Header;
                BorderThickness = new Thickness(1, 0, 0, 0);
                Padding = new Thickness(10, 8, 10, 8);

                colorSwatch = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsVisible = false,
                };
                title = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Text = "Clip", VerticalAlignment = VerticalAlignment.Center };
                var titleRow = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(colorSwatch, Dock.Left);
                titleRow.Children.Add(colorSwatch);
                titleRow.Children.Add(title);
                info = new TextBlock { Foreground = SessionPalette.DimText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                // Wraps: "▶ playing 21/1024 follow in 12 ● recording" is wider than the panel (gallery mac-046).
                status = new TextBlock { Foreground = SessionPalette.DimText, Margin = new Thickness(0, 2, 0, 6), FontFamily = Mono, TextWrapping = TextWrapping.Wrap };
                hint = new TextBlock { Foreground = SessionPalette.DimText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

                mode = Combo(Modes, () => Commit(c => c.Mode = Modes[mode.SelectedIndex].Value),
                    "What pressing and releasing the clip's launch button (mouse, Enter, MIDI note) does:\n" +
                    "Trigger: press launches, release does nothing.\n" +
                    "Gate: press launches, release stops it (on the clip's launch quantization).\n" +
                    "Toggle: press launches, the next press stops it.\n" +
                    "Repeat: while held, the clip restarts at its launch quantization; release lets it play on.\n" +
                    "Scenes launch clips as Trigger.");
                quantize = Combo(Quantizations, () => Commit(c => c.Quantization = Quantizations[quantize.SelectedIndex].Value),
                    "Launch quantization of this clip; Global uses the session's (top bar).\n" +
                    "Also the rate of Repeat. Scenes use the session's quantization.");
                legato = Check("Legato",
                    "The clip starts where the clip it replaces on the track has got to,\n" +
                    "instead of from its start (legato: switch variations without losing the phrase).",
                    () => Commit(c => c.Legato = legato.IsChecked == true));
                loop = Check("Loop",
                    "On: after the end the clip repeats its loop region.\nOff: it plays once, from the start marker to the end, and the track stops.",
                    () => Commit(c => c.Loop = loop.IsChecked == true));

                velocity = new MixerBar(false, false, SessionPalette.Fader)
                {
                    Height = 18,
                    Caption = "Velocity",
                    DefaultValue = 0,
                    Margin = new Thickness(0, 6, 0, 2),
                };
                ToolTip.SetTip(velocity, "How much the launch velocity (a MIDI note's) sets the clip's volume.\n" +
                                         "0%: none. 100%: full; the softest note is silent. Mouse, keys and scenes launch at full velocity.\n" +
                                         "Drag (Shift for fine), wheel, double-click resets.");
                velocity.Changed += v =>
                {
                    velocity.ValueText = $"{(int)Math.Round(v * 100)}%";
                    if (!velocity.IsDragging) CommitVelocity();
                };
                velocity.DragEnded += CommitVelocity;

                // Fork (ux-overhaul.md §2): places in the clip as bar.beat.tick from 1, as the transport counts (they were ticks).
                start = NumberBox("Start marker: where the clip starts playing, as bar.beat.tick (1.1.1 is its start; 16t is tick 16).");
                loopStart = NumberBox("Loop start: where the clip goes back to after the loop end, as bar.beat.tick.");
                loopEnd = NumberBox("Loop end: where the loop ends, as bar.beat.tick (the clip's end when empty).\nWithout loop: where the clip ends.");
                loopStartLabel = FieldLabel("Loop start");
                loopEndLabel = FieldLabel("Loop end");
                region = new TextBlock { Foreground = SessionPalette.DimText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontSize = 11 };

                clipFollow = new FollowEditor(true, change => Commit(c => change(c.Follow)));

                var reset = new FlatButton("Reset", () => Commit(c =>
                {
                    var d = new SessionDocument.ClipSettings();
                    c.Mode = d.Mode; c.Quantization = d.Quantization; c.Legato = d.Legato; c.Loop = d.Loop;
                    c.Start = d.Start; c.LoopStart = d.LoopStart; c.LoopEnd = d.LoopEnd; c.Velocity = d.Velocity;
                    c.Follow = d.Follow;
                }), "Back to the defaults: Trigger, global quantization, loop over the whole clip, no legato, velocity or follow actions")
                {
                    Margin = new Thickness(0, 10, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left
                };

                // The piano roll: where the studio writes notes.
                notesButton = new FlatButton("Notes…", () => { if (shownClip != null) view.EditNotes(shownSequence, shownClip); },
                    $"Edit the clip's notes in the piano roll ({ModName}+double-click the slot)")
                {
                    Margin = new Thickness(0, 4, 0, 2),
                    HorizontalAlignment = HorizontalAlignment.Left
                };

                // NA3: an audio clip's loop and region are on the Audio page (the detail panel), with its waveform.
                regionParts = new Control[] { Section("Region"), loop, Row(FieldLabel("Start"), start), Row(loopStartLabel, loopStart), Row(loopEndLabel, loopEnd), region };
                body = new StackPanel
                {
                    Children =
                    {
                        notesButton,
                        Section("Launch"),
                        Row("Mode", mode),
                        Row("Quantize", quantize),
                        legato,
                        velocity,
                        regionParts[0],
                        regionParts[1],
                        regionParts[2],
                        regionParts[3],
                        regionParts[4],
                        regionParts[5],
                        Section("Follow action"),
                        clipFollow,
                        reset
                    }
                };

                // The selected slot's scene row (0.6): name, tempo, beats per bar, scene follow actions.
                sceneTitle = Section("Scene");
                sceneName = NumberBox("Scene name: shown on the scene launch button.", CommitSceneName);
                sceneName.Watermark = "Scene name";
                Avalonia.Automation.AutomationProperties.SetName(sceneName, "Scene name");
                sceneTempo = NumberBox("Tempo (BPM, 16–500) set when the scene launches, on its launch beat; empty for none.", CommitScene);
                sceneBeats = NumberBox("Beats per bar (1–64) set when the scene launches; bars count from there. Empty for none.", CommitScene);
                // UX18: an empty field is a setting, not a gap: it says what empty means.
                sceneTempo.Watermark = "unchanged";
                sceneBeats.Watermark = "unchanged";
                sceneFollow = new FollowEditor(false, change => CommitSceneFollow(change));
                sceneBody = new StackPanel
                {
                    Margin = new Thickness(0, 6, 0, 0),
                    Children = { sceneTitle, Row("Name", sceneName), Row("Tempo", sceneTempo), Row("Beats/bar", sceneBeats), sceneFollow }
                };

                Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Focusable = false,
                    Content = new StackPanel { Children = { titleRow, info, status, hint, body, sceneBody } }
                };
                Load();
            }

            /// <summary>The clip shown, or null.</summary>
            public IClip Clip => shownClip;

            /// <summary>
            /// Mounts the clip properties pane inside the bottom Detail panel (left of Piano Roll / Tracker / Audio).
            /// </summary>
            internal void UseInDetail()
            {
                inDetail = true;
                Width = double.NaN;
                HorizontalAlignment = HorizontalAlignment.Stretch;
                Background = null;
                BorderThickness = new Thickness(0);
                Padding = new Thickness(10, 6, 10, 8);
                notesButton.IsVisible = false;
                IsVisible = true;
            }

            /// <summary>Compatibility alias when hosted externally.</summary>
            internal void UseInInspector() => UseInDetail();

            /// <summary>Hides the Region sub-section when hosted beneath TrackerRoll's unified Clip Box.</summary>
            internal void SetHideRegion(bool hide)
            {
                if (hideRegionOverride == hide) return;
                hideRegionOverride = hide;
                if (shownClip != null)
                {
                    bool audioClip = view.layout.IsAudioClip(shownClip);
                    foreach (var part in regionParts) part.IsVisible = !audioClip && !hideRegionOverride;
                }
            }

            /// <summary>The slot shown, or null.</summary>
            internal (int Track, int Scene)? Slot => shownSlot;

            // For tests: the controls, as a user would use them.
            internal Border ColorSwatch => colorSwatch;
            internal ComboBox ModeBox => mode;
            internal ComboBox QuantizeBox => quantize;
            internal CheckBox LegatoBox => legato;
            internal CheckBox LoopBox => loop;
            internal TextBox StartBox => start;
            internal TextBox LoopStartBox => loopStart;
            internal TextBox LoopEndBox => loopEnd;
            internal MixerBar VelocityBar => velocity;
            internal string RegionText => region.Text;
            internal string StatusText => status.Text;
            internal TextBlock StatusBlock => status;
            internal string TitleText => title.Text;
            internal string InfoText => info.Text;
            internal void CommitTypedMarkers() => CommitMarkers();
            internal FollowEditor ClipFollow => clipFollow;
            internal FollowEditor SceneFollow => sceneFollow;
            internal TextBox SceneNameBox => sceneName;
            internal TextBox SceneTempoBox => sceneTempo;
            internal TextBox SceneBeatsBox => sceneBeats;
            internal void CommitSceneFields() { CommitSceneName(); CommitScene(); }
            internal FlatButton NotesButton => notesButton;

            /// <summary>Shows the clip of a slot (reloads when it changed, or when <paramref name="force"/>).</summary>
            public void Follow((int Track, int Scene)? slot, bool force = false)
            {
                var layout = view.layout;
                var seq = slot is { } s ? layout.SequenceOf(s.Track) : null;
                var clip = slot is { } p && seq != null ? layout.ClipAt(p.Track, p.Scene) : null;
                if (force || slot != shownSlot || !ReferenceEquals(seq, shownSequence) || !ReferenceEquals(clip, shownClip) ||
                    (clip != null && (clip.Length != shownLength || layout.RecordedNoteCount(clip) != shownNotes)))
                {
                    shownSlot = slot;
                    shownSequence = seq;
                    shownClip = clip;
                    Load();
                }
                UpdateStatus();
            }

            void Load()
            {
                loading = true;
                try
                {
                    LoadScene();
                    if (shownClip == null)
                    {
                        colorSwatch.IsVisible = false;
                        title.Text = "Clip";
                        // UX18: nothing to say about a clip that is not there: no empty lines, which took about 40 pt, between "Clip" and the hint.
                        info.Text = "";
                        info.IsVisible = false;
                        status.Text = "";
                        status.IsVisible = false;
                        hint.Text = shownSlot == null
                            ? "Select a clip to see how it launches: mode, quantization, legato, loop region, velocity."
                            : "Empty slot. Double-click it to create a clip.";
                        hint.IsVisible = true;
                        body.IsVisible = false;
                        return;
                    }

                    var c = view.layout.ClipOf(shownClip);
                    shownLength = Math.Max(1, shownClip.Length);
                    shownNotes = view.layout.RecordedNoteCount(shownClip);
                    int moves = view.layout.RecordedAutomationCount(shownClip);
                    var swatchBrush = SessionPalette.ColorBrush(ClipColors.Get(shownClip)) ?? SessionPalette.DefaultFill(shownClip.Machine);
                    colorSwatch.Background = swatchBrush;
                    colorSwatch.IsVisible = swatchBrush != null;
                    title.Text = shownClip.Name;
                    info.IsVisible = true;
                    info.Text = $"{shownClip.Machine?.Name} · {Describe(shownLength)}" +
                                (shownNotes > 0 ? $" · {shownNotes} recorded note{(shownNotes == 1 ? "" : "s")}" : "") +
                                (moves > 0 ? $" · {moves} automation point{(moves == 1 ? "" : "s")}" : "");
                    ToolTip.SetTip(info, shownNotes > 0 || moves > 0
                        ? "Recorded notes and automation are in the clip's own columns, which the engine plays to the machine.\n" +
                          $"Edit the notes in the piano roll (Notes…, or {ModName}+double-click the slot)."
                        : null);
                    hint.IsVisible = false;
                    body.IsVisible = true;
                    bool audioClip = view.layout.IsAudioClip(shownClip);
                    foreach (var part in regionParts) part.IsVisible = !audioClip && !hideRegionOverride;
                    notesButton.IsVisible = !audioClip && !inDetail;

                    mode.SelectedIndex = Math.Max(0, Array.FindIndex(Modes, m => m.Value == c.Mode));
                    quantize.SelectedIndex = Math.Max(0, Array.FindIndex(Quantizations, q => q.Value == c.Quantization));
                    legato.IsChecked = c.Legato;
                    loop.IsChecked = c.Loop;
                    velocity.Value = c.Velocity / 100.0;
                    velocity.ValueText = $"{c.Velocity}%";
                    start.Text = Place(c.Start);
                    loopStart.Text = Place(c.LoopStart);
                    // The end it plays to, the clip's own end when the setting is 0 (as the text below says);
                    // committed unchanged, the clip's end stays 0 and follows the clip's length.
                    var (s, ls, end) = new ClipShape(c.Start, c.LoopStart, c.LoopEnd, c.Loop).Resolve(shownLength);
                    loopEnd.Text = Place(end);
                    loopStartLabel.Opacity = c.Loop ? 1 : 0.4;
                    loopStart.IsEnabled = c.Loop;
                    loopEndLabel.Text = c.Loop ? "Loop end" : "End";

                    region.Text = c.Loop
                        ? $"Plays from {Place(s)}, loops {Place(ls)}–{Place(end)} of {Length(shownLength)}."
                        : $"Plays {Place(s)}–{Place(end)} of {Length(shownLength)} once.";
                    ToolTip.SetTip(region, $"In ticks: from {s}, {(c.Loop ? $"loops {ls}–{end}" : $"to {end}")} of {shownLength}.");
                    clipFollow.Load(c.Follow);
                }
                finally
                {
                    loading = false;
                }
            }

            /// <summary>The scene row of the selected slot (0.6).</summary>
            void LoadScene()
            {
                var doc = view.layout.Document;
                if (shownSlot is not { } at || doc == null || at.Scene < 0 || at.Scene >= doc.Scenes.Count)
                {
                    sceneBody.IsVisible = false;
                    return;
                }
                var info = doc.Scenes[at.Scene];
                sceneBody.IsVisible = true;
                sceneTitle.Text = (string.IsNullOrEmpty(info.Name) ? $"Scene {at.Scene + 1}" : $"Scene {at.Scene + 1}: {info.Name}").ToUpperInvariant();
                sceneName.Text = info.Name ?? "";
                sceneTempo.Text = info.Tempo > 0 ? info.Tempo.ToString() : "";
                sceneBeats.Text = info.BeatsPerBar > 0 ? info.BeatsPerBar.ToString() : "";
                sceneFollow.Load(info.Follow);
            }

            void CommitSceneName()
            {
                if (loading || shownSlot is not { } at) return;
                var doc = view.layout.Document;
                if (doc == null || at.Scene >= doc.Scenes.Count) return;
                string next = (sceneName.Text ?? "").Trim();
                string current = doc.Scenes[at.Scene].Name ?? "";
                if (!string.Equals(next, current, StringComparison.Ordinal))
                    view.layout.RenameScene(at.Scene, next);
            }

            void CommitScene()
            {
                if (loading || shownSlot is not { } at) return;
                var doc = view.layout.Document;
                if (doc == null || at.Scene >= doc.Scenes.Count) return;
                var info = doc.Scenes[at.Scene];
                if (!TryTicks(sceneTempo.Text, out int tempo) || (tempo != 0 && (tempo < 16 || tempo > 500)) ||
                    !TryTicks(sceneBeats.Text, out int beats) || beats > 64)
                {
                    Load();
                    return;
                }
                if (tempo != info.Tempo) view.layout.SetSceneTempo(at.Scene, tempo);
                if (beats != info.BeatsPerBar) view.layout.SetSceneBeatsPerBar(at.Scene, beats);
            }

            void CommitSceneFollow(Action<SessionDocument.FollowSettings> change)
            {
                if (loading || shownSlot is not { } at) return;
                var doc = view.layout.Document;
                if (doc == null || at.Scene >= doc.Scenes.Count) return;
                var f = doc.Scenes[at.Scene].Follow.Clone();
                change(f);
                view.layout.SetSceneFollow(at.Scene, f);
            }

            string Describe(int ticks) => Length(ticks);

            int TicksPerBeat => Math.Max(1, view.buzz.TPB);
            int BeatsPerBar => Math.Max(1, view.session.BeatsPerBar);

            /// <summary>A place in the clip, bar.beat.tick from 1.</summary>
            string Place(int ticks) => Shell.TimeText.Position(ticks, TicksPerBeat, BeatsPerBar);

            string Length(int ticks) => Shell.TimeText.Length(ticks, TicksPerBeat, BeatsPerBar);

            /// <summary>Playing state and position (called on every refresh).</summary>
            public void UpdateStatus()
            {
                if (shownClip == null || shownSequence == null)
                {
                    status.Text = "";
                    status.IsVisible = false;
                    return;
                }
                var session = view.session;
                var state = shownSlot is { } at ? view.layout.SlotState(shownSequence, shownClip, at.Track, at.Scene) : session.GetState(shownSequence, shownClip);
                string text = state switch
                {
                    ClipState.Playing => "▶ playing",
                    ClipState.Queued => "… queued",
                    ClipState.Stopping => "■ stopping",
                    _ => "stopped"
                };
                if (state == ClipState.Playing || state == ClipState.Stopping)
                {
                    int pos = session.GetClipPosition(shownSequence);
                    if (pos >= 0) text += $"  bar {Shell.TimeText.BarBeat(pos, TicksPerBeat, BeatsPerBar)} of {Length(shownLength)}";
                    if (session is SessionCore core)
                    {
                        if (core.IsRepeating(shownSequence)) text += "  repeat";
                        long followAt = core.GetFollowAt(shownSequence);
                        if (followAt >= 0 && session.Clock >= 0) text += $"  follow in {Length((int)Math.Max(0, followAt - session.Clock))}";
                    }
                }
                if (view.layout.IsRecordingInto(shownSequence, shownClip)) text += "  ● recording";
                if (status.Text != text) status.Text = text;
                status.IsVisible = true;
            }

            void Commit(Action<SessionDocument.ClipSettings> change)
            {
                if (loading || shownClip == null) return;
                var c = view.layout.ClipOf(shownClip);
                change(c);
                view.layout.SetClipSettings(shownClip, c);
                // The layout's Changed event rebuilds the view, which reloads the panel.
            }

            void CommitVelocity() => Commit(c => c.Velocity = (int)Math.Round(velocity.Value * 100));

            void CommitMarkers()
            {
                if (loading || shownClip == null) return;
                if (!TryPlace(start.Text, out int s) || !TryPlace(loopStart.Text, out int ls) || !TryPlace(loopEnd.Text, out int le))
                {
                    Load();       // not a number: back to what it was
                    return;
                }
                Commit(c =>
                {
                    c.Start = Math.Min(s, shownLength - 1);
                    c.LoopStart = Math.Min(ls, shownLength - 1);
                    c.LoopEnd = le >= shownLength ? 0 : le;
                });
            }

            /// <summary>A marker typed as bar.beat.tick from 1 (or ticks with a t); empty is the clip's start (its end for the loop end).</summary>
            bool TryPlace(string text, out int ticks)
            {
                ticks = 0;
                return string.IsNullOrWhiteSpace(text) || Shell.TimeText.TryParsePosition(text, TicksPerBeat, BeatsPerBar, out ticks);
            }

            static bool TryTicks(string text, out int ticks)
            {
                text = text?.Trim() ?? "";
                if (text.Length == 0) { ticks = 0; return true; }
                return int.TryParse(text, out ticks) && ticks >= 0;
            }

            // ------------------------------------------------------------------ controls

            ComboBox Combo((string Value, string Label)[] items, Action changed, string tip)
            {
                var box = new ComboBox { Width = 120, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
                ToolTip.SetTip(box, tip);
                foreach (var item in items) box.Items.Add(item.Label);
                box.SelectionChanged += (s, e) => { if (!loading && box.SelectedIndex >= 0) changed(); };
                return box;
            }

            static CheckBox Check(string label, string tip, Action changed)
            {
                var box = new CheckBox { Content = label, Foreground = SessionPalette.Text, Margin = new Thickness(0, 2, 0, 0), FontSize = 12 };
                ToolTip.SetTip(box, tip);
                box.IsCheckedChanged += (s, e) => changed();
                return box;
            }

            TextBox NumberBox(string tip, Action commit = null)
            {
                commit ??= CommitMarkers;
                var box = new TextBox
                {
                    Width = 72,
                    MinHeight = 24,
                    FontSize = 12,
                    Padding = new Thickness(4, 2, 4, 2),
                };
                ToolTip.SetTip(box, tip);
                box.AddHandler(KeyDownEvent, (s, e) =>
                {
                    if (e.Key == Key.Enter) { commit(); e.Handled = true; }
                    else if (e.Key == Key.Escape) { Load(); e.Handled = true; }
                }, RoutingStrategies.Tunnel);
                box.LostFocus += (s, e) => commit();
                return box;
            }

            static TextBlock Section(string text) => new TextBlock
            {
                Text = text.ToUpperInvariant(),
                Foreground = SessionPalette.DimText,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 10, 0, 4)
            };

            static TextBlock FieldLabel(string text) => new TextBlock
            {
                Text = text,
                Foreground = SessionPalette.DimText,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 80
            };

            static Control Row(string label, Control control) => Row(FieldLabel(label), control);

            static Control Row(TextBlock label, Control control)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = false };
                DockPanel.SetDock(label, Dock.Left);
                row.Children.Add(label);
                DockPanel.SetDock(control, Dock.Left);
                row.Children.Add(control);
                return row;
            }

            /// <summary>
            /// Follow action controls (0.6, Live's): on/off, actions A and B with their chance, the
            /// follow time (or, for clips, linked to the clip's end times a multiplier), and jump
            /// targets. Each change is committed through the given callback.
            /// </summary>
            internal sealed class FollowEditor : StackPanel
            {
                internal static readonly (string Value, string Label)[] Actions =
                {
                    ("None", "No action"), ("Stop", "Stop"), ("PlayAgain", "Play again"), ("Previous", "Previous"), ("Next", "Next"),
                    ("First", "First"), ("Last", "Last"), ("Any", "Any"), ("Other", "Other"), ("Jump", "Jump"),
                };

                readonly bool clip;
                readonly Action<Action<SessionDocument.FollowSettings>> commit;
                readonly CheckBox on;
                readonly ComboBox a;
                readonly ComboBox b;
                readonly MixerBar chance;
                readonly CheckBox linked;
                readonly TextBox multiplier;
                readonly TextBox time;
                readonly TextBox jumpA;
                readonly TextBox jumpB;
                readonly Control multiplierRow, timeRow, jumpARow, jumpBRow, details;
                bool loading;

                public FollowEditor(bool clip, Action<Action<SessionDocument.FollowSettings>> commit)
                {
                    this.clip = clip;
                    this.commit = commit;
                    on = Check(clip ? "Follow action" : "Scene follow action",
                        clip ? "At the follow time, action A or B (by their chance) launches another clip of the group\n" +
                               "(the run of filled slots around this one), stops the track, or plays the clip again.\n" +
                               "Follow actions don't wait for the global quantization, only for a clip's own."
                             : "At the follow time after the scene launches, action A or B (by their chance) launches another scene\n" +
                               "(of the run of non-empty scenes around this one) or stops all clips. Scene follow actions win over clips'.",
                        () => Commit(f => f.On = on.IsChecked == true));
                    a = ActionBox(i => Commit(f => f.A = Actions[i].Value));
                    b = ActionBox(i => Commit(f => f.B = Actions[i].Value));
                    chance = new MixerBar(false, false, SessionPalette.Send)
                    {
                        Height = 18,
                        Caption = "Chance",
                        DefaultValue = 1,
                        Margin = new Thickness(0, 4, 0, 2),
                    };
                    ToolTip.SetTip(chance, "Chance of A; B gets the rest. Drag, wheel, double-click for 100% A.");
                    chance.Changed += v =>
                    {
                        chance.ValueText = ChanceText((int)Math.Round(v * 100));
                        if (!chance.IsDragging) CommitChance();
                    };
                    chance.DragEnded += CommitChance;
                    linked = Check("Linked to the clip's end", "On: at the end of the clip, after it has played its loop × times.\nOff: after the follow time.",
                        () => Commit(f => f.Linked = linked.IsChecked == true));
                    multiplier = Box("Passes of the clip (its loop region) before the follow action", CommitFields);
                    time = Box("Follow time in bars.beats.ticks from where it starts playing (a tick is a sixteenth at 4 ticks per beat)", CommitFields);
                    jumpA = Box("Scene row A jumps to (1 is the first)", CommitFields);
                    jumpB = Box("Scene row B jumps to (1 is the first)", CommitFields);
                    multiplierRow = Row("Loops ×", multiplier);
                    timeRow = Row("Time", time);
                    jumpARow = Row("A jumps to", jumpA);
                    jumpBRow = Row("B jumps to", jumpB);
                    var linkedRow = clip ? (Control)linked : new Border();
                    details = new StackPanel { Children = { Row("A", a), jumpARow, Row("B", b), jumpBRow, chance, linkedRow, multiplierRow, timeRow } };
                    Children.Add(on);
                    Children.Add(details);
                }

                internal CheckBox OnBox => on;
                internal ComboBox ABox => a;
                internal ComboBox BBox => b;
                internal MixerBar ChanceBar => chance;
                internal TextBox TimeBox => time;
                internal CheckBox LinkedBox => linked;
                internal void CommitTypedFields() => CommitFields();

                public void Load(SessionDocument.FollowSettings f)
                {
                    f ??= new SessionDocument.FollowSettings();
                    loading = true;
                    try
                    {
                        on.IsChecked = f.On;
                        details.IsVisible = f.On;
                        a.SelectedIndex = Math.Max(0, Array.FindIndex(Actions, x => x.Value == f.A));
                        b.SelectedIndex = Math.Max(0, Array.FindIndex(Actions, x => x.Value == f.B));
                        chance.Value = f.ChanceA / 100.0;
                        chance.ValueText = ChanceText(f.ChanceA);
                        linked.IsChecked = f.Linked;
                        multiplier.Text = f.Multiplier.ToString();
                        time.Text = f.Time;
                        jumpA.Text = f.JumpA >= 0 ? (f.JumpA + 1).ToString() : "";
                        jumpB.Text = f.JumpB >= 0 ? (f.JumpB + 1).ToString() : "";
                        bool isLinked = clip && f.Linked;
                        multiplierRow.IsVisible = isLinked;
                        timeRow.IsVisible = !isLinked;
                        jumpARow.IsVisible = f.A == "Jump";
                        jumpBRow.IsVisible = f.B == "Jump";
                    }
                    finally
                    {
                        loading = false;
                    }
                }

                static string ChanceText(int percentA) => $"A {percentA}% · B {100 - percentA}%";

                void Commit(Action<SessionDocument.FollowSettings> change)
                {
                    if (!loading) commit(change);
                }

                void CommitChance() => Commit(f => f.ChanceA = (int)Math.Round(chance.Value * 100));

                void CommitFields()
                {
                    if (loading) return;
                    string t = time.Text?.Trim() ?? "";
                    bool timeOk = SessionDocument.FollowSettings.TicksOf(t, 4, 4) != null;
                    bool multOk = int.TryParse(multiplier.Text?.Trim(), out int m) && m >= 1 && m <= 999;
                    int ja = ParseJump(jumpA.Text), jb = ParseJump(jumpB.Text);
                    Commit(f =>
                    {
                        if (timeOk) f.Time = t;
                        if (multOk) f.Multiplier = m;
                        if (ja >= -1) f.JumpA = ja;
                        if (jb >= -1) f.JumpB = jb;
                    });
                }

                /// <summary>A 1-based scene number as a row; -1 for empty; -2 if it isn't one.</summary>
                static int ParseJump(string text)
                {
                    text = text?.Trim() ?? "";
                    if (text.Length == 0) return -1;
                    return int.TryParse(text, out int n) && n >= 1 ? n - 1 : -2;
                }

                ComboBox ActionBox(Action<int> changed)
                {
                    var box = new ComboBox { Width = 120, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
                    foreach (var x in Actions) box.Items.Add(x.Label);
                    box.SelectionChanged += (s, e) => { if (!loading && box.SelectedIndex >= 0) changed(box.SelectedIndex); };
                    return box;
                }

                static TextBox Box(string tip, Action commitText)
                {
                    var box = new TextBox { Width = 72, MinHeight = 24, FontSize = 12, Padding = new Thickness(4, 2, 4, 2) };
                    ToolTip.SetTip(box, tip);
                    box.AddHandler(KeyDownEvent, (s, e) => { if (e.Key == Key.Enter) { commitText(); e.Handled = true; } }, RoutingStrategies.Tunnel);
                    box.LostFocus += (s, e) => commitText();
                    return box;
                }
            }
        }
    }
}
