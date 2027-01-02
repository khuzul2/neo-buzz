// #373: the six doors (2x3 grid), the "More Places" folding section for every other source, and the catalog-driven tag chip row.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Agent.Browser;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Browser
{
    /// <summary>One clickable tag chip computed from the catalog categories and tags that actually occur (#373).</summary>
    internal sealed class BrowserTagChip
    {
        public BrowserTagChip(string label, Func<BrowserItem, bool> matches)
        {
            Label = label;
            Matches = matches;
        }

        public string Label { get; }
        public Func<BrowserItem, bool> Matches { get; }
    }

    /// <summary>Computes up to 6 occurring tag chips for a door or a Pick in Place slot, most useful first (#373).</summary>
    internal static class BrowserTags
    {
        public const int MaxChips = 6;

        static bool HasTag(MachineEntry e, params string[] tags)
        {
            if (e == null) return false;
            foreach (var t in tags)
                if (e.Tags.Any(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)))
                    return true;
            return false;
        }

        static bool HasCat(MachineEntry e, string category) =>
            e != null && e.Category.Equals(category, StringComparison.OrdinalIgnoreCase);

        static readonly (string Label, Func<MachineEntry, bool> Match)[] InstrumentDefs =
        {
            ("Bass", e => HasTag(e, "bass")),
            ("Lead", e => HasTag(e, "lead")),
            ("Pad", e => HasTag(e, "pad")),
            ("Keys", e => HasTag(e, "keys", "organ")),
            ("Pluck", e => HasTag(e, "pluck", "physical-model")),
            ("Sampler", e => HasCat(e, "Samplers") || HasTag(e, "sampler", "granular")),
            ("Wavetable", e => HasTag(e, "wavetable")),
            ("FM", e => HasTag(e, "fm")),
            ("Vintage", e => HasTag(e, "vintage")),
            ("Plug-ins", e => e.IsPlugin),
        };

        static readonly (string Label, Func<MachineEntry, bool> Match)[] DrumDefs =
        {
            ("Kick", e => HasTag(e, "kick")),
            ("Percussion", e => HasTag(e, "percussion")),
            ("Punchy", e => HasTag(e, "punchy")),
            ("Rhythmic", e => HasTag(e, "rhythmic")),
            ("Sampler", e => HasCat(e, "Samplers") || HasTag(e, "sampler")),
            ("Vintage", e => HasTag(e, "vintage")),
            ("Drums", e => HasTag(e, "drums")),
        };

        static readonly (string Label, Func<MachineEntry, bool> Match)[] EffectDefs =
        {
            ("EQ", e => HasCat(e, "EQ & Filter") || HasTag(e, "eq", "filter", "wah")),
            ("Space", e => HasCat(e, "Delay & Reverb") || HasTag(e, "reverb", "delay", "echo")),
            ("Dirt", e => HasCat(e, "Distortion") || HasTag(e, "distortion", "saturation", "gritty", "bitcrush", "tape")),
            ("Movement", e => HasCat(e, "Modulation") || HasTag(e, "chorus", "flanger", "phaser", "lfo", "modulation", "rhythmic")),
            ("Level", e => HasCat(e, "Dynamics") || HasTag(e, "compressor", "limiter", "gate", "de-esser", "gain", "transient", "glue")),
            ("Utility", e => HasCat(e, "Utility") || HasTag(e, "metering", "routing", "stereo-width", "dither")),
            ("Plug-ins", e => e.IsPlugin),
        };

        static readonly (string Label, Func<MachineEntry, bool> Match)[] NoteToolDefs =
        {
            ("Chords", e => HasTag(e, "chords")),
            ("Sequencer", e => HasTag(e, "sequencer", "rhythmic")),
            ("Tempo", e => HasTag(e, "tempo-sync")),
            ("Modulation", e => HasTag(e, "modulation", "lfo", "envelope", "automation")),
            ("Macro", e => HasTag(e, "macro")),
            ("MIDI", e => HasTag(e, "midi")),
            ("Notes", e => HasTag(e, "notes")),
            ("Vocal", e => HasTag(e, "vocal")),
        };

        /// <summary>Computes occurring tag chips for a list of machine entries (#373).</summary>
        public static IReadOnlyList<(string Label, Func<MachineEntry, bool> Match)> ForMachines(IReadOnlyList<MachineEntry> entries, string sourceId, int max = MaxChips)
        {
            if (entries == null || entries.Count == 0) return Array.Empty<(string, Func<MachineEntry, bool>)>();
            var defs = sourceId switch
            {
                "cat:instruments" => InstrumentDefs,
                "cat:drums" => DrumDefs,
                "cat:effects" => EffectDefs,
                "cat:control" => NoteToolDefs,
                _ => Array.Empty<(string Label, Func<MachineEntry, bool> Match)>(),
            };
            var result = new List<(string, Func<MachineEntry, bool>)>(max);
            foreach (var def in defs)
            {
                if (result.Count >= max) break;
                if (entries.Any(def.Match))
                    result.Add(def);
            }
            return result;
        }

        /// <summary>Computes occurring tag chips for the items of an open browser door (#373).</summary>
        public static IReadOnlyList<BrowserTagChip> ForItems(IReadOnlyList<BrowserItem> items, string sourceId, int max = MaxChips)
        {
            if (items == null || items.Count == 0) return Array.Empty<BrowserTagChip>();
            var entries = items.Where(i => i.Machine != null).Select(i => i.Machine).Distinct().ToList();
            if (entries.Count == 0) return Array.Empty<BrowserTagChip>();
            return ForMachines(entries, sourceId, max)
                .Select(d => new BrowserTagChip(d.Label, item => item.Machine != null && d.Match(item.Machine)))
                .ToList();
        }
    }

    /// <summary>The six doors (2x3 grid), the "More Places" folding section, and the row of tag chips (#373).</summary>
    internal sealed class BrowserDoors : StackPanel
    {
        public const string DefaultSource = "cat:instruments";

        public static readonly (string Id, string Title, string Tip)[] Doors =
        {
            ("cat:instruments", "Instruments", "Synths, samplers and instrument plug-ins"),
            ("cat:drums", "Drums", "Drum machines and kits"),
            ("cat:effects", "Effects", "Audio effects and effect plug-ins"),
            ("cat:control", "Note Tools", "Note effects, control and modulator machines"),
            ("cat:samples", "Samples", "Audio and MIDI files from your folders"),
            ("cat:clips", "My Clips", "Clips in this song"),
        };

        static readonly HashSet<string> DoorIds = new(Doors.Select(d => d.Id), StringComparer.Ordinal);

        readonly Dictionary<string, Button> doorButtons = new(StringComparer.Ordinal);
        readonly Dictionary<string, Button> moreButtons = new(StringComparer.Ordinal);
        readonly Button moreToggle;
        readonly TextBlock moreLabel;
        readonly Border moreSection;
        readonly StackPanel moreList;
        readonly Button addFolderButton;
        readonly WrapPanel tagBar;

        string activeSource = DefaultSource;
        bool moreExpanded;
        IReadOnlyList<BrowserTagChip> currentChips = Array.Empty<BrowserTagChip>();
        BrowserTagChip activeChip;

        public BrowserDoors(Action<string> onSourceSelected, Action onAddFolder)
        {
            Spacing = 6;
            Margin = new Thickness(8, 0, 8, 6);

            // 2 columns x 3 rows of large door buttons (height ~32).
            var grid = new UniformGrid { Columns = 2, Rows = 3 };
            foreach (var (id, title, tip) in Doors)
            {
                string doorId = id;
                var icon = BrowserIcons.Icon(BrowserIcons.DoorGlyph(id), StudioTokens.TextPrimaryBrush, 14);
                var label = new TextBlock
                {
                    Text = title,
                    FontSize = StudioTokens.FontBody,
                    FontWeight = FontWeight.Medium,
                    Foreground = StudioTokens.TextPrimaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { icon, label },
                };
                var btn = StudioButtons.KeepFocus(new Button
                {
                    Content = row,
                    MinHeight = 32,
                    Height = 32,
                    Margin = new Thickness(2),
                    Padding = new Thickness(8, 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    BorderThickness = new Thickness(1),
                    Tag = doorId,
                });
                AutomationProperties.SetName(btn, title);
                ToolTip.SetTip(btn, tip);
                btn.Click += (s, e) => onSourceSelected(doorId);
                doorButtons[doorId] = btn;
                grid.Children.Add(btn);
            }

            // "More Places" folding toggle under the doors.
            moreLabel = new TextBlock
            {
                Text = "▸ More Places",
                FontSize = StudioTokens.FontCaption,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            moreToggle = StudioButtons.KeepFocus(new Button
            {
                Content = moreLabel,
                MinHeight = 26,
                Padding = new Thickness(8, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(1),
            });
            AutomationProperties.SetName(moreToggle, "More Places");
            ToolTip.SetTip(moreToggle, "Favorites, color collections, presets, folders and recent files");
            moreToggle.Click += (s, e) => SetMoreExpanded(!moreExpanded);

            addFolderButton = StudioButtons.KeepFocus(new Button
            {
                Content = "Add a Folder",
                FontSize = StudioTokens.FontCaption,
                MinHeight = 24,
                Padding = new Thickness(8, 2),
                Margin = new Thickness(4, 4, 4, 2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(1),
            });
            AutomationProperties.SetName(addFolderButton, "Add a Folder");
            ToolTip.SetTip(addFolderButton, "Add a folder to Places: its samples are indexed and searchable");
            addFolderButton.Click += (s, e) => onAddFolder();

            moreList = new StackPanel { Spacing = 1 };
            moreSection = new Border
            {
                IsVisible = false,
                Background = StudioTokens.SurfaceBaseBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4),
                Child = new ScrollViewer
                {
                    MaxHeight = 220,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = moreList,
                },
            };

            // Tag chip row under the doors (wraps in a narrow panel).
            tagBar = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                IsVisible = false,
            };
            AutomationProperties.SetName(tagBar, "Tags");

            Children.Add(grid);
            Children.Add(moreToggle);
            Children.Add(moreSection);
            Children.Add(tagBar);

            UpdateDoorStyles();
        }

        public event Action TagChanged;

        public BrowserTagChip ActiveTag => activeChip;
        public bool MoreExpanded => moreExpanded;
        public Button MoreToggleButton => moreToggle;
        public Button AddFolderButton => addFolderButton;
        public IReadOnlyDictionary<string, Button> DoorButtons => doorButtons;
        public IReadOnlyDictionary<string, Button> MoreSourceButtons => moreButtons;
        public IReadOnlyList<Button> TagButtons => tagBar.Children.OfType<Button>().ToList();

        public static bool IsDoor(string sourceId) => DoorIds.Contains(sourceId ?? "");

        public void SetMoreExpanded(bool expanded)
        {
            moreExpanded = expanded;
            moreSection.IsVisible = expanded;
            UpdateDoorStyles();
        }

        public void SetActiveSource(string sourceId, IReadOnlyList<BrowserSource> allSources = null)
        {
            activeSource = sourceId ?? DefaultSource;
            activeChip = null;
            UpdateDoorStyles(allSources);
        }

        /// <summary>Rebuilds the "More Places" list from the model's sources so nothing from Sources() is lost (#373).</summary>
        public void PopulateMorePlaces(IReadOnlyList<BrowserSource> sources, Action<string> onSourceSelected, Action<string> onRemovePlace)
        {
            moreList.Children.Clear();
            moreButtons.Clear();
            string lastSection = null;
            bool placesHeaderAdded = false;

            foreach (var src in sources)
            {
                if (DoorIds.Contains(src.Id)) continue;

                string sec = src.Section.Length > 0 ? src.Section : "Library";
                if (sec != lastSection)
                {
                    if (lastSection == "Places")
                        moreList.Children.Add(addFolderButton);
                    lastSection = sec;
                    if (sec == "Places") placesHeaderAdded = true;
                    moreList.Children.Add(new TextBlock
                    {
                        Text = sec,
                        FontSize = StudioTokens.FontCaption,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = StudioTokens.TextSecondaryBrush,
                        Margin = new Thickness(6, 4, 4, 2),
                    });
                }

                string id = src.Id;
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                int colour = id.StartsWith("col:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(4), out int c) ? c : 0;
                if (colour > 0)
                    line.Children.Add(new Border
                    {
                        Width = 9,
                        Height = 9,
                        CornerRadius = new CornerRadius(5),
                        Background = BrowserRows.ColourBrush(colour),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                line.Children.Add(new TextBlock
                {
                    Text = src.Title,
                    FontSize = StudioTokens.FontBody,
                    Foreground = StudioTokens.TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var btn = StudioButtons.KeepFocus(new Button
                {
                    Content = line,
                    MinHeight = 24,
                    Padding = new Thickness(8, 2),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    BorderThickness = new Thickness(1),
                    Tag = "src:" + id,
                });
                AutomationProperties.SetName(btn, src.Title);
                if (id.StartsWith("place:", StringComparison.Ordinal))
                {
                    string path = id[6..];
                    var remove = new MenuItem { Header = "Remove This Place" };
                    remove.Click += (s, e) => onRemovePlace(path);
                    btn.ContextMenu = new ContextMenu { ItemsSource = new[] { remove } };
                    ToolTip.SetTip(btn, path);
                }
                else
                {
                    ToolTip.SetTip(btn, src.Title);
                }
                btn.Click += (s, e) => onSourceSelected(id);
                moreButtons[id] = btn;
                moreList.Children.Add(btn);
            }

            if (lastSection == "Places" || !placesHeaderAdded)
                moreList.Children.Add(addFolderButton);

            UpdateDoorStyles(sources);
        }

        /// <summary>Updates the row of tag chips for the open door's items (#373).</summary>
        public void SetTags(IReadOnlyList<BrowserTagChip> chips)
        {
            var next = chips ?? Array.Empty<BrowserTagChip>();
            bool sameLabels = next.Count == currentChips.Count &&
                next.Select(c => c.Label).SequenceEqual(currentChips.Select(c => c.Label));
            currentChips = next;
            if (activeChip != null)
                activeChip = currentChips.FirstOrDefault(c => c.Label == activeChip.Label);

            if (sameLabels)
            {
                RefreshTagStyles();
                return;
            }

            tagBar.Children.Clear();
            tagBar.IsVisible = currentChips.Count > 0;
            foreach (var chip in currentChips)
            {
                string label = chip.Label;
                bool lit = activeChip != null && activeChip.Label == label;
                var btn = StudioButtons.KeepFocus(new Button
                {
                    Content = label,
                    FontSize = StudioTokens.FontCaption,
                    MinHeight = 24,
                    Padding = new Thickness(8, 2),
                    Margin = new Thickness(0, 0, 4, 4),
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    Tag = "tag:" + label,
                });
                StyleChip(btn, lit);
                AutomationProperties.SetName(btn, label);
                ToolTip.SetTip(btn, lit ? "Clear " + label + " filter" : "Filter by " + label);
                btn.Click += (s, e) => ToggleTagByLabel(label);
                tagBar.Children.Add(btn);
            }
        }

        void ToggleTagByLabel(string label)
        {
            var chip = currentChips.FirstOrDefault(c => c.Label == label);
            if (chip == null) return;
            activeChip = activeChip?.Label == label ? null : chip;
            RefreshTagStyles();
            TagChanged?.Invoke();
        }

        public void ClearTag()
        {
            if (activeChip == null) return;
            activeChip = null;
            RefreshTagStyles();
            TagChanged?.Invoke();
        }

        void RefreshTagStyles()
        {
            foreach (var btn in tagBar.Children.OfType<Button>())
            {
                bool lit = activeChip != null && btn.Tag as string == "tag:" + activeChip.Label;
                StyleChip(btn, lit);
                if (btn.Content is string lbl)
                    ToolTip.SetTip(btn, lit ? "Clear " + lbl + " filter" : "Filter by " + lbl);
            }
        }

        static void StyleChip(Button btn, bool lit)
        {
            btn.Background = lit ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
            btn.BorderBrush = lit ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            btn.Foreground = lit ? StudioTokens.SelectionTextBrush : StudioTokens.TextPrimaryBrush;
        }

        void UpdateDoorStyles(IReadOnlyList<BrowserSource> allSources = null)
        {
            foreach (var (id, btn) in doorButtons)
            {
                bool lit = id == activeSource;
                btn.Background = lit ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
                btn.BorderBrush = lit ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
                if (btn.Content is StackPanel sp)
                {
                    var fg = lit ? StudioTokens.SelectionTextBrush : StudioTokens.TextPrimaryBrush;
                    foreach (var child in sp.Children)
                    {
                        if (child is TextBlock tb) tb.Foreground = fg;
                        else if (child is Avalonia.Controls.Shapes.Path p) p.Stroke = fg;
                    }
                }
            }

            bool inMore = !DoorIds.Contains(activeSource);
            string activeTitle = inMore ? allSources?.FirstOrDefault(s => s.Id == activeSource)?.Title : null;
            string prefix = moreExpanded ? "▾ " : "▸ ";
            moreLabel.Text = activeTitle != null ? $"{prefix}More Places · {activeTitle}" : $"{prefix}More Places";
            moreLabel.Foreground = inMore ? StudioTokens.SelectionTextBrush : StudioTokens.TextSecondaryBrush;
            moreToggle.Background = inMore ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
            moreToggle.BorderBrush = inMore ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;

            foreach (var (id, btn) in moreButtons)
            {
                bool lit = id == activeSource;
                btn.Background = lit ? StudioTokens.SelectionFillBrush : Brushes.Transparent;
                btn.BorderBrush = lit ? StudioTokens.AccentBrush : Brushes.Transparent;
                if (btn.Content is StackPanel sp)
                {
                    var fg = lit ? StudioTokens.SelectionTextBrush : StudioTokens.TextPrimaryBrush;
                    foreach (var child in sp.Children)
                        if (child is TextBlock tb) tb.Foreground = fg;
                }
            }
        }
    }
}
