// Fork (docs/specs/ux-overhaul.md P3d, decision 57): the two pieces the browser panel and the canvas popup share, so they cannot
// drift into two browsers: the filter bar (category, favourites only) and the rows (name, brand and tags, what it is for, a star).

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Linq;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Browser
{
    /// <summary>A category chooser (All, the ten categories, Other) and a "favourites only" toggle.</summary>
    internal sealed class FilterBar : DockPanel
    {
        const string All = "All categories";
        readonly ComboBox category = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ToggleButton favourites = StudioButtons.KeepFocus(new ToggleButton { Content = "★", Margin = new Thickness(4, 0, 0, 0) });

        public FilterBar()
        {
            category.ItemsSource = new[] { All }.Concat(MachineBrowserModel.Categories).Append(MachineBrowserModel.PlugIns).Append(MachineBrowserModel.Other).ToList();
            category.SelectedIndex = 0;
            AutomationProperties.SetName(category, "Category");
            AutomationProperties.SetName(favourites, "Favorites only");
            ToolTip.SetTip(favourites, "Show only favorites");
            SetDock(favourites, Dock.Right);
            Children.Add(favourites);
            Children.Add(category);
            category.SelectionChanged += (s, e) => Changed?.Invoke();
            favourites.IsCheckedChanged += (s, e) => Changed?.Invoke();
        }

        public event Action Changed;

        /// <summary>The chosen category, or null for all.</summary>
        public string Category
        {
            get => category.SelectedItem as string is { } c && c != All ? c : null;
            set => category.SelectedItem = value ?? All;
        }

        public bool FavouritesOnly
        {
            get => favourites.IsChecked == true;
            set => favourites.IsChecked = value;
        }

        internal ComboBox CategoryBox => category;
        internal ToggleButton FavouritesToggle => favourites;
    }

    internal static class BrowserRows
    {
        /// <summary>A list item for a model row (#373): identity-colored icon tile, name, quiet second line, star on the right, height ~40.</summary>
        public static ListBoxItem Item(MachineBrowserModel.Row row, MachineBrowserModel model, bool detail)
        {
            if (row.Header) return Header(row.Tag, row.Text, 16);
            var e = row.Entry;
            var tile = BrowserIcons.TileOf(e);
            DockPanel.SetDock(tile, Dock.Left);

            var name = new TextBlock
            {
                Text = e.DisplayName,
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.Medium,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(name);
            string quiet = BrowserIcons.QuietLine(e);
            if (quiet.Length > 0) stack.Children.Add(Small(quiet));

            var browserItem = MachineBrowserModel.MachineItem(e);
            bool fav = model.IsFavourite(e);
            int colour = model.ColourOf(browserItem);
            var star = StudioButtons.KeepFocus(StudioButtons.Icon(new Button
            {
                Content = fav ? "★" : "☆",
                Foreground = colour > 0 ? ColourBrush(colour) : fav ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            }, (fav ? "Unfavorite " : "Favorite ") + e.DisplayName, fav ? "Remove from favorites" : "Add to favorites"));
            star.Click += (s, a) => model.ToggleFavourite(e);
            DockPanel.SetDock(star, Dock.Right);

            var content = new DockPanel { LastChildFill = true, Children = { tile, star, stack } };
            var item = new ListBoxItem
            {
                Content = content,
                Tag = row.Tag,
                DataContext = e,
                Padding = new Thickness(8, 4, 4, 4),
                MinHeight = 40,
            };
            item.ContextMenu = BuildItemMenu(browserItem, fav, model);
            ToolTip.SetTip(item, e.UseFor.Length > 0 ? e.UseFor : e.DisplayName);
            AutomationProperties.SetName(item, e.DisplayName);
            BrowserDragSource.Attach(item, () => browserItem.Drag);
            return item;
        }

        /// <summary>UX23 (A-052): the vendor ("NeoBuzz" for our own machines) and two tags, so the line fits and never ends in "…".</summary>
        internal static string TagLineOf(MachineEntry e)
        {
            var parts = e.Tags.Select(t => t.Equals("neo-buzz", StringComparison.OrdinalIgnoreCase) || t == "Neo" ? "NeoBuzz" : t).Distinct().ToList();
            bool brand = e.Brand is { Length: > 0 };
            return string.Join("  ·  ", parts.Take(brand ? 3 : 2));
        }

        /// <summary>The seven tag colours.</summary>
        public static IBrush ColourBrush(int colour) => ReBuzz.Studio.Views.Session.SessionPalette.Tags[Math.Clamp(colour, 1, 7) - 1];

        /// <summary>A list item for any other result (preset, clip, sample, MIDI file, wave) (#373): icon tile, name, quiet line, star, height ~40.</summary>
        public static ListBoxItem ItemRow(BrowserItem it, MachineBrowserModel model, bool grouped = false)
        {
            var tile = BrowserIcons.TileOf(it);
            DockPanel.SetDock(tile, Dock.Left);

            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = it.Name,
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.Medium,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            string quiet = BrowserIcons.QuietLine(it);
            if (quiet.Length > 0) stack.Children.Add(Small(quiet));

            bool fav = model.IsFavourite(it);
            int colour = model.ColourOf(it);
            var star = StudioButtons.KeepFocus(StudioButtons.Icon(new Button
            {
                Content = fav ? "★" : "☆",
                Foreground = colour > 0 ? ColourBrush(colour) : fav ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            }, (fav ? "Unfavorite " : "Favorite ") + it.Name, fav ? "Remove from favorites" : "Add to favorites"));
            star.Click += (s, a) => model.ToggleFavourite(it);
            DockPanel.SetDock(star, Dock.Right);

            var item = new ListBoxItem
            {
                Content = new DockPanel { LastChildFill = true, Children = { tile, star, stack } },
                Tag = it.Tag,
                DataContext = it,
                Padding = new Thickness(grouped ? 16 : 8, 4, 4, 4),
                MinHeight = 40,
            };
            item.ContextMenu = BuildItemMenu(it, fav, model);
            ToolTip.SetTip(item, it.Path ?? it.Name);
            AutomationProperties.SetName(item, it.Name);
            BrowserDragSource.Attach(item, () => it.Drag);
            return item;
        }

        static ContextMenu BuildItemMenu(BrowserItem it, bool fav, MachineBrowserModel model)
        {
            var menu = new ContextMenu();
            var items = new System.Collections.Generic.List<object> { new MenuItem { Header = fav ? "Remove from favorites" : "Add to favorites" } };
            ((MenuItem)items[0]).Click += (s, a) => model.ToggleFavourite(it);
            for (int c = 1; c <= 7; c++)
            {
                int tag = c;
                var m = new MenuItem { Header = "Tag " + ReBuzz.Agent.Browser.BrowserCollections.ColourNames[c - 1].ToLowerInvariant(), Icon = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = ColourBrush(c) } };
                m.Click += (s, a) => model.SetColour(it, tag);
                items.Add(m);
            }
            var none = new MenuItem { Header = "Remove the tag" };
            none.Click += (s, a) => model.SetColour(it, 0);
            items.Add(none);
            // Fork (docs/specs/stem-separation.md): a sample file into stems on new tracks.
            if (it.Kind == ReBuzz.Agent.Browser.BrowserKind.Audio && it.Path != null)
            {
                items.Add(new Separator());
                var separate = new MenuItem { Header = "Separate Stems…" };
                string file = it.Path;
                separate.Click += (s, a) => _ = ReBuzz.Studio.Shell.StemFlow.SeparateFile(file);
                items.Add(separate);
            }
            menu.ItemsSource = items;
            return menu;
        }

        /// <summary>A group header of the tree: a click folds it.</summary>
        public static ListBoxItem Group(string title, bool folded, Action toggle)
        {
            var item = new ListBoxItem
            {
                Content = new TextBlock { Text = (folded ? "▸ " : "▾ ") + title, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis },
                Tag = "#" + title,
                MinHeight = 22,
                Padding = new Thickness(8, 6, 8, 2),
                Focusable = false,
            };
            item.Tapped += (s, e) => toggle();
            AutomationProperties.SetName(item, title);
            return item;
        }

        static TextBlock Small(string text) => new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = StudioTokens.TextSecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        public static ListBoxItem Header(string tag, string text, double left = 10)
        {
            var item = new ListBoxItem
            {
                Content = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis },
                Tag = tag,
                MinHeight = 22,
                Padding = new Thickness(left, 6, 8, 2),     // UX23: as far in as the rows under it
                Focusable = false,
                IsHitTestVisible = false,
            };
            AutomationProperties.SetName(item, text);
            return item;
        }
    }
}
