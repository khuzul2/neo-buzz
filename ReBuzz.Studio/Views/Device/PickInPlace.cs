// #373: Pick in Place pop-up for the device chain's "+" buttons. Lists only what fits the slot (machines and their
// presets), lets the user audition a selection live after 250 ms without touching the song's undo/redo history or
// modified flag, and commits through ChainAdd.Insert in one undo step on Add / Enter / double-click.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Browser;

namespace ReBuzz.Studio.Views.Device
{
    internal sealed class PickInPlaceItem
    {
        public PickInPlaceItem(IInstrument instrument, MachineEntry entry, string displayName, string quietLine, string presetName = null, BrowserItem browserItem = null)
        {
            Instrument = instrument;
            Entry = entry;
            DisplayName = displayName;
            QuietLine = quietLine ?? "";
            PresetName = presetName;
            BrowserItem = browserItem;
        }

        public IInstrument Instrument { get; }
        public MachineEntry Entry { get; }
        public string DisplayName { get; }
        public string QuietLine { get; }
        public string PresetName { get; }
        public BrowserItem BrowserItem { get; }
        public bool IsPreset => !string.IsNullOrEmpty(PresetName);
        public bool IsPlugin => Entry?.IsPlugin == true ||
            (Instrument?.Name.Length > 0 && (Instrument.MachineDLL?.Name ?? "").StartsWith("Neo Plug", StringComparison.Ordinal));
    }

    internal sealed class PickInPlacePopup
    {
        public const double PopupWidth = 460;
        public const double PopupHeight = 320;
        public const int TryDelayMs = 250;

        static readonly string[] UsefulAudioEffects =
            { "Neo EQ", "Neo Comp", "Neo Delay", "Neo Verb", "Neo Drive", "Neo Limiter", "Neo Chorus", "Neo Filter" };

        static readonly string[] UsefulNoteEffects =
            { "Neo Arp", "Neo Chord", "Neo Notes", "Neo Groove" };

        readonly ReBuzzCore core;
        readonly ChainInfo info;
        readonly int slotIndex;
        readonly ChainAddKind kind;
        readonly MachineBrowserModel model;
        readonly StudioSelection selection;
        readonly Action onClosed;

        readonly IReadOnlyList<PickInPlaceItem> machineItems;
        readonly IReadOnlyList<PickInPlaceItem> presetItems;
        readonly IReadOnlyList<(string Label, Func<MachineEntry, bool> Match)> tagDefs;

        readonly Flyout flyout;
        readonly TextBox searchBox;
        readonly WrapPanel tabBar;
        readonly ListBox itemsList;
        readonly TextBlock errorText;
        readonly Button cancelButton;
        readonly Button addButton;
        readonly DispatcherTimer tryTimer;

        readonly ManagedActionStack originalStack;
        readonly ManagedActionStack tryStack = new();
        readonly bool wasModified;
        readonly IMachine originalMachine;
        readonly IClip originalClip;

        string activeTab = "Suggested";
        bool isOpen;
        bool committed;
        bool rebuilding;
        PickInPlaceItem pendingTry;
        PickInPlaceItem triedItem;
        IMachine triedMachine;

        public PickInPlacePopup(Button anchor, ReBuzzCore core, ChainInfo info, int slotIndex, ChainAddKind kind, Action onClosed = null)
        {
            this.core = core;
            this.info = info;
            this.slotIndex = slotIndex;
            this.kind = kind;
            this.onClosed = onClosed;
            selection = StudioSelection.For(core);
            model = MachineBrowserModel.For(core, StudioHost.Current?.Registry);

            originalStack = core.SongCore.ActionStack;
            wasModified = core.Modified;
            originalMachine = selection.Machine;
            originalClip = selection.Clip;

            // Build candidate machines (only what fits the slot) and presets of those machines.
            var candidates = ChainAdd.Candidates(core, kind);
            var entryByInst = new Dictionary<IInstrument, MachineEntry>();
            foreach (var e in model.Entries)
                if (e.Gear?.Instrument != null)
                    entryByInst[e.Gear.Instrument] = e;

            var mList = new List<PickInPlaceItem>(candidates.Count);
            var candidateEntries = new List<MachineEntry>(candidates.Count);
            var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var instByName = new Dictionary<string, (IInstrument Inst, MachineEntry Entry)>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in candidates)
            {
                entryByInst.TryGetValue(c.Instrument, out var entry);
                if (entry != null) candidateEntries.Add(entry);
                string quiet = entry != null
                    ? BrowserIcons.QuietLine(entry)
                    : (c.Instrument.Name.Length > 0 && c.Instrument.Name.IndexOf('/') is > 0 and int v ? c.Instrument.Name[..v] : "");
                mList.Add(new PickInPlaceItem(c.Instrument, entry, c.DisplayName, quiet));
                string key = entry?.Name ?? ReBuzz.Core.Drop.GearNames.Display(c.Instrument);
                candidateNames.Add(key);
                if (!instByName.ContainsKey(key))
                    instByName[key] = (c.Instrument, entry);
            }
            machineItems = mList;

