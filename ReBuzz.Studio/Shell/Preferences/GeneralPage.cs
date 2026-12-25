// Fork (docs/specs/studio-mvp.md S7, ux-overhaul.md P3f): Preferences ▸ General: the general settings (BuzzGUI's GeneralSettings: note names,
// clip length, song loading...), shown from the agent's list (section "general"), without the ones only the Windows app reads.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using BuzzGUI.Interfaces;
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
            AddEditorChoice();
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

        /// <summary>
        /// The installed machines the double-click choice is offered for (UX43, D8): machines that have a manifest editor and no custom GUI of their own
        /// (machines with their own GUI always open it on double click). Tests may substitute their own list.
        /// </summary>
        internal static Func<IEnumerable<IMachineDLL>> EditorGear = () =>
            (StudioHost.Current?.Core?.MachineDLLs.Values ?? Enumerable.Empty<IMachineDLL>())
            .Where(d => !ReBuzz.Agent.ManifestEditorSettings.HasOwnGui(d));

        readonly ComboBox editorMachine = Choices(260);
        readonly CheckBox editorOnDoubleClick = new CheckBox { Content = "Double-click opens the editor" };
        List<IMachineDLL> editorChoices = new List<IMachineDLL>();
        internal ComboBox EditorMachine => editorMachine;
        internal CheckBox EditorOnDoubleClick => editorOnDoubleClick;

        /// <summary>
        /// "Double-click Opens Editor" used to sit in each machine's menu. It is the same per-machine setting, with the same default (on for a
        /// curated manifest on a machine with no window of its own), kept in the same place; here a machine is picked, then the choice made.
        /// </summary>
        void AddEditorChoice()
        {
            editorChoices = EditorGear().Where(ReBuzz.Agent.ManifestEditorSettings.Available)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (editorChoices.Count == 0) return;
            Heading("Machine Windows");
            Note("A double click on a machine opens its own window. For a machine that has a manifest editor, choose whether the double click " +
                 "opens that editor or the plain list of parameters (Parameters… in its menu always opens the list).");
            editorMachine.ItemsSource = editorChoices.Select(d => d.Name).ToList();
            Avalonia.Automation.AutomationProperties.SetName(editorMachine, "Machine");
            Row("Machine", editorMachine);
            Row("", editorOnDoubleClick);
            Filling = true;
            editorMachine.SelectedIndex = 0;
            Filling = false;
            ShowEditorChoice();
            editorMachine.SelectionChanged += (_, _) => ShowEditorChoice();
            editorOnDoubleClick.IsCheckedChanged += (_, _) =>
            {
                if (Filling || editorMachine.SelectedIndex < 0) return;
                ReBuzz.Agent.ManifestEditorSettings.Set(editorChoices[editorMachine.SelectedIndex], editorOnDoubleClick.IsChecked == true);
            };
        }

        void ShowEditorChoice()
        {
            if (editorMachine.SelectedIndex < 0) return;
            Filling = true;
            editorOnDoubleClick.IsChecked = ReBuzz.Agent.ManifestEditorSettings.OpensEditor(editorChoices[editorMachine.SelectedIndex]);
            Filling = false;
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

        public override string Title => "Advanced";
        public override bool ConfirmRestore => true;
        public override string RestoreWarning => "Put every engine flag back to its default? Songs can sound different with the defaults.";
    }
}
