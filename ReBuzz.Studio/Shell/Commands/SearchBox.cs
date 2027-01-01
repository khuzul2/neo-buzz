// Fork (docs/specs/ux-overhaul.md): the "search everything" panel: a search box over a keyboard-navigable list of results.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell.Commands
{
    internal sealed class SearchBox : Border
    {
        const int MaxRows = 40;
        const int PageStep = 8;

        sealed class RowView
        {
            public readonly Border Container;
            public readonly TextBlock Check;
            public readonly TextBlock Title;
            public readonly TextBlock Detail;
            public readonly TextBlock Keys;
            public int Index;

            public RowView(Action<int> onClick)
            {
                Check = new TextBlock
                {
                    Text = "✓",
                    FontFamily = StudioTokens.UiFont,
                    FontSize = StudioTokens.FontBody,
                    Foreground = StudioTokens.TextPrimaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    IsVisible = false,
                };
                Title = new TextBlock
                {
                    FontFamily = StudioTokens.UiFont,
                    FontSize = StudioTokens.FontBody,
                    Foreground = StudioTokens.TextPrimaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Detail = new TextBlock
                {
                    FontFamily = StudioTokens.UiFont,
                    FontSize = StudioTokens.FontCaption,
                    Foreground = StudioTokens.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Keys = new TextBlock
                {
                    FontFamily = StudioTokens.UiFont,
                    FontSize = StudioTokens.FontCaption,
                    Foreground = StudioTokens.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(12, 0, 0, 0),
                };

                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
                Grid.SetColumn(Check, 0);
                Grid.SetColumn(Title, 1);
                Grid.SetColumn(Detail, 2);
                Grid.SetColumn(Keys, 3);
                grid.Children.Add(Check);
                grid.Children.Add(Title);
                grid.Children.Add(Detail);
                grid.Children.Add(Keys);

                Container = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 6),
                    Background = Brushes.Transparent,
                    Child = grid,
                };
                Container.PointerPressed += (s, e) =>
                {
                    onClick(Index);
                    e.Handled = true;
                };
            }

            public void Bind(int index, SearchItem item, bool selected)
            {
                Index = index;
                bool canRun = item.CanRun?.Invoke() ?? true;
                bool isChecked = item.IsChecked?.Invoke() ?? false;

                Check.IsVisible = isChecked;
                Title.Text = item.Title ?? "";
                Detail.Text = item.Detail ?? "";
                Detail.IsVisible = !string.IsNullOrEmpty(item.Detail);
                Keys.Text = item.Keys ?? "";
                Keys.IsVisible = !string.IsNullOrEmpty(item.Keys);

                Container.Opacity = canRun ? 1.0 : 0.45;
                SetSelected(selected);
                Container.IsVisible = true;
            }

            public void SetSelected(bool selected)
            {
                Container.Background = selected ? StudioTokens.SelectionFillBrush : Brushes.Transparent;
                Check.Foreground = selected ? StudioTokens.White : StudioTokens.TextPrimaryBrush;
                Title.Foreground = selected ? StudioTokens.White : StudioTokens.TextPrimaryBrush;
                Detail.Foreground = selected ? StudioTokens.White : StudioTokens.TextSecondaryBrush;
                Keys.Foreground = selected ? StudioTokens.White : StudioTokens.TextSecondaryBrush;
            }
        }

        readonly Func<IReadOnlyList<SearchItem>> getItems;
        readonly TextBox box;
        readonly StackPanel list;
        readonly TextBlock nothingFound;
        readonly List<RowView> rows = new List<RowView>(MaxRows);

        IReadOnlyList<SearchItem> all = Array.Empty<SearchItem>();
        IReadOnlyList<SearchItem> results = Array.Empty<SearchItem>();
        int selected = -1;
        bool suppressTextChanged;

        public event Action Closed;

        public TextBox Box => box;
        public IReadOnlyList<SearchItem> Results => results;
        public int Selected => selected;

        public string Query
        {
            get => box.Text ?? "";
            set => box.Text = value ?? "";
        }

        public SearchBox(Func<IReadOnlyList<SearchItem>> items)
        {
            getItems = items;

            Width = 620;
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(8);

            box = new TextBox
            {
                PlaceholderText = "Search actions, tracks, controls, sounds and settings",
                FontFamily = StudioTokens.UiFont,
                FontSize = StudioTokens.FontBody,
                Foreground = StudioTokens.TextPrimaryBrush,
                Background = StudioTokens.SurfaceControlBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                Margin = new Thickness(0, 0, 0, 6),
            };
            AutomationProperties.SetName(box, "Search everything");
            // The property, not TextChanged, which comes a moment later: Enter right after typing would run what the box found before.
            box.PropertyChanged += (s, e) =>
            {
                if (e.Property == TextBox.TextProperty && !suppressTextChanged) Refresh();
            };
            box.AddHandler(InputElement.KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Tunnel);

            list = new StackPanel();
            nothingFound = new TextBlock
            {
                Text = "Nothing found",
                FontFamily = StudioTokens.UiFont,
                FontSize = StudioTokens.FontBody,
                Foreground = StudioTokens.TextSecondaryBrush,
                Margin = new Thickness(8, 10),
                IsVisible = false,
            };
            list.Children.Add(nothingFound);

            var scroll = new ScrollViewer
            {
                MaxHeight = 400,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = list,
            };

            var root = new DockPanel();
            DockPanel.SetDock(box, Dock.Top);
            root.Children.Add(box);
            root.Children.Add(scroll);
            Child = root;
        }

        public void Open()
        {
            all = getItems?.Invoke() ?? Array.Empty<SearchItem>();
            suppressTextChanged = true;
            try { box.Text = ""; }
            finally { suppressTextChanged = false; }
            Refresh();
            box.Focus();
        }

        public void RunSelected()
        {
            if (selected < 0 || selected >= results.Count) return;
            var item = results[selected];
            if (item.CanRun != null && !item.CanRun()) return;
            Closed?.Invoke();
            item.Run?.Invoke();
        }

        void Refresh()
        {
            results = SearchModel.Find(all, Query, MaxRows);
            selected = results.Count > 0 ? 0 : -1;

            int count = Math.Min(results.Count, MaxRows);
            while (rows.Count < count)
            {
                var row = new RowView(OnRowClick);
                rows.Add(row);
                list.Children.Add(row.Container);
            }

            for (int i = 0; i < count; i++)
                rows[i].Bind(i, results[i], i == selected);
            for (int i = count; i < rows.Count; i++)
                rows[i].Container.IsVisible = false;

            nothingFound.IsVisible = count == 0;
            if (selected >= 0 && selected < rows.Count)
                rows[selected].Container.BringIntoView();
        }

        void OnRowClick(int index)
        {
            if (index < 0 || index >= results.Count) return;
            Select(index);
            RunSelected();
        }

        void Select(int index)
        {
            if (results.Count == 0)
            {
                selected = -1;
                return;
            }
            if (selected >= 0 && selected < rows.Count)
                rows[selected].SetSelected(false);
            selected = index;
            if (selected >= 0 && selected < rows.Count)
            {
                rows[selected].SetSelected(true);
                rows[selected].Container.BringIntoView();
            }
        }

        void OnBoxKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down:
                    if (results.Count > 0) Select((selected + 1) % results.Count);
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (results.Count > 0) Select((selected - 1 + results.Count) % results.Count);
                    e.Handled = true;
                    break;
                case Key.PageDown:
                    if (results.Count > 0) Select(Math.Min(results.Count - 1, Math.Max(0, selected) + PageStep));
                    e.Handled = true;
                    break;
                case Key.PageUp:
                    if (results.Count > 0) Select(Math.Max(0, selected - PageStep));
                    e.Handled = true;
                    break;
                case Key.Enter:
                    RunSelected();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    Closed?.Invoke();
                    e.Handled = true;
                    break;
            }
        }
    }
}
