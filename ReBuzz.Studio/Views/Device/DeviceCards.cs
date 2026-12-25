// Fork (docs/specs/ux-overhaul.md, the parameter panel, layout D): Knobs mode. A section is a card (the Neo editors' Section): its choices
// (strips, toggles, drop-downs) on top, two to a row where they fit, then its knobs in one grid. Docked, the cards sit in one row that
// scrolls sideways at the panel's height, and a card is never taller than the panel: a section that doesn't fit splits ("Voice", "Voice (continued)"), and
// nothing scrolls down unless the panel is shorter than one row of knobs. Floating, the cards are sized to their content and flow to fill the
// width (CardFlow: as many columns as fit, filled column by column in the sections' order). The track table is the last card. Cells are made once per parameter and moved between rebuilds (a search keeps typing fast
// on a machine with hundreds of parameters).

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal sealed class DeviceCards : Border
    {
        readonly IMachine machine;
        readonly ReBuzzCore core;
        readonly NeoColor accent;
        readonly Dictionary<DeviceParam, DeviceCell> cells = new();
        readonly List<(DeviceCard Card, Border Control)> shown = new();
        readonly ScrollViewer scroller;
        Panel host;
        readonly DeviceList table;
        Border tableCard, tableCardControl;
        DeviceSection tableSection;
        bool sideways;
        // What the cards were last asked to show, for a split that follows the panel's height.
        IReadOnlyList<DeviceCard> lastCards = Array.Empty<DeviceCard>();
        List<int> lastColumns = new();
        double splitHeight = -1;
        // What the height model was short by, measured on the real cards (fonts and themes differ from the model's numbers), added to the chrome.
        double chromeFix;
        int calibrations;
        bool verifying;
        ScrollViewer tableScroller;

        /// <summary>The height of a card's frame around its content: the section's margin, border, padding and title.</summary>
        public const double CardChrome = 44, CardChromeWidth = 30, ScrollBarRoom = 18;

        public DeviceCards(IMachine machine, NeoColor accent)
        {
            this.machine = machine;
            this.accent = accent;
            core = DeviceEdits.CoreOf(machine);
            table = new DeviceList(machine) { Embedded = true };
            table.FocusChanged += p => FocusChanged?.Invoke(p);
            host = new CardFlow();
            scroller = new ScrollViewer
            {
                Content = host,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
                AllowAutoHide = false,       // the sideways bar takes its own row: it never lies over the cards' last row
            };
            // The sideways bar wears the panel's edge colour on a track that is not a colour of its own (it was the theme's light grey).
            foreach (var key in new[] { "ScrollBarTrackFill", "ScrollBarTrackFillPointerOver", "ScrollBarBackground" }) scroller.Resources[key] = Avalonia.Media.Brushes.Transparent;
            foreach (var key in new[] { "ScrollBarThumbFill", "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed" }) scroller.Resources[key] = ReBuzz.Studio.Shell.Design.StudioTokens.SurfaceBorderBrush;
            Child = scroller;
            SizeChanged += (s, e) => { if (sideways && Math.Abs(e.NewSize.Height - splitHeight) > 1 && lastCards.Count > 0) SetCards(lastCards, tableSection, lastColumns); };
            Avalonia.Automation.AutomationProperties.SetName(this, "Knobs");
        }

        public ScrollViewer Scroller => scroller;

        /// <summary>The cards in view, in order (tests).</summary>
        public IReadOnlyList<(DeviceCard Card, Border Control)> Shown => shown;

        /// <summary>The track table card, or null.</summary>
        public Border TableCard => tableCard;

        public DeviceList Table => table;

        /// <summary>The menu opened last (tests).</summary>
        public ContextMenu LastMenu { get; private set; }

        public bool Sideways => sideways;

        /// <summary>The + Add Tap / + Add Track button shown when Tracks == 0 and MaxTracks > 0, or null.</summary>
        public Button AddTrackButton { get; private set; }

        /// <summary>A control was touched: the explain strip speaks of its parameter.</summary>
        public event Action<DeviceParam> FocusChanged;

        /// <summary>The menu changed something the view shows (a pin, a reset).</summary>
        public event Action Changed;

        /// <summary>The + Add button added the first track/tap: the view rebuilds its layout.</summary>
        public event Action TrackAdded;

        /// <summary>Docked: one row of cards, scrolling sideways. Else they wrap.</summary>
        public void SetSideways(bool on)
        {
            if (sideways == on) return;
            sideways = on;
            var items = host.Children.ToList();
            host.Children.Clear();
            Panel next = on ? new StackPanel { Orientation = Orientation.Horizontal } : new CardFlow();
            scroller.Content = next;
            host = next;
            foreach (var c in items) { next.Children.Add(c); if (c is Control cc) cc.VerticalAlignment = on ? VerticalAlignment.Stretch : VerticalAlignment.Top; }
            scroller.HorizontalScrollBarVisibility = on ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            scroller.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            splitHeight = -1;
        }

        /// <summary>Docked, the panel is shorter than a card with one row of knobs: only then does it scroll down.</summary>
        public bool ScrollsDown => scroller.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && sideways;

        Panel Host => host;

        /// <summary>The room a docked card has: the panel's height less the sideways scroll bar's; infinity when it isn't docked or isn't laid out yet.</summary>
        double RoomHeight => sideways && Bounds.Height > 1 ? Math.Max(0, Bounds.Height - ScrollBarRoom) : double.PositiveInfinity;

        /// <summary>Shows these cards, and the track table's columns after them.</summary>
        public void SetCards(IReadOnlyList<DeviceCard> cards, DeviceSection tableSection, List<int> tableColumns)
        {
            if (!verifying) calibrations = 0;
            lastCards = cards;
            lastColumns = tableColumns;
            splitHeight = sideways ? Bounds.Height : -1;
            foreach (var cell in cells.Values) if (cell.Parent is Panel p) p.Children.Remove(cell);
            Host.Children.Clear();
            shown.Clear();
            // A section whose choices are all toggles/triggers has no strip to line them up with: they lose the label row over them (UX47).
            foreach (var group in cards.GroupBy(c => c.Section))
            {
                var choices = group.SelectMany(c => c.Choices).ToList();
                bool onlyToggles = choices.Count > 0 && choices.All(c => c.Kind is DeviceKind.Toggle or DeviceKind.Trigger);
                foreach (var c in choices) CellOf(c).TrimToggle(onlyToggles);
            }
            double room = RoomHeight;
            foreach (var card in double.IsInfinity(room) ? cards : Fit(cards, room))
            {
                var section = Build(card);
                Host.Children.Add(section);
                shown.Add((card, section));
            }
            if (sideways)
            {
                // Scrolls down only where the panel can't hold even a card with one row of knobs.
                double least = CardChrome + chromeFix + KnobRowHeight(cards.SelectMany(c => c.Knobs).Take(1).ToList());
                scroller.VerticalScrollBarVisibility = !double.IsInfinity(room) && room < least ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            }
            this.tableSection = tableSection;
            tableCard = null;
            AddTrackButton = null;
            if (tableSection != null && tableColumns.Count > 0)
            {
                if (tableSection.Tracks == 0)
                {
                    string cols = string.Join(", ", tableColumns.Take(4).Select(c => tableSection.Params[c].Label)) + (tableColumns.Count > 4 ? "…" : "");
                    string label = DeviceLayout.AddTrackLabel(machine);
                    var addBtn = new Button
                    {
                        Content = label,
                        MinHeight = 0,
                        Height = 26,
                        Padding = new Thickness(12, 0),
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    Avalonia.Automation.AutomationProperties.SetName(addBtn, label);
                    addBtn.Click += (s, e) =>
                    {
                        DeviceMenus.SetTrackCount(machine, 1);
                        TrackAdded?.Invoke();
                    };
                    AddTrackButton = addBtn;
                    var emptyPanel = new StackPanel
                    {
                        Spacing = 8,
                        MinWidth = DeviceCell.CellWidth * 2,
                        Margin = new Thickness(2, 4, 2, 4),
                        Children =
                        {
                            new TextBlock
                            {
                                Text = cols.Length > 0 ? $"Each track adds: {cols}." : "No tracks active yet.",
                                FontSize = 11,
                                Foreground = ReBuzz.Studio.Shell.Design.StudioTokens.TextSecondaryBrush,
                                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                                MaxWidth = DeviceCell.CellWidth * 3.5,
                            },
                            addBtn,
                        },
                    };
                    var zeroCard = new Section("Tracks (0)", accent, emptyPanel)
                    {
                        VerticalAlignment = sideways ? VerticalAlignment.Stretch : VerticalAlignment.Top,
                    };
                    tableCard = zeroCard;
                    Host.Children.Add(tableCard);
                }
                else
                {
                    table.SetItems(new DeviceItem[] { new TableItem(tableSection, tableColumns) });
                    if (tableScroller == null)
                    {
                        tableScroller = new ScrollViewer
                        {
                            Content = table,
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            AllowAutoHide = false,
                            Focusable = false,
                        };
                        tableCardControl = new Section(tableSection.Name, accent, tableScroller);
                    }
                    tableCardControl.VerticalAlignment = sideways ? VerticalAlignment.Stretch : VerticalAlignment.Top;
                    // Docked, the table card is cut to the panel like the others: what doesn't fit scrolls inside the card.
                    tableScroller.MaxHeight = double.IsInfinity(room) ? double.PositiveInfinity : Math.Max(DeviceItem.RowHeight * 2, room - CardChrome - chromeFix);
                    tableCard = tableCardControl;
                    Host.Children.Add(tableCard);
                }
            }
            scroller.Offset = default;
            if (sideways && !verifying) { LayoutUpdated -= Verify; LayoutUpdated += Verify; }
        }

        /// <summary>
        /// After the first layout of docked cards: a card taller than the room means the model's chrome was short on this machine's fonts;
        /// add the difference and split again (a few times at most), so nothing clips under the bar.
        /// </summary>
        void Verify(object sender, EventArgs e)
        {
            if (!sideways || shown.Count == 0 || Bounds.Height < 1) return;
            LayoutUpdated -= Verify;
            if (shown.Any(s => !s.Control.IsMeasureValid)) { LayoutUpdated += Verify; return; }
            double room = RoomHeight;
            double over = Math.Max(shown.Max(s => s.Control.DesiredSize.Height), tableCard?.DesiredSize.Height ?? 0) - room;
            if (over <= 0.5 || calibrations >= 3 || chromeFix > 40) return;
            calibrations++;
            chromeFix += Math.Ceiling(over);
            verifying = true;
            try { SetCards(lastCards, tableSection, lastColumns); }
            finally { verifying = false; }
            LayoutUpdated -= Verify;
            LayoutUpdated += Verify;
        }

        double KnobRowHeight(IReadOnlyList<DeviceParam> knobs) => knobs.Count == 0 ? DeviceKnob.Diameter + 34 : knobs.Max(k => CellOf(k).Height);

        /// <summary>The columns a docked card gets (what Build gives it), so the height model packs the choices as they will be drawn.</summary>
        int ColsFor(IReadOnlyList<DeviceParam> choices, IReadOnlyList<DeviceParam> knobs)
        {
            double widest = choices.Count == 0 ? 0 : choices.Max(p => CellOf(p).Width);
            int cols = Math.Max(1, Math.Max(Math.Min(knobs.Count, DeviceCard.Columns), (int)Math.Ceiling(widest / DeviceCell.CellWidth - 0.001)));
            if (knobs.Count == 0 && choices.Count > 0) cols = Math.Max(cols, 2);
            return cols;
        }

        /// <summary>The height of a card holding these choices and knobs, in <paramref name="cols"/> columns.</summary>
        double HeightOf(IReadOnlyList<DeviceParam> choices, IReadOnlyList<DeviceParam> knobs, int cols, double knobRow)
        {
            double h = CardChrome + chromeFix, x = 0, row = 0;
            foreach (var c in choices)
            {
                var cell = CellOf(c);
                if (x > 0 && x + cell.Width > cols * DeviceCell.CellWidth + 0.5) { h += row; x = 0; row = 0; }
                x += cell.Width;
                row = Math.Max(row, cell.Height);
            }
            h += row;
            if (knobs.Count > 0) h += ((knobs.Count + cols - 1) / cols) * knobRow;
            return h;
        }

        /// <summary>
        /// A docked section's cards, each no taller than the room: a section is cut into as few as it takes, its choices first, then its
        /// knobs (a card holds at least one thing; a panel too short for one row of knobs scrolls instead).
        /// </summary>
        List<DeviceCard> Fit(IReadOnlyList<DeviceCard> cards, double room)
        {
            var result = new List<DeviceCard>();
            foreach (var group in cards.GroupBy(c => c.Section))
            {
                var all = group.SelectMany(c => c.Params).ToList();
                var choices = all.Where(p => p.IsChoice).ToList();
                var knobs = AmountMixFirst(all.Where(p => !p.IsChoice)).ToList();
                double knobRow = KnobRowHeight(knobs);
                var chunks = new List<(List<DeviceParam> Choices, List<DeviceParam> Knobs)>();
                var cc = new List<DeviceParam>();
                var kk = new List<DeviceParam>();
                foreach (var c in choices)
                {
                    cc.Add(c);
                    if (cc.Count > 1 && HeightOf(cc, kk, ColsFor(cc, kk), knobRow) > room)
                    {
                        cc.RemoveAt(cc.Count - 1);
                        chunks.Add((cc, kk));
                        cc = new List<DeviceParam> { c };
                        kk = new List<DeviceParam>();
                    }
                }
                foreach (var k in knobs)
                {
                    kk.Add(k);
                    if ((kk.Count > 1 || cc.Count > 0) && (kk.Count - 1) % DeviceCard.Columns == 0 && HeightOf(cc, kk, ColsFor(cc, kk), knobRow) > room)
                    {
                        kk.RemoveAt(kk.Count - 1);
                        chunks.Add((cc, kk));
                        cc = new List<DeviceParam>();
                        kk = new List<DeviceParam> { k };
                    }
                }
                if (cc.Count > 0 || kk.Count > 0 || chunks.Count == 0) chunks.Add((cc, kk));
                int n = chunks.Count;
                for (int i = 0; i < n; i++)
                    result.Add(new DeviceCard
                    {
                        Section = group.Key,
                        Index = i,
                        Count = n,
                        Title = DeviceCard.TitleOf(group.Key.Name, i, n),
                        Params = chunks[i].Choices.Concat(chunks[i].Knobs).ToList(),
                    });
            }
            return result;
        }

        /// <summary>An effect's Amount and Mix (the shared helper's two knobs) come first in their card, in that order (UX47); the rest keep theirs.</summary>
        internal static IEnumerable<DeviceParam> AmountMixFirst(IEnumerable<DeviceParam> knobs)
        {
            var list = knobs.ToList();
            int Rank(DeviceParam p) => string.Equals(p.FullName, "Amount", StringComparison.OrdinalIgnoreCase) ? 0 : string.Equals(p.FullName, "Mix", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
            return list.Select((p, i) => (p, i)).OrderBy(x => Rank(x.p)).ThenBy(x => x.i).Select(x => x.p);
        }

        /// <summary>One card: its choices on top (flowing, so two share a row where they fit), then its knobs in a grid.</summary>
        Section Build(DeviceCard card)
        {
            var choices = card.Choices.ToList();
            var knobs = AmountMixFirst(card.Knobs).ToList();
            var top = new WrapPanel { Orientation = Orientation.Horizontal };
            var grid = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var p in choices) top.Children.Add(CellOf(p));
            foreach (var p in knobs) grid.Children.Add(CellOf(p));
            var stack = new StackPanel { Children = { top, grid }, HorizontalAlignment = HorizontalAlignment.Left };
            if (choices.Count == 0) top.IsVisible = false;
            if (knobs.Count == 0) grid.IsVisible = false;
            foreach (var p in card.Params) CellOf(p).RefreshMarks();
            double widest = choices.Count == 0 ? 0 : choices.Max(p => CellOf(p).Width);
            int minCols = Math.Max(1, Math.Max(Math.Min(knobs.Count, DeviceCard.Columns), (int)Math.Ceiling(widest / DeviceCell.CellWidth - 0.001)));
            if (knobs.Count == 0 && choices.Count > 0) minCols = Math.Max(minCols, 2);
            int maxCols = sideways ? minCols : Math.Max(minCols, Math.Min(MaxColumns, knobs.Count));
            var info = new CardInfo
            {
                MinCols = minCols,
                MaxCols = maxCols,
                Group = card.Section,
                SetCols = n => { top.Width = grid.Width = n * DeviceCell.CellWidth; },
            };
            info.SetCols(minCols);
            // Docked, a card is as tall as the band (the bar's room less); floating it is as tall as its content.
            return new Section(card.Title, accent, stack) { VerticalAlignment = sideways ? VerticalAlignment.Stretch : VerticalAlignment.Top, Tag = info };
        }

        /// <summary>The widest a floating card grows (its knobs in this many columns).</summary>
        public const int MaxColumns = 8;

        DeviceCell CellOf(DeviceParam p)
        {
            if (!cells.TryGetValue(p, out var cell))
            {
                cell = new DeviceCell(machine, p, core, accent, Menu, q => FocusChanged?.Invoke(q));
                cells[p] = cell;
            }
            return cell;
        }

        /// <summary>The cell of a parameter (made when asked), for tests and the jump.</summary>
        public DeviceCell Cell(DeviceParam p) => cells.TryGetValue(p, out var c) ? c : null;

        void Menu(DeviceCell cell)
        {
            var menu = DeviceMenus.ForParam(machine, cell.Param, cell.BeginType, () => Changed?.Invoke());
            LastMenu = menu;
            menu.Open(cell);
        }

        /// <summary>Scrolls to the section's first card: its left edge when sideways, its top else. False if no card shows it.</summary>
        public bool JumpTo(DeviceSection section)
        {
            Control target = section == tableSection && tableCard != null ? tableCard : shown.FirstOrDefault(s => s.Card.Section == section).Control;
            if (target == null) return false;
            var at = target.TranslatePoint(new Point(0, 0), Host);
            if (at == null) return false;
            scroller.Offset = sideways ? new Vector(Math.Max(0, at.Value.X - 4), scroller.Offset.Y) : new Vector(scroller.Offset.X, Math.Max(0, at.Value.Y - 4));
            return true;
        }

        /// <summary>The card whose left (sideways) or top edge is the scroll position: what a chip jump landed on (tests).</summary>
        public DeviceCard LeadingCard()
        {
            double edge = sideways ? scroller.Offset.X : scroller.Offset.Y;
            foreach (var (card, control) in shown)
            {
                var at = control.TranslatePoint(new Point(0, 0), Host);
                if (at != null && (sideways ? at.Value.X : at.Value.Y) >= edge - 8) return card;
            }
            return null;
        }

        /// <summary>A gesture or an editor is open somewhere in the cards.</summary>
        public bool Busy => cells.Values.Any(c => c.Parent != null && c.Busy) || table.Dragging || table.IsTyping;

        /// <summary>Shows what moved outside the controls (automation, a preset, the machine itself).</summary>
        public void Poll()
        {
            foreach (var (card, _) in shown)
                foreach (var p in card.Params)
                    if (cells.TryGetValue(p, out var cell) && !cell.Busy) cell.Sync();
            table.Poll();
        }
    }

    /// <summary>How wide a card goes: its columns of knobs, from what its content needs to what its knobs can use.</summary>
    internal sealed class CardInfo
    {
        public int MinCols, MaxCols, Cols;
        /// <summary>What the card belongs to (its section): a section's cards stay in one column where they can.</summary>
        public object Group;
        /// <summary>Width a row's leftover gives this card's frame beyond its columns.</summary>
        public double Extra;
        public Action<int> SetCols;

        public double Width(int cols) => cols * DeviceCell.CellWidth + DeviceCards.CardChromeWidth;
    }

    /// <summary>
    /// The floating cards, in columns filled one after the other in the cards' order (UX39): the window is cut into equal columns (as many as the
    /// widest card's content allows), the cards are cut into that many runs, each run a column, so the order reads down the first column, then
    /// down the next, as the sections are in the list. The cuts balance the columns' heights and fall between sections where the heights allow
    /// (a section's parts stay together). A card takes as many columns of knobs as its column has room for (up to what its knobs can use), so
    /// the columns fill the width. A card without a <see cref="CardInfo"/> (the track table) is as wide as it is, spans the columns it needs and
    /// goes under them all.
    /// </summary>
    internal sealed class CardFlow : Panel
    {
        /// <summary>The cards of each column, top to bottom, as indexes of the visible children (tests).</summary>
        public IReadOnlyList<IReadOnlyList<int>> Columns { get; private set; } = Array.Empty<IReadOnlyList<int>>();

        static CardInfo InfoOf(Control c) => c.Tag as CardInfo;

        List<Rect> placed = new();

        /// <summary>The cuts of a run of heights into at most <paramref name="k"/> columns: the start index of each column after the first, the tallest column least (a cut only where <paramref name="canCut"/> allows).</summary>
        internal static List<int> Cuts(IReadOnlyList<double> heights, Func<int, bool> canCut, int k, out double tallest)
        {
            int n = heights.Count;
            var sum = new double[n + 1];
            for (int i = 0; i < n; i++) sum[i + 1] = sum[i] + heights[i];
            // best[j, i]: the least tallest column holding the first i cards in j columns; from[j, i]: where the last of them starts.
            var best = new double[k + 1, n + 1];
            var from = new int[k + 1, n + 1];
            for (int j = 0; j <= k; j++) for (int i = 0; i <= n; i++) best[j, i] = double.PositiveInfinity;
            best[0, 0] = 0;
            for (int j = 1; j <= k; j++)
                for (int i = 0; i <= n; i++)
                    for (int c = i; c >= 0; c--)      // later cuts first: of equal columns, the first ones are the full ones
                    {
                        if (c > 0 && c < n && !canCut(c)) continue;
                        if (double.IsPositiveInfinity(best[j - 1, c])) continue;
                        double v = Math.Max(best[j - 1, c], sum[i] - sum[c]);
                        if (v < best[j, i] - 0.01) { best[j, i] = v; from[j, i] = c; }
                    }
            tallest = best[k, n];
            var cuts = new List<int>();
            if (double.IsPositiveInfinity(tallest)) return cuts;
            for (int j = k, i = n; j >= 1; j--)
            {
                int c = from[j, i];
                if (j > 1) cuts.Add(c);
                i = c;
            }
            cuts.Reverse();
            return cuts;
        }

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? 1e6 : available.Width;
            var kids = Children.OfType<Control>().Where(c => c.IsVisible).ToList();
            foreach (var c in kids) if (InfoOf(c) == null) { c.Width = double.NaN; c.Measure(Size.Infinity); }
            // The column: the widest a card needs at its narrowest, as many of them as the width holds, then shared out evenly.
            double need = kids.Select(c => InfoOf(c) is { } i ? i.Width(i.MinCols) : 0).DefaultIfEmpty(0).Max();
            int k = need <= 0 || width >= 1e6 ? 1 : Math.Max(1, (int)Math.Floor(width / need));
            double colW = need <= 0 ? width : (width >= 1e6 ? need : width / k);
            if (colW > width) colW = width;
            var flow = new List<int>();     // the cards with a width of their own, in order: they fill the columns
            var tail = new List<int>();     // the others (the track table): under the columns
            for (int n = 0; n < kids.Count; n++)
            {
                var c = kids[n];
                if (InfoOf(c) is { } info)
                {
                    int fit = (int)Math.Floor((colW - DeviceCards.CardChromeWidth + 0.5) / DeviceCell.CellWidth);
                    info.Cols = Math.Clamp(fit, info.MinCols, Math.Max(info.MinCols, info.MaxCols));
                    info.SetCols(info.Cols);
                    c.Width = colW - 8 >= info.Width(info.Cols) - 8 ? colW - 8 : double.NaN;      // 8: the card's margin
                    flow.Add(n);
                }
                else tail.Add(n);
                c.Measure(Size.Infinity);
            }
            var heights = flow.Select(n => kids[n].DesiredSize.Height).ToList();
            // Cuts between sections where the tallest column stays within a quarter of what cutting anywhere gives; else anywhere.
            var anywhere = Cuts(heights, _ => true, k, out double free);
            var between = Cuts(heights, i => !Equals(InfoOf(kids[flow[i]])?.Group, InfoOf(kids[flow[i - 1]])?.Group), k, out double kept);
            var cuts = !double.IsPositiveInfinity(kept) && kept <= free * 1.25 + 1 ? between : anywhere;
            placed = new Rect[kids.Count].ToList();
            var cols = new List<List<int>>();
            var colTop = new double[k];
            double widest = 0;
            int column = 0, next = 0;
            cols.Add(new List<int>());
            for (int i = 0; i < flow.Count; i++)
            {
                if (next < cuts.Count && i == cuts[next]) { column++; next++; cols.Add(new List<int>()); }
                var c = kids[flow[i]];
                double x = column * colW;
                placed[flow[i]] = new Rect(x, colTop[column], c.DesiredSize.Width, c.DesiredSize.Height);
                colTop[column] += c.DesiredSize.Height;
                cols[column].Add(flow[i]);
                widest = Math.Max(widest, x + c.DesiredSize.Width);
            }
            double bottom = colTop.DefaultIfEmpty(0).Max();
            foreach (int n in tail)
            {
                var c = kids[n];
                placed[n] = new Rect(0, bottom, c.DesiredSize.Width, c.DesiredSize.Height);
                bottom += c.DesiredSize.Height;
                widest = Math.Max(widest, c.DesiredSize.Width);
                cols[0].Add(n);
            }
            Columns = cols.Where(l => l.Count > 0).Select(l => (IReadOnlyList<int>)l).ToList();
            return new Size(Math.Min(Math.Max(widest, 0), width), bottom);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var kids = Children.OfType<Control>().Where(c => c.IsVisible).ToList();
            for (int i = 0; i < kids.Count && i < placed.Count; i++) kids[i].Arrange(placed[i]);
            return finalSize;
        }
    }
}
