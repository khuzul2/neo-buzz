// Fork (docs/specs/studio-mvp.md S2): the parameter window's "Presets…" dialog, ported from the
// WPF PresetsWindow and ParameterWindowVM's preset editor: the machine's presets (its .prs.xml
// factory ones from Gear, read-only, and the user's own from the settings folder's Presets, as BuzzGUI.Common's
// MachineExtensions list them together, the user's marked "User") with a comment each; a name and Add (or Update, for
// one of the user's; Save copy, for a factory one) saves the machine's state now as a user preset; Delete removes
// the selected user preset (a factory preset it stood in for comes back); Import… merges .prs.xml / .prs files in.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ReBuzz.Studio.Shell.Design;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;

namespace ReBuzz.Studio.Parameters
{
    using Control = Avalonia.Controls.Control;

    internal sealed class PresetsWindow : Window
    {
        readonly IMachine machine;
        readonly ListBox list = new ListBox();
        readonly TextBox comment = new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        // 24 pt like every other field (it was about 44 pt beside 24 pt buttons).
        readonly TextBox nameBox = new TextBox { MinHeight = 0, Height = 24, Padding = new Thickness(8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly Button add = StudioDialog.Primary("Add");
        readonly Button delete = StudioDialog.Secondary("Delete", cancel: false);
        readonly Button import = StudioDialog.Secondary("Import…", cancel: false);
        readonly Button close = StudioDialog.Secondary("Close");

        /// <summary>Opens the presets window over <paramref name="owner"/>'s window (as a dialog), or on its own without one.</summary>
        public static PresetsWindow Open(IMachine machine, Visual owner)
        {
            var window = new PresetsWindow(machine);
            if (TopLevel.GetTopLevel(owner) is Window w) _ = window.ShowDialog(w);
            else window.Show();
            return window;
        }

        public PresetsWindow(IMachine machine)
        {
            this.machine = machine;
            string title = "Presets: " + machine.Name;
            Title = title;
            Width = 680;
            Height = 420;
            MinWidth = 520;
            MinHeight = 320;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Avalonia.Automation.AutomationProperties.SetName(nameBox, "Preset name");
            Avalonia.Automation.AutomationProperties.SetName(comment, "Comment");
            Avalonia.Automation.AutomationProperties.SetName(list, "Presets");
            close.Click += (s, e) => Close();

            // The list is the wider column (names were cut at its edge); the name and Add sit under it, the comment beside it.
            var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 12, RowSpacing = 6 };
            void Place(Control c, int row, int col)
            {
                Grid.SetRow(c, row);
                Grid.SetColumn(c, col);
                grid.Children.Add(c);
            }
            Place(Caption("Presets"), 0, 0);
            Place(Caption("Comment"), 0, 1);
            Place(list, 1, 0);
            Place(comment, 1, 1);
            // Under them: the name to save as at the left, the buttons at the right (Add on Return, Close on Escape).
            var buttons = StudioDialog.Buttons(add, delete, import, close);
            buttons.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(buttons, Dock.Right);
            var bottom = new DockPanel { LastChildFill = true, Children = { buttons, nameBox } };
            Content = StudioDialog.ComposeFill(title, grid, bottom);

            // A long name is cut with an ellipsis, and its tooltip has all of it; "User" stays at the right.
            list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((name, _) =>
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                var text = new TextBlock { Text = name, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(text, name);
                row.Children.Add(text);
                if (name != null && machine.IsUserPreset(name))
                {
                    var user = new TextBlock { Text = "User", Opacity = 0.6, FontSize = StudioTokens.FontCaption, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(user, 1);
                    row.Children.Add(user);
                }
                return row;
            });
            list.SelectionChanged += (s, e) => Select(list.SelectedItem as string);
            nameBox.TextChanged += (s, e) => UpdateButtons();
            add.Click += (s, e) => Add();
            delete.Click += (s, e) => Delete();
            import.Click += async (s, e) => await Import();
            Opened += (s, e) => nameBox.Focus();
            Fill();
        }

        static TextBlock Caption(string text) => new TextBlock { Text = text, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush };

        /// <summary>Tests choose here instead of a file picker: the files to import.</summary>
        public static System.Func<IReadOnlyList<string>> ImportPicker { get; set; }

        public IReadOnlyList<string> Names => machine.GetPresetNames().ToList();

        public string PresetName { get => nameBox.Text; set => nameBox.Text = value; }

        public string Comment { get => comment.Text; set => comment.Text = value; }

        /// <summary>The machine's presets changed (the parameter window lists them).</summary>
        public event System.Action PresetsChanged;

        void Fill()
        {
            list.ItemsSource = machine.GetPresetNames().ToList();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            string n = nameBox.Text?.Trim() ?? "";
            add.Content = machine.IsUserPreset(n) ? "Update" : machine.GetPresetNames().Contains(n) ? "Save copy" : "Add";
            add.IsEnabled = n.Length > 0;
            delete.IsEnabled = list.SelectedItem is string sel && machine.IsUserPreset(sel);
        }

        /// <summary>A preset selected: its name and comment fill the boxes (PresetEditorSelectedValue).</summary>
        public void Select(string name)
        {
            if (name == null)
            {
                UpdateButtons();
                return;
            }
            if (!Equals(list.SelectedItem, name)) list.SelectedItem = name;
            nameBox.Text = name;
            comment.Text = machine.GetPreset(name)?.Comment;
            UpdateButtons();
        }

        /// <summary>Saves the machine's state as the named preset, then closes (as the WPF window).</summary>
        public void Add()
        {
            string n = nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(n)) return;
            machine.SetPreset(n, new Preset(machine, false, true) { Comment = comment.Text });
            PresetsChanged?.Invoke();
            Close();
        }

        public void Delete()
        {
            if (list.SelectedItem is not string n || !machine.IsUserPreset(n)) return;   // a factory preset can't be deleted
            machine.DeleteUserPreset(n);
            PresetsChanged?.Invoke();
            nameBox.Text = "";
            comment.Text = "";
            Fill();
        }

        async Task Import()
        {
            IReadOnlyList<string> files = ImportPicker?.Invoke();
            if (files == null && StorageProvider != null)
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Import presets",
                    AllowMultiple = true,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("Preset Files") { Patterns = new[] { "*.prs.xml" } },
                        new FilePickerFileType("Old Preset Files") { Patterns = new[] { "*.prs" } },
                    },
                });
                files = picked.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
            }
            if (files == null || files.Count == 0) return;
            foreach (var f in files) machine.ImportPresets(f);
            PresetsChanged?.Invoke();
            Fill();
        }
    }
}
