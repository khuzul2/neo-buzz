// Fork (docs/specs/stem-separation.md): Preferences ▸ Stems. Where the stem models are (Gear/Models/Stems, or a folder chosen here), which
// of the three qualities are installed, Install models… (the zip the stem-models workflow makes), and the cache of results.
// The weights are for personal use: they are never part of the app or the repository.

using System;
using System.IO;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ReBuzz.Core.AudioLibrary.Stems;

namespace ReBuzz.Studio.Shell.Preferences
{
    internal sealed class StemsPage : PrefsPage
    {
        readonly TextBox folder = new TextBox { Width = 420, Watermark = "Default: Gear/Models/Stems" };
        readonly Button choose = new Button { Content = "Choose…" };
        readonly Button install = new Button { Content = "Install models…" };
        readonly Button clear = new Button { Content = "Clear the cache" };
        readonly StackPanel found = new StackPanel { Spacing = 4 };
        readonly TextBlock details = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12, Foreground = Dim, Margin = new Avalonia.Thickness(0, 4) };
        string foundText = "";
        readonly TextBlock status = new TextBlock { Foreground = Dim, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

        public StemsPage(PrefsModel model) : base(model)
        {
            Heading("Stem models");
            Note("Separate stems… splits a clip or a file into vocals, drums, bass and other, on this computer, with one of three models: Fast, Balanced (slower, cleaner) " +
                 "and Best (slowest, cleanest). The models are not part of the app: Install models… takes the zip the Stem Models workflow makes. " +
                 "Their weights have no clear license: use them for yourself only, and do not share them.");
            Row("Models folder", folder, "Leave empty for Gear/Models/Stems of this installation (or, where that can't be written, the app's data folder).", choose);
            Row("", install);
            Heading("Installed");
            Body.Children.Add(found);
            var showDetails = new CheckBox { Content = "Details" };
            details.IsVisible = false;
            showDetails.IsCheckedChanged += (_, _) => details.IsVisible = showDetails.IsChecked == true;
            AutomationProperties.SetName(showDetails, "Show the models' details");
            Body.Children.Add(showDetails);
            Body.Children.Add(details);
            Heading("Results");
            Note("A separation is kept per audio and model (up to 2 GB; the oldest go first), so asking again is instant.");
            Row("", clear);
            Body.Children.Add(status);
            AutomationProperties.SetName(folder, "Stem models folder");
            AutomationProperties.SetName(choose, "Choose the stem models folder");
            AutomationProperties.SetName(install, "Install stem models");
            AutomationProperties.SetName(clear, "Clear the stem cache");

            folder.LostFocus += (_, _) => Commit();
            folder.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Commit(); };
            choose.Click += async (_, _) =>
            {
                try
                {
                    var top = TopLevel.GetTopLevel(this);
                    if (top == null) return;
                    var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with the stem models", AllowMultiple = false });
                    string path = picked.Count > 0 ? picked[0].Path?.LocalPath : null;
                    if (path != null) { folder.Text = path; Commit(); }
                }
                catch (Exception) { /* a picker that didn't open is not worth a failed click */ }
            };
            install.Click += async (_, _) =>
            {
                status.Text = await StemFlow.InstallModels();
                Refresh();
            };
            clear.Click += (_, _) =>
            {
                StemCache.Clear();
                status.Text = "The cache is empty.";
            };
            Refresh();
        }

        public override string Title => "Stems";

        internal TextBox FolderBox => folder;
        /// <summary>What the Installed list says, a line a model (for tests).</summary>
        internal string FoundText => foundText;
        internal Button InstallButton => install;

        void Commit()
        {
            StemModels.UserFolder = folder.Text ?? "";
            Refresh();
        }

        public override void Refresh()
        {
            Filling = true;
            try
            {
                folder.Text = StemModels.UserFolder;
                found.Children.Clear();
                var lines = new System.Collections.Generic.List<string>();
                var detail = new System.Collections.Generic.List<string>();
                foreach (var q in Enum.GetValues(typeof(StemQuality)).Cast<StemQuality>())
                {
                    var m = StemModels.For(q);
                    string line = m != null ? $"{StemModels.Name(q)} model: installed" : $"{StemModels.Name(q)} model: not installed";
                    lines.Add(line);
                    if (m != null) detail.Add($"{StemModels.Name(q)}: {m.Title} ({m.Id})");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                    row.Children.Add(new TextBlock { Text = line, VerticalAlignment = VerticalAlignment.Center });
                    if (m == null)
                    {
                        var button = new Button { Content = "Install…" };
                        AutomationProperties.SetName(button, $"Install the {StemModels.Name(q)} model");
                        button.Click += async (_, _) =>
                        {
                            status.Text = await StemFlow.InstallModels();
                            Refresh();
                        };
                        row.Children.Add(button);
                    }
                    found.Children.Add(row);
                }
                foundText = string.Join(Environment.NewLine, lines);
                details.Text = detail.Count == 0 ? "No model is installed yet." : string.Join(Environment.NewLine, detail);
            }
            finally
            {
                Filling = false;
            }
        }
    }
}
