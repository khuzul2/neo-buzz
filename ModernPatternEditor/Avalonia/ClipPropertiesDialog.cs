// Fork (docs/specs/studio-mvp.md S6): the clip properties (ClipPropertiesWindow on WPF): the
// clip's name, length in beats and rows per beat, and its columns: for each machine in the song,
// the editor's MIDI lanes and the machine's parameters, ticked when the clip has them. OK applies
// them as one undo step (ClipEditor.ApplyClipProperties). UX46 (A-020): built like the studio's dialogs (a title in the body, a list
// that says what it is, grouped by machine and sized to whole rows, OK as the default).

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using Control = Avalonia.Controls.Control;

namespace WDE.ModernPatternEditor.AvaloniaView
{
    // Avalonia's, not the portable editor's stand-in (PortableShims.cs).
    using Color = Avalonia.Media.Color;

    internal sealed class ClipPropertiesDialog : Window
    {
        // The studio's dialog (StudioDialog.Compose) comes through the host (ClipEditorHost.Provider.ComposeDialog): this library is loaded on its
        // own and sees none of the studio's types. Without a host (the engine's tests, the portable build) the same layout is written here: the
        // 20 pt margin and 12 pt rhythm, the title in the body (Tag "dialog-title", what StudioDialog.Problems looks for), buttons 88 pt wide in
        // the platform's order with the default (Return) in the accent and Cancel (Escape). The window is sized by its content, fixed, over its owner.
        const double Margin = 20, Spacing = 12, ButtonWidth = 88, RowHeight = 32, VisibleRows = 8, BodyWidth = 420;
        const string TitleTag = "dialog-title";

        readonly ClipEditor editor;
        readonly TextBox nameBox = new TextBox { Width = 160 };
        readonly ComboBox beatsBox = new ComboBox { Width = 90, ItemsSource = Enumerable.Range(1, 256).ToArray() };
        readonly ComboBox rpbBox = new ComboBox { Width = 90, ItemsSource = Enumerable.Range(2, 15).ToArray() };
        readonly List<(CheckBox Box, IParameter Parameter)> parameters = new();

        ClipPropertiesDialog(ClipEditor editor)
        {
            this.editor = editor;
            Title = "Clip Properties";
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var vm = editor.SelectedMachine.SelectedClip;
            nameBox.Text = vm.Name;
            beatsBox.SelectedItem = Math.Min(256, vm.BeatCount);
            rpbBox.SelectedItem = editor.MPEClipsDB.GetMPEClip(vm.Clip).RowsPerBeat;
            Avalonia.Automation.AutomationProperties.SetName(nameBox, "Name");
            Avalonia.Automation.AutomationProperties.SetName(beatsBox, "Length (beats)");
            Avalonia.Automation.AutomationProperties.SetName(rpbBox, "Rows per beat");

            var title = new TextBlock { Text = "Clip Properties", Tag = TitleTag, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = ClipTheme.Text };
            Avalonia.Automation.AutomationProperties.SetAutomationId(title, TitleTag);

            var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
            void Field(int row, string label, Control c)
            {
                var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 16, 4), Foreground = ClipTheme.Text };
                Grid.SetRow(t, row);
                Grid.SetRow(c, row);
                Grid.SetColumn(c, 1);
                c.Margin = new Thickness(0, 4);
                c.HorizontalAlignment = HorizontalAlignment.Left;
                fields.Children.Add(t);
                fields.Children.Add(c);
            }
            Field(0, "Name", nameBox);
            Field(1, "Length (beats)", beatsBox);
            Field(2, "Rows per beat", rpbBox);

