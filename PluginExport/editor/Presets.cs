// The preset bar of an exported plug-in, in the editor's header where the app has its own: the preset's name (a click opens the list), previous and next.
// The list opens over the editor, inside the part the host's scale scales, and stays open while presets are tried; a click outside it closes it.
// A preset goes to the plug-in as a whole (Shared.PresetFn). Saving is the host's: its own presets hold the plug-in's state.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NeoBuzz.Editor;
using Theme = NeoBuzz.Editor.Theme;

namespace NeoExport
{
    internal sealed unsafe class Presets
    {
        const int Unknown = -2, Defaults = -1;
        readonly EditorInstance owner;
        readonly PresetBook book;
        readonly Panel layer = new Panel { IsVisible = false };
        Bar bar;
        NeoColor accent;
        StackPanel groups, names;
        ScrollViewer nameScroll;
        string group;
        int current = Unknown;       // Unknown, Defaults, or the preset's place in the book
        bool edited, look = true;
        int seen = -1;

        public Presets(EditorInstance owner, PresetBook book) { this.owner = owner; this.book = book; }

        /// <summary>What lies over the editor: nothing, or the list and what catches a click outside it.</summary>
        public Control Layer => layer;
        internal PresetBook Book => book;
        internal bool ListOpen => layer.IsVisible;
        internal string Text => current == Unknown ? PresetBarFace.Placeholder : current == Defaults ? "Init" : book.List[current].Name;
        internal bool Edited => edited;
        internal Control BarView => bar;

        public Control MakeBar(NeoColor accent)
        {
            this.accent = accent;
            return book.List.Count == 0 ? null : bar = new Bar(this);
        }

        // ---------------------------------------------------------------- which preset the sound is
        /// <summary>A parameter moved: looked at here, once however many moved.</summary>
        public void Tick()
        {
            int seq = Volatile.Read(ref owner.Sh->ParamSeq);
            if (seq != seen) { seen = seq; look = true; }
            if (!look || bar == null) return;
            look = false;
            int kept = owner.Sh->PresetIndex - 1;
            if (kept < 0 || kept >= book.List.Count) kept = Unknown;
            int now;
            bool e = false;
            if (kept != Unknown && Is(book.List[kept])) now = kept;
            else if (IsDefaults()) now = Defaults;
            else
            {
                now = book.List.FindIndex(Is);
                if (now < 0) { now = kept; e = kept != Unknown; }
            }
            if (now == current && e == edited) return;
            current = now; edited = e;
            bar.Changed();
            if (ListOpen) FillNames();
        }

        bool IsDefaults()
        {
            var f = owner.Fake;
            for (int k = 0; k < f.Count; k++) if (f.P(k).Value != f.P(k).DefValue) return false;
            return !book.List.Any(p => p.Data != null);          // (a machine whose sound is its data: equal parameters say nothing)
        }

        bool Is(PluginPreset p)
        {
            var f = owner.Fake;
            for (int k = 0; k < f.Count && k < p.Raw.Length; k++) if (f.P(k).Value != p.Raw[k]) return false;
            return p.Data == null || Sound(p.Data.GetValueOrDefault("patch")) == Sound(owner.PatchText);
        }

        /// <summary>A patch without where its nodes stand ("n id kind global x y ..."): moving one changes no sound.</summary>
        static string Sound(string patch) => patch == null ? "" : string.Join(';', patch.Split(';').Select(x =>
        {
            if (!x.StartsWith("n ", StringComparison.Ordinal)) return x;
            var f = x.Split(' ');
            if (f.Length > 5) f[4] = f[5] = "";
            return string.Join(' ', f);
        }));

        // ---------------------------------------------------------------- loading
        internal void Load(int i)
        {
            if (i >= book.List.Count) return;
            owner.Sh->PresetIndex = i + 1;                       // (0 for the defaults)
            if (i < 0)
            {
                var f = owner.Fake;
                owner.LoadPreset(Enumerable.Range(0, f.Count).Select(k => f.P(k).DefValue).ToArray(), null);
            }
            else owner.LoadPreset(book.List[i].Raw, book.List[i].Data);
            current = i; edited = false; look = true;
            if (ListOpen)
            {
                if (i >= 0) group = book.List[i].Group;
                Fill();
            }
            bar?.Changed();
        }

        internal void Step(int by)
        {
            int n = book.List.Count;
            if (n > 0) Load(current < 0 ? (by > 0 ? 0 : n - 1) : (current + by + n) % n);
        }

