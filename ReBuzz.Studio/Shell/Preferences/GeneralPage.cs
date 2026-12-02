// Fork (docs/specs/studio-mvp.md S7, ux-overhaul.md P3f): Preferences ▸ General: the general settings (BuzzGUI's GeneralSettings: note names,
// clip length, song loading...), shown from the agent's list (section "general"), without the ones only the Windows app reads.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using ReBuzz.Agent.App;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell.Preferences
{
    using Control = Avalonia.Controls.Control;

    internal sealed class GeneralPage : PrefsPage
    {
        internal static readonly string[] WindowsOnlyGeneral =
        {
            "WPFIdealFontMetrics", "WPFSoftwareRendering", "SequenceView", "PianoKeyboardTopmost", "DpiScaling",
        };

        public GeneralPage(PrefsModel model) : base(model)
        {
            Heading("General");
            AddSection("general", WindowsOnlyGeneral);
            // Fork (ux-overhaul.md P6c): the portable package has no installer, so the default program for songs is set here (Windows only).
            associations = Associations();
            if (associations != null)
            {
                Heading("File types");
                Note("Open .nbl songs with NeoBuzz Live when they are double-clicked. Saved for this Windows user only; Restore gives back " +
                     "the program they opened with before.");
                assocButton.Click += (_, _) => ToggleAssociation();
                Row("Default program", assocButton, null, assocState);
                RefreshAssociation();
            }
        }

        /// <summary>Where the registry comes from: the real one on Windows (null elsewhere); tests put a store in memory.</summary>
        internal static Func<FileAssociations> Associations = FileAssociations.ForThisApp;

        readonly FileAssociations associations;
        readonly Button assocButton = new Button();
        readonly TextBlock assocState = new TextBlock { Foreground = Dim, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        internal Button AssociationButton => associations == null ? null : assocButton;
        internal string AssociationText => assocState.Text;

        void ToggleAssociation()
        {
            try
            {
                if (associations.IsDefault) associations.Remove(); else associations.Make();
            }
            catch (Exception e)
            {
                assocState.Text = "Could not change the file types: " + e.Message;
                return;
            }
            RefreshAssociation();
        }

        void RefreshAssociation()
        {
            bool isDefault = associations.IsDefault;
            assocButton.Content = isDefault ? "Restore the previous default for .nbl" : "Make NeoBuzz Live the default for .nbl";
            if (isDefault) { assocState.Text = "NeoBuzz Live opens .nbl songs."; return; }
            string now = associations.CurrentFor(".nbl");
            assocState.Text = now == null ? "No program is set for .nbl songs." : "Now opened by: " + now + ".";
        }

        public override string Title => "General";
    }

    /// <summary>
    /// Preferences ▸ Advanced: today's engine flags (BuzzGUI's EngineSettings), which change how audio is made: songs can sound different.
    /// The two settings that are numbers (undo history memory, snapshot interval) are number fields with their unit after them, and the
    /// ones that aren't finished sit behind "Show experimental".
    /// </summary>
    internal sealed class AdvancedPage : PrefsPage
    {
        /// <summary>Settings only ReBuzz.exe (WPF, Windows) reads.</summary>
        internal static readonly string[] WindowsOnlyEngine = { "AudioBufferFillThread" };

        /// <summary>The numbers' largest value (a field takes nothing above it).</summary>
        static readonly Dictionary<string, decimal> NumberMaxima = new Dictionary<string, decimal>
        {
            ["advanced.HistoryMemoryMB"] = 65536, ["advanced.SnapshotIntervalMinutes"] = 1440,
        };

        readonly List<(SettingEntry Entry, StudioNumberField Field)> numbers = new List<(SettingEntry, StudioNumberField)>();
        readonly List<Control> experimental = new List<Control>();
        readonly CheckBox showExperimental = new CheckBox { Content = "Show experimental" };

        public AdvancedPage(PrefsModel model) : base(model)
        {
            Heading("Engine flags");
            Note("These change how audio is made, so a song can sound different. They apply at once, except where they say restart. " +
                 "Restore Defaults puts every flag back.");
            // The section is registered for Restore Defaults; its rows are added here, in the settings' order.
            AddSection("advanced", model?.Section("advanced").Select(e => e.Name).ToArray() ?? WindowsOnlyEngine);
            if (model == null) return;
            foreach (var entry in model.Section("advanced").Where(e => e.UseInstead == null && !WindowsOnlyEngine.Contains(e.Name)))
            {
                if (NumberMaxima.TryGetValue(entry.Key, out decimal max)) { AddNumber(entry, max); continue; }
                int before = Body.Children.Count;
                AddEntry(entry);
                if (PrefsModel.IsExperimental(entry))
                    for (int i = before; i < Body.Children.Count; i++)
                    {
                        Body.Children[i].IsVisible = false;
                        experimental.Add((Control)Body.Children[i]);
                    }
            }
            if (experimental.Count > 0)
            {
                Row("", showExperimental, "Settings that aren't finished. They can change how a song sounds.");
                Avalonia.Automation.AutomationProperties.SetName(showExperimental, "Show experimental settings");
                showExperimental.IsCheckedChanged += (_, _) =>
                {
                    foreach (var row in experimental) row.IsVisible = showExperimental.IsChecked == true;
                };
            }
        }

        /// <summary>A whole-number setting as a number field with its unit after it (it shows the value the setting holds).</summary>
        void AddNumber(SettingEntry entry, decimal max)
        {
            var field = new StudioNumberField { Minimum = 0, Maximum = max, Increment = 1, ShowSteppers = true, Value = 0 };
            string label = PrefsModel.Label(entry), unit = PrefsModel.Unit(entry);
            var problem = new TextBlock { Foreground = Problem, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
            Avalonia.Automation.AutomationProperties.SetName(field, label);
            field.Edited += value =>
            {
                if (Filling) return;
                try
                {
                    problem.IsVisible = false;
                    Model.Apply(entry, ((long)value).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception e)
                {
                    problem.Text = e.Message;
                    problem.IsVisible = true;
                    RefreshSettings();
                }
            };
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
            {
                field,
                new TextBlock { Text = unit, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center },
            } };
            Row(label, line, PrefsModel.Help(entry), problem);
            numbers.Add((entry, field));
            Refresh();
        }

        /// <summary>The number setting's field, by its key ("advanced.HistoryMemoryMB"), for tests.</summary>
        internal StudioNumberField NumberField(string key) => numbers.FirstOrDefault(n => n.Entry.Key == key).Field;

        /// <summary>The "Show experimental" switch (null when no setting is experimental).</summary>
        internal CheckBox ShowExperimentalBox => experimental.Count > 0 ? showExperimental : null;

        /// <summary>The rows "Show experimental" reveals.</summary>
        internal IReadOnlyList<Control> ExperimentalRows => experimental;

        public override void Refresh()
        {
            bool was = Filling;
            Filling = true;
            try
            {
                foreach (var (entry, field) in numbers)
                    if (!field.Busy && decimal.TryParse(SettingsService.Get(entry), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out decimal v))
                        field.Value = v;
            }
            finally
            {
                Filling = was;
            }
        }

        public override string Title => "Advanced";
        public override bool ConfirmRestore => true;
        public override string RestoreWarning => "Put every engine flag back to its default? Songs can sound different with the defaults.";
    }
}