            // The list: what it is, then the machines, the clip's own first, each a heading over its parameters. Every row is one row
            // high, and the list shows a whole number of them.
            var own = editor.SelectedMachine.Machine;
            var tree = new StackPanel();
            var machines = Global.Buzz.Song.Machines
                .Where(m => !m.Name.StartsWith('\u0001'))        // The hidden clip editors. Ordinal (fork, ui-gallery.md): the culture's comparison ignores control characters.
                .OrderBy(m => own != null && m.Name == own.Name ? 0 : 1)
                .ToList();
            foreach (var mac in machines)
                AddGroup(tree, mac.Name, mac.ParameterGroups[1].Parameters.Concat(mac.ParameterGroups[2].Parameters));

            var listHeading = new TextBlock { Text = "Columns", FontWeight = FontWeight.SemiBold, Foreground = ClipTheme.Text };
            var listHelp = new TextBlock
            {
                Text = "Tick a parameter to give this clip a column for it. The parameters of every machine in the song can be written here, this clip's own machine first.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = ClipTheme.ColumnLabel,
            };
            var list = new ScrollViewer
            {
                Content = tree,
                Height = RowHeight * (VisibleRows + 1),   // the machine's heading is the first row: VisibleRows parameter rows under it
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            };
            var listFrame = new Border { BorderBrush = ClipTheme.ElementBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list, ClipToBounds = true };

            var ok = new Button { Content = "OK", IsDefault = true, Width = ButtonWidth };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Width = ButtonWidth };
            ok.Classes.Add("dialog");
            ok.Classes.Add("accent");
            cancel.Classes.Add("dialog");
            ok.Click += (s, e) => Close(true);
            cancel.Click += (s, e) => Close(false);
            var body = new Control[] { fields, new StackPanel { Spacing = 4, Children = { listHeading, listHelp } }, listFrame };
            if (BuzzGUI.Common.ClipEditorHost.Provider?.ComposeDialog("Clip Properties", body, ok, cancel) is StackPanel composed)
            {
                composed.Width = BodyWidth + 2 * Margin;
                Content = composed;
                return;
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
            foreach (var b in OperatingSystem.IsMacOS() ? new[] { cancel, ok } : new[] { ok, cancel }) buttons.Children.Add(b);
            Content = new StackPanel
            {
                Margin = new Thickness(Margin),
                Spacing = Spacing,
                Width = BodyWidth + 2 * Margin,
                Children = { title, fields, body[1], listFrame, buttons },
            };
        }

        void AddGroup(StackPanel tree, string machine, IEnumerable<IParameter> group)
        {
            var list = group.ToList();
            if (list.Count == 0) return;
            tree.Children.Add(new TextBlock { Text = machine, FontWeight = FontWeight.SemiBold, Foreground = ClipTheme.Text, Height = RowHeight, Padding = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = RowHeight });
            foreach (var p in list)
            {
                var box = new CheckBox { Content = p.Name, IsChecked = editor.HasColumn(p), Margin = new Thickness(20, 0, 0, 0), Height = RowHeight, MinHeight = RowHeight, VerticalContentAlignment = VerticalAlignment.Center };
                tree.Children.Add(box);
                parameters.Add((box, p));
            }
        }

        /// <summary>Asks for the properties and applies them (WPF: ClipEditor.ShowClipProperties).</summary>
        public static async Task Show(Control owner, ClipEditor editor)
        {
            if (editor.SelectedMachine?.SelectedClip?.Clip == null) return;
            var dialog = new ClipPropertiesDialog(editor);
            bool? result = TopLevel.GetTopLevel(owner) is Window window
                ? await dialog.ShowDialog<bool?>(window)
                : null;
            if (result != true) return;
            dialog.Apply();
        }

        void Apply()
        {
            int beats = beatsBox.SelectedItem is int b ? b : editor.SelectedMachine.SelectedClip.BeatCount;
            int rpb = rpbBox.SelectedItem is int r ? r : 4;
            var chosen = parameters.Where(x => x.Box.IsChecked == true).Select(x => x.Parameter).ToList();
            editor.ApplyClipProperties(beats, rpb, nameBox.Text, chosen);
        }
    }
}