        // ---------------------------------------------------------------- the list
        internal void Toggle() { if (ListOpen) Close(); else Open(); }

        void Close() { layer.IsVisible = false; layer.Children.Clear(); }

        void Open()
        {
            group = book.List[Math.Max(0, current)].Group;
            var outside = new Border { Background = Brushes.Transparent };
            outside.PointerPressed += (s, e) => { Close(); e.Handled = true; };
            groups = new StackPanel();
            names = new StackPanel();
            nameScroll = Scroll(names);
            bool grouped = book.List.Any(p => p.Group.Length > 0);
            var cols = new Grid { ColumnDefinitions = new ColumnDefinitions(grouped ? "112,*" : "0,*") };
            var left = new Border { Child = Scroll(groups), BorderBrush = Theme.PanelEdge, BorderThickness = new Thickness(0, 0, 1, 0) };
            Grid.SetColumn(nameScroll, 1);
            cols.Children.Add(left);
            cols.Children.Add(nameScroll);
            var box = new Border
            {
                Child = cols, Background = Theme.Panel, BorderBrush = Theme.Brush(accent), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true,
                Width = 340, Height = Math.Min(360, Math.Max(90, owner.BodyHeight - 40)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 32, 8, 4),
            };
            AutomationProperties.SetName(box, "Preset list");
            layer.Children.Add(outside);
            layer.Children.Add(box);
            layer.IsVisible = true;
            Fill();
        }

        static ScrollViewer Scroll(Control c) => new ScrollViewer { Content = c, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        void Fill()
        {
            groups.Children.Clear();
            foreach (var g in book.List.Select(p => p.Group).Distinct())
            {
                string name = g;
                groups.Children.Add(Row(name.Length > 0 ? name : "Other", name == group, () => { group = name; Fill(); nameScroll.Offset = default; }));
            }
            FillNames();
        }

        void FillNames()
        {
            names.Children.Clear();
            names.Children.Add(Row("Init (Defaults)", current == Defaults && !edited, () => Load(Defaults)));
            for (int i = 0; i < book.List.Count; i++)
            {
                if (book.List[i].Group != group) continue;
                int at = i;
                names.Children.Add(Row(book.List[i].Short, i == current, () => Load(at)));
            }
        }

        Control Row(string text, bool on, Action click)
        {
            var t = new TextBlock
            {
                Text = text, FontFamily = Theme.FontFamily, FontSize = 12, Foreground = on ? Theme.Brush(accent) : Theme.Text,
                FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new Border { Child = t, Height = 22, Padding = new Thickness(8, 0, 14, 0), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            AutomationProperties.SetName(b, text);
            b.PointerEntered += (s, e) => b.Background = Theme.PanelEdge;
            b.PointerExited += (s, e) => b.Background = Brushes.Transparent;
            b.PointerPressed += (s, e) => { if (e.GetCurrentPoint(b).Properties.IsLeftButtonPressed) { click(); e.Handled = true; } };
            return b;
        }

        internal Control TestRow(string text) => names.Children.Concat(groups.Children).OfType<Border>().FirstOrDefault(b => ((TextBlock)b.Child).Text == text);

        // ---------------------------------------------------------------- the bar
        /// <summary>The app's bar (PresetBarFace) without its Save, which is drawn past this one's width.</summary>
        sealed class Bar : NeoElement
        {
            const double NameW = PresetBarFace.NameW;
            readonly Presets p;
            readonly AvaloniaCanvas canvas;

            public Bar(Presets p)
            {
                this.p = p;
                canvas = new AvaloniaCanvas(this);
                Width = PresetBarFace.ArrowW * 2 + NameW + 1; Height = PresetBarFace.H;
                ClipToBounds = true;
                Cursor = new Cursor(StandardCursorType.Hand);
                AutomationProperties.SetName(this, "Presets");
            }

            public void Changed() => InvalidateVisual();

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                switch (PresetBarFace.ZoneAt(e.GetPosition(this).X))
                {
                    case PresetBarFace.Zone.Previous: p.Step(-1); break;
                    case PresetBarFace.Zone.List: p.Toggle(); break;
                    case PresetBarFace.Zone.Next: p.Step(1); break;
                }
                e.Handled = true;
            }

            protected override void OnRender(DrawingContext dc) => PresetBarFace.Draw(canvas.On(dc), p.Text, p.accent, p.edited);
        }
    }
}
