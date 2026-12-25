// Fork (docs/specs/studio-mvp.md S2, AUD3-05 P0-02): the "Presets…" dialog: the machine's presets (.prs.xml
// factory ones from Gear, read-only, and the user's own from the settings folder's Presets, marked "User") with
// a comment each. Load (the primary action, and double-click or Enter on a selected preset) applies a preset as
// one undo step (ParameterEdits.ApplyPreset); Save New saves a new user preset (or a user copy of a factory preset);
// Update overwrites an existing user preset only after explicit confirmation; Delete removes a user preset (any
// factory preset it shadowed comes back); Import… merges .prs.xml preset files.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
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
        readonly TextBox nameBox = new TextBox { MinHeight = 0, Height = 24, Padding = new Thickness(8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly Button load = StudioDialog.Primary("Load");
        readonly Button saveNew = StudioDialog.Secondary("Save New", cancel: false);
        readonly Button update = StudioDialog.Secondary("Update", cancel: false);
        readonly Button delete = StudioDialog.Secondary("Delete", cancel: false);
        readonly Button import = StudioDialog.Secondary("Import…", cancel: false);
        readonly Button close = StudioDialog.Secondary("Close");
        bool selecting;

        internal static IReadOnlyList<FilePickerFileType> ImportFileTypes { get; } = new[]
        {
            new FilePickerFileType("Preset Files") { Patterns = new[] { "*.prs.xml" } },
        };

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
            Width = 720;
            Height = 420;
            MinWidth = 560;
            MinHeight = 320;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Avalonia.Automation.AutomationProperties.SetName(nameBox, "Preset name");
            Avalonia.Automation.AutomationProperties.SetName(comment, "Comment");
            Avalonia.Automation.AutomationProperties.SetName(list, "Presets");
            saveNew.IsDefault = false;
            update.IsDefault = false;
            delete.IsDefault = false;
            import.IsDefault = false;
            close.Click += (s, e) => Close();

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

            var buttons = StudioDialog.Buttons(load, saveNew, update, delete, import, close);
            buttons.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(buttons, Dock.Right);
            var bottom = new DockPanel { LastChildFill = true, Children = { buttons, nameBox } };
            Content = StudioDialog.ComposeFill(title, grid, bottom);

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
            list.DoubleTapped += (s, e) =>
            {
                if (Load())
                {
                    e.Handled = true;
                    Close();
                }
            };
            list.KeyDown += (s, e) =>
            {
                if (e.Key is Key.Enter or Key.Return && Load())
                {
                    e.Handled = true;
                }
            };
            nameBox.TextChanged += (s, e) =>
            {
                if (!selecting && list.SelectedItem is string sel && !string.Equals(sel, nameBox.Text?.Trim() ?? "", StringComparison.Ordinal))
                    list.SelectedItem = null;
                UpdateButtons();
            };
            nameBox.KeyDown += (s, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Return)) return;
                string n = nameBox.Text?.Trim() ?? "";
                if (n.Length == 0) return;
                e.Handled = true;
                // Selecting a preset in the list fills nameBox: pressing Enter must Load it (never overwrite silently!).
                if (list.SelectedItem is string sel && string.Equals(sel, n, StringComparison.Ordinal))
                {
                    Load();
                    return;
                }
                if (machine.IsUserPreset(n)) _ = UpdatePresetAsync(confirm: true);
                else SaveNew();
            };
            load.Click += (s, e) => Load();
            saveNew.Click += (s, e) => SaveNew();
            update.Click += async (s, e) => await UpdatePresetAsync(confirm: true);
            delete.Click += (s, e) => Delete();
            import.Click += async (s, e) => await Import();
            Opened += (s, e) =>
            {
                if (list.SelectedItem != null) list.Focus();
                else nameBox.Focus();
            };
            Fill();
        }

        static TextBlock Caption(string text) => new TextBlock { Text = text, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush };

        /// <summary>Tests choose here instead of a file picker: the files to import.</summary>
        public static Func<IReadOnlyList<string>> ImportPicker { get; set; }

        public IReadOnlyList<string> Names => machine.GetPresetNames().ToList();

        public string PresetName { get => nameBox.Text; set => nameBox.Text = value; }

        public string Comment { get => comment.Text; set => comment.Text = value; }

        internal ListBox PresetList => list;
        internal TextBox NameBox => nameBox;
        public Button LoadButton => load;
        public Button SaveNewButton => saveNew;
        public Button UpdateButton => update;
        public Button DeleteButton => delete;
        public Button ImportButton => import;
        public Button CloseButton => close;

        /// <summary>The machine's presets changed (saved, updated, deleted, imported).</summary>
        public event Action PresetsChanged;

        /// <summary>A preset was loaded onto the machine.</summary>
        public event Action PresetLoaded;

        void Fill()
        {
            var names = machine.GetPresetNames().ToList();
            string keep = list.SelectedItem as string;
            list.ItemsSource = names;
            if (keep != null && names.Contains(keep)) list.SelectedItem = keep;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            string n = nameBox.Text?.Trim() ?? "";
            bool isUser = n.Length > 0 && machine.IsUserPreset(n);
            bool isFactory = n.Length > 0 && !isUser && machine.GetPresetNames().Contains(n);
            load.IsEnabled = list.SelectedItem is string sel && machine.GetPreset(sel) != null;
            saveNew.Content = isFactory ? "Save Copy" : "Save New";
            saveNew.IsEnabled = n.Length > 0 && !isUser;
            update.IsEnabled = isUser;
            delete.IsEnabled = list.SelectedItem is string d && machine.IsUserPreset(d);
        }

        /// <summary>A preset selected: its name and comment fill the boxes.</summary>
        public void Select(string name)
        {
            if (name == null)
            {
                UpdateButtons();
                return;
            }
            selecting = true;
            try
            {
                if (!Equals(list.SelectedItem, name)) list.SelectedItem = name;
                nameBox.Text = name;
                comment.Text = machine.GetPreset(name)?.Comment ?? "";
            }
            finally
            {
                selecting = false;
            }
            UpdateButtons();
        }

        /// <summary>Loads the selected preset onto the machine as one undo step.</summary>
        public bool Load()
        {
            string target = list.SelectedItem as string;
            if (string.IsNullOrEmpty(target))
            {
                string typed = nameBox.Text?.Trim() ?? "";
                if (typed.Length > 0 && machine.GetPresetNames().Contains(typed)) target = typed;
            }
            if (string.IsNullOrEmpty(target)) return false;
            var preset = machine.GetPreset(target);
            if (preset == null) return false;
            var core = machine.Graph?.Buzz as ReBuzzCore;
            if (core != null) ParameterEdits.ApplyPreset(core, machine, preset);
            else preset.Apply(machine, true);
            PresetLoaded?.Invoke();
            return true;
        }

        /// <summary>Saves the machine's current state as a new user preset (or user copy of a factory preset).</summary>
        public bool SaveNew()
        {
            string n = nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(n) || machine.IsUserPreset(n)) return false;
            WritePreset(n);
            return true;
        }

        /// <summary>Updates an existing user preset with the machine's current state, prompting for confirmation when <paramref name="confirm"/> is true.</summary>
        public async Task<bool> UpdatePresetAsync(bool confirm = true)
        {
            string n = nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(n) || !machine.IsUserPreset(n)) return false;
            if (confirm)
            {
                var answer = await Dialogs.Ask($"Overwrite user preset \"{n}\" with {machine.Name}'s current settings?", "Overwrite Preset", UserButtons.YesNo);
                if (answer != UserAnswer.Yes) return false;
            }
            WritePreset(n);
            return true;
        }

        /// <summary>Saves a new user preset (or prompts to update an existing user preset).</summary>
        public void Add()
        {
            string n = nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(n)) return;
            if (machine.IsUserPreset(n))
            {
                _ = AddUpdateAndCloseAsync();
                return;
            }
            SaveNew();
            Close();
        }

        async Task AddUpdateAndCloseAsync()
        {
            if (await UpdatePresetAsync(confirm: true)) Close();
        }

        void WritePreset(string name)
        {
            machine.SetPreset(name, new Preset(machine, false, true) { Comment = comment.Text });
            PresetsChanged?.Invoke();
            Fill();
            Select(name);
        }

        public void Delete()
        {
            if (list.SelectedItem is not string n || !machine.IsUserPreset(n)) return;
            machine.DeleteUserPreset(n);
            PresetsChanged?.Invoke();
            list.SelectedItem = null;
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
                    Title = "Import Presets",
                    AllowMultiple = true,
                    FileTypeFilter = ImportFileTypes,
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