            var pList = new List<PickInPlaceItem>();
            foreach (var p in model.PresetItems())
            {
                if (!candidateNames.Contains(p.Id)) continue;
                if (!instByName.TryGetValue(p.Id, out var pair)) continue;
                pList.Add(new PickInPlaceItem(pair.Inst, pair.Entry, p.Name, BrowserIcons.QuietLine(p), p.Preset, p));
            }
            presetItems = pList;

            string tagSource = kind == ChainAddKind.NoteEffect ? "cat:control" : "cat:effects";
            tagDefs = BrowserTags.ForMachines(candidateEntries, tagSource);

            // Search box with place hint ("Add after Delay on Lead").
            string hint = PlaceHint(info, slotIndex, kind);
            searchBox = new TextBox
            {
                PlaceholderText = hint,
                MinHeight = 28,
                Height = 28,
                FontSize = StudioTokens.FontBody,
                Margin = new Thickness(0, 0, 0, 6),
            };
            AutomationProperties.SetName(searchBox, hint);

            tabBar = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 6),
            };
            AutomationProperties.SetName(tabBar, "Categories");
            BuildTabs();

            errorText = new TextBlock
            {
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.ErrorTextBrush,
                TextWrapping = TextWrapping.Wrap,
                IsVisible = false,
                Margin = new Thickness(0, 0, 0, 4),
            };

            itemsList = new ListBox
            {
                Background = StudioTokens.SurfaceBaseBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
            };
            AutomationProperties.SetName(itemsList, kind == ChainAddKind.NoteEffect ? "Note effects" : "Audio effects");

            cancelButton = StudioButtons.KeepFocus(new Button
            {
                Content = "Cancel",
                MinWidth = 72,
                MinHeight = 28,
                Padding = new Thickness(12, 4),
                BorderThickness = new Thickness(1),
            });
            AutomationProperties.SetName(cancelButton, "Cancel");
            ToolTip.SetTip(cancelButton, "Cancel and remove any tried device (Esc)");
            cancelButton.Click += (s, e) => Cancel();

            addButton = StudioButtons.KeepFocus(new Button
            {
                Content = "Add",
                MinWidth = 72,
                MinHeight = 28,
                Padding = new Thickness(12, 4),
                BorderThickness = new Thickness(1),
                Background = StudioTokens.SelectionFillBrush,
                BorderBrush = StudioTokens.AccentBrush,
                Foreground = StudioTokens.SelectionTextBrush,
            });
            AutomationProperties.SetName(addButton, "Add");
            ToolTip.SetTip(addButton, "Add the selected device to the chain (Enter)");
            addButton.Click += (s, e) => CommitSelected();

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 6,
                Margin = new Thickness(0, 6, 0, 0),
                Children = { cancelButton, addButton },
            };

            var layout = new DockPanel { LastChildFill = true, Width = PopupWidth - 16, Height = PopupHeight - 16 };
            DockPanel.SetDock(searchBox, Dock.Top);
            DockPanel.SetDock(tabBar, Dock.Top);
            DockPanel.SetDock(errorText, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(searchBox);
            layout.Children.Add(tabBar);
            layout.Children.Add(errorText);
            layout.Children.Add(footer);
            layout.Children.Add(itemsList);

            flyout = new Flyout
            {
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Transient,
                Content = new Border
                {
                    Width = PopupWidth,
                    Height = PopupHeight,
                    Background = StudioTokens.SurfacePanelBrush,
                    BorderBrush = StudioTokens.SurfaceBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8),
                    Child = layout,
                },
            };

            tryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TryDelayMs) };
            tryTimer.Tick += (s, e) =>
            {
                tryTimer.Stop();
                if (isOpen && pendingTry != null)
                    RunTry(pendingTry);
            };

            searchBox.TextChanged += (s, e) => Refilter(selectFirstOnQuery: true);
            itemsList.SelectionChanged += OnListSelectionChanged;
            itemsList.DoubleTapped += (s, e) => CommitSelected();

            void OnKey(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Down) { MoveSelection(1); e.Handled = true; }
                else if (e.Key == Key.Up) { MoveSelection(-1); e.Handled = true; }
                else if (e.Key == Key.Enter) { CommitSelected(); e.Handled = true; }
                else if (e.Key == Key.Escape) { Cancel(); e.Handled = true; }
            }

            searchBox.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            itemsList.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);

            flyout.Opened += (s, e) =>
            {
                isOpen = true;
                searchBox.Focus();
                Dispatcher.UIThread.Post(() => searchBox.Focus(), DispatcherPriority.Input);
            };

            flyout.Closed += (s, e) =>
            {
                tryTimer.Stop();
                isOpen = false;
                if (!committed)
                    RevertTryAndRestore();
                onClosed?.Invoke();
            };

            // Opening the pop-up inserts nothing: initial selection is empty.
            Refilter(selectFirstOnQuery: false);
            isOpen = true;
            flyout.ShowAt(anchor);
        }

        public Flyout Flyout => flyout;
        public TextBox SearchBox => searchBox;
        public ListBox ItemsList => itemsList;
        public TextBlock ErrorText => errorText;
        public Button CancelButton => cancelButton;
        public Button AddButton => addButton;
        public IReadOnlyList<Button> TabButtons => tabBar.Children.OfType<Button>().ToList();
        public bool IsOpen => isOpen;
        public string ActiveTab => activeTab;
        public PickInPlaceItem TriedItem => triedItem;
        public IMachine TriedMachine => triedMachine;
        public string PlaceHintText => searchBox.PlaceholderText ?? "";

        public ChainAddFlyout AsChainAddFlyout() => new()
        {
            Flyout = flyout,
            SearchBox = searchBox,
            ItemsList = itemsList,
            ErrorText = errorText,
        };

        /// <summary>Runs any pending 250 ms audition immediately (for deterministic tests, #373).</summary>
        internal void FlushTryForTests()
        {
            tryTimer.Stop();
            if (isOpen && pendingTry != null)
                RunTry(pendingTry);
        }

        /// <summary>Computes the place hint, e.g. "Add after Delay on Lead" (#373).</summary>
        public static string PlaceHint(ChainInfo info, int slotIndex, ChainAddKind kind)
        {
            if (info == null || info.Machines.Count == 0)
                return kind == ChainAddKind.NoteEffect ? "Add note effect" : "Add effect";

            string track = info.TrackName ?? "";
            if (slotIndex <= 0)
            {
                string first = info.Machines[0].Name;
                return track.Length > 0 && !track.Equals(first, StringComparison.OrdinalIgnoreCase)
                    ? $"Add before {first} on {track}"
                    : $"Add before {first}";
            }

            int prevIndex = Math.Min(slotIndex - 1, info.Machines.Count - 1);
            string prev = info.Machines[prevIndex].Name;
            return track.Length > 0 && !track.Equals(prev, StringComparison.OrdinalIgnoreCase)
                ? $"Add after {prev} on {track}"
                : $"Add after {prev}";
        }

        void BuildTabs()
        {
            tabBar.Children.Clear();
            var names = new List<string> { "Suggested" };
            foreach (var (label, _) in tagDefs) names.Add(label);
            if (presetItems.Count > 0) names.Add("Presets");

            foreach (var name in names)
            {
                string tabName = name;
                bool lit = tabName == activeTab;
                var btn = StudioButtons.KeepFocus(new Button
                {
                    Content = tabName,
                    FontSize = StudioTokens.FontCaption,
                    MinHeight = 24,
                    Padding = new Thickness(8, 2),
                    Margin = new Thickness(0, 0, 4, 4),
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    Tag = "tab:" + tabName,
                });
                StyleTab(btn, lit);
                AutomationProperties.SetName(btn, tabName);
                ToolTip.SetTip(btn, "Show " + tabName);
                btn.Click += (s, e) => SelectTab(tabName);
                tabBar.Children.Add(btn);
            }
        }

        public void SelectTab(string tabName)
        {
            if (tabName == activeTab) return;
            activeTab = tabName;
            foreach (var btn in tabBar.Children.OfType<Button>())
                StyleTab(btn, btn.Tag as string == "tab:" + activeTab);
            Refilter(selectFirstOnQuery: false);
        }

        static void StyleTab(Button btn, bool lit)
        {
            btn.Background = lit ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
            btn.BorderBrush = lit ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            btn.Foreground = lit ? StudioTokens.SelectionTextBrush : StudioTokens.TextPrimaryBrush;
        }

        IReadOnlyList<PickInPlaceItem> CurrentItems()
        {
            string query = (searchBox.Text ?? "").Trim();
            if (query.Length > 0)
            {
                var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                bool MatchesQuery(PickInPlaceItem item)
                {
                    string hay = item.DisplayName + " " + item.QuietLine + " " + (item.Entry?.Name ?? "") + " " +
                                 (item.Entry?.Category ?? "") + " " + (item.Entry?.UseFor ?? "") + " " +
                                 (item.Entry != null ? string.Join(" ", item.Entry.Tags) : "");
                    return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
                }
                return machineItems.Where(MatchesQuery).Concat(presetItems.Where(MatchesQuery)).ToList();
            }

            if (activeTab == "Presets")
                return presetItems;

            if (activeTab == "Suggested")
                return BuildSuggested();

            var def = tagDefs.FirstOrDefault(t => t.Label == activeTab);
            if (def.Match != null)
                return machineItems.Where(m => m.Entry != null && def.Match(m.Entry)).ToList();

            return machineItems;
        }

        IReadOnlyList<PickInPlaceItem> BuildSuggested()
        {
            var result = new List<PickInPlaceItem>();
            var seen = new HashSet<PickInPlaceItem>();
            void Add(PickInPlaceItem item)
            {
                if (item != null && seen.Add(item)) result.Add(item);
            }

            // 1. Favorites that fit the slot.
            foreach (var fav in model.Favourites)
                Add(machineItems.FirstOrDefault(m => m.Entry?.Name.Equals(fav, StringComparison.OrdinalIgnoreCase) == true));

            // 2. Recents that fit the slot.
            foreach (var rec in model.Recents)
                Add(machineItems.FirstOrDefault(m => m.Entry?.Name.Equals(rec, StringComparison.OrdinalIgnoreCase) == true));

            // 3. Short useful set for the slot.
            var useful = kind == ChainAddKind.NoteEffect ? UsefulNoteEffects : UsefulAudioEffects;
            foreach (var name in useful)
                Add(machineItems.FirstOrDefault(m =>
                    m.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    m.Entry?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true));

            // 4. Fill with remaining candidates if the list is very short.
            foreach (var m in machineItems)
                if (result.Count < 8) Add(m);

            return result;
        }

        void Refilter(bool selectFirstOnQuery)
        {
            var items = CurrentItems();
            rebuilding = true;
            try
            {
                var rows = items.Select(BuildRow).ToList();
                itemsList.ItemsSource = rows;
                errorText.IsVisible = false;

                string query = (searchBox.Text ?? "").Trim();
                if (selectFirstOnQuery && query.Length > 0 && rows.Count > 0)
                    itemsList.SelectedIndex = 0;
                else if (triedItem != null && rows.FirstOrDefault(r => ReferenceEquals(r.DataContext, triedItem)) is { } match)
                    itemsList.SelectedItem = match;
                else
                    itemsList.SelectedIndex = -1;
            }
            finally
            {
                rebuilding = false;
            }
            UpdateAddButton();
            if (selectFirstOnQuery && isOpen && SelectedItem is { IsPlugin: false } selected)
            {
                tryTimer.Stop();
                pendingTry = selected;
                tryTimer.Start();
            }
        }

        ListBoxItem BuildRow(PickInPlaceItem item)
        {
            var tile = item.BrowserItem != null
                ? BrowserIcons.TileOf(item.BrowserItem)
                : BrowserIcons.TileOf(item.Entry);
            DockPanel.SetDock(tile, Dock.Left);

            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = item.DisplayName,
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.Medium,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (item.QuietLine.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.QuietLine,
                    FontSize = StudioTokens.FontCaption,
                    Foreground = StudioTokens.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(right, Dock.Right);

            var status = new TextBlock
            {
                FontSize = StudioTokens.FontCaption,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 2, 0),
                Tag = "status",
            };
            ApplyStatusText(status, item);
            right.Children.Add(status);

            bool fav = IsFavorite(item);
            var star = StudioButtons.KeepFocus(StudioButtons.Icon(new Button
            {
                Content = fav ? "★" : "☆",
                Foreground = fav ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            }, (fav ? "Unfavorite " : "Favorite ") + item.DisplayName, fav ? "Remove from favorites" : "Add to favorites"));
            star.Click += (s, a) =>
            {
                ToggleFavorite(item);
                bool nowFav = IsFavorite(item);
                star.Content = nowFav ? "★" : "☆";
                star.Foreground = nowFav ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
            };
            right.Children.Add(star);

            var row = new ListBoxItem
            {
                Content = new DockPanel { LastChildFill = true, Children = { tile, right, stack } },
                DataContext = item,
                Tag = item.IsPreset ? $"preset:{item.Entry?.Name}/{item.PresetName}" : $"gear:{item.Entry?.Name ?? item.DisplayName}",
                Padding = new Thickness(8, 4, 4, 4),
                MinHeight = 40,
            };
            AutomationProperties.SetName(row, item.DisplayName);
            // The selected row is filled with the accent: its texts take the color meant for that, or the Light theme's dark text could not be read.
            void Paint()
            {
                bool on = row.IsSelected;
                for (int i = 0; i < stack.Children.Count; i++)
                    ((TextBlock)stack.Children[i]).Foreground = on ? StudioTokens.SelectionTextBrush : i == 0 ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
                status.Foreground = on ? StudioTokens.SelectionTextBrush : StudioTokens.TextSecondaryBrush;
                star.Foreground = on ? StudioTokens.SelectionTextBrush : IsFavorite(item) ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
            }
            row.PropertyChanged += (s, e) => { if (e.Property == ListBoxItem.IsSelectedProperty) Paint(); };
            star.Click += (s, a) => Paint();
            Paint();
            return row;
        }

        void ApplyStatusText(TextBlock status, PickInPlaceItem item)
        {
            if (ReferenceEquals(item, triedItem) && triedMachine != null)
            {
                status.Text = "playing now";
                status.IsVisible = true;
            }
            else if (item.IsPlugin)
            {
                status.Text = "Add to hear it";
                status.IsVisible = true;
            }
            else
            {
                status.Text = "";
                status.IsVisible = false;
            }
        }

        void RefreshRowStatuses()
        {
            if (itemsList.ItemsSource is not IEnumerable<ListBoxItem> rows) return;
            foreach (var row in rows)
            {
                if (row.DataContext is not PickInPlaceItem item) continue;
                if (row.Content is DockPanel dp)
                {
                    foreach (var child in dp.Children)
                    {
                        if (child is StackPanel sp)
                        {
                            foreach (var c in sp.Children)
                                if (c is TextBlock tb && tb.Tag as string == "status")
                                    ApplyStatusText(tb, item);
                        }
                    }
                }
            }
        }

        bool IsFavorite(PickInPlaceItem item)
        {
            if (item.BrowserItem != null) return model.IsFavourite(item.BrowserItem);
            if (item.Entry != null) return model.IsFavourite(item.Entry);
            return false;
        }

        void ToggleFavorite(PickInPlaceItem item)
        {
            if (item.BrowserItem != null) model.ToggleFavourite(item.BrowserItem);
            else if (item.Entry != null) model.ToggleFavourite(item.Entry);
        }

        PickInPlaceItem SelectedItem => (itemsList.SelectedItem as ListBoxItem)?.DataContext as PickInPlaceItem;

        void UpdateAddButton() => addButton.IsEnabled = SelectedItem != null;

        void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateAddButton();
            if (rebuilding || !isOpen) return;

            var item = SelectedItem;
            tryTimer.Stop();
            pendingTry = null;

            if (item == null || item.IsPlugin)
                return;

            pendingTry = item;
            tryTimer.Start();
        }

        void MoveSelection(int delta)
        {
            int count = itemsList.ItemCount;
            if (count <= 0) return;
            int current = itemsList.SelectedIndex;
            int next = current < 0 ? (delta > 0 ? 0 : count - 1) : Math.Clamp(current + delta, 0, count - 1);
            itemsList.SelectedIndex = next;
            itemsList.ScrollIntoView(next);
        }

        // ------------------------------------------------------------------ live audition (try)

        /// <summary>
        /// Runs a try or undo-of-try on a temporary ManagedActionStack so the song's real undo/redo stack
        /// and Modified flag are never touched or truncated (#373).
        /// </summary>
        void WithTryStack(Action work)
        {
            var song = core.SongCore;
            song.ActionStack = tryStack;
            try
            {
                work();
            }
            finally
            {
                song.ActionStack = originalStack;
                core.Modified = wasModified;
            }
        }

        void UndoTryOnCurrentStack()
        {
            while (tryStack.CanUndo)
                tryStack.Undo();
            tryStack.Clear();
            triedMachine = null;
            triedItem = null;
        }

        void RunTry(PickInPlaceItem item)
        {
            if (!isOpen || item == null || item.IsPlugin) return;
            if (ReferenceEquals(item, triedItem) && triedMachine != null) return;

            string err = null;
            IMachine created = null;
            bool ok = false;

            WithTryStack(() =>
            {
                if (triedMachine != null)
                    UndoTryOnCurrentStack();

                ok = ChainAdd.Insert(core, info, slotIndex, kind, item.Instrument, out created, out err, item.PresetName);
                if (!ok)
                    UndoTryOnCurrentStack();
            });

            // Keep original studio selection until the user commits with Add.
            selection.Set(originalMachine, originalClip, null);

            if (ok && created != null)
            {
                triedItem = item;
                triedMachine = created;
                errorText.IsVisible = false;
            }
            else
            {
                triedItem = null;
                triedMachine = null;
                errorText.Text = err ?? "Could not try " + item.DisplayName + ".";
                errorText.IsVisible = true;
            }
            RefreshRowStatuses();
        }

        void RevertTryAndRestore()
        {
            if (triedMachine != null || tryStack.CanUndo)
                WithTryStack(UndoTryOnCurrentStack);
            core.SongCore.ActionStack = originalStack;
            core.Modified = wasModified;
            selection.Set(originalMachine, originalClip, null);
        }

        // ------------------------------------------------------------------ commit & cancel

        public void Cancel()
        {
            tryTimer.Stop();
            committed = false;
            RevertTryAndRestore();
            flyout.Hide();
        }

        public bool CommitSelected()
        {
            var item = SelectedItem;
            if (item == null) return false;

            tryTimer.Stop();
            pendingTry = null;

            // Remove any tried machine first on the temporary stack so the real insert runs cleanly on originalStack.
            if (triedMachine != null || tryStack.CanUndo)
                WithTryStack(UndoTryOnCurrentStack);

            bool ok = ChainAdd.Insert(core, info, slotIndex, kind, item.Instrument, out var created, out string err, item.PresetName);
            if (!ok || created == null)
            {
                errorText.Text = err ?? "Could not add " + item.DisplayName + ".";
                errorText.IsVisible = true;
                RefreshRowStatuses();
                return false;
            }

            if (item.Entry != null)
                model.MarkUsed(item.Entry);

            committed = true;
            flyout.Hide();
            return true;
        }
    }

    internal static class PickInPlace
    {
        /// <summary>Opens the Pick in Place pop-up anchored to a device chain "+" button (#373).</summary>
        public static PickInPlacePopup Open(Button anchor, ReBuzzCore core, ChainInfo info, int slotIndex, ChainAddKind kind, Action onClosed = null) =>
            new(anchor, core, info, slotIndex, kind, onClosed);
    }
}
