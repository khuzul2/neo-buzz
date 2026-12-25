#nullable disable
// Neo Patch's editor (docs/specs/neo-patch.md §4.5, NP2): the inner canvas on the Neo editor kit, one source for WPF and Avalonia. The kit's shell gives the
// header (name, presets); the body is the canvas surface (Editor/PatchSurface*.cs, PatchPanel.cs), drawn on the kit's canvas and driven through its
// pointer surface. Edits go through the PatchEditModel (Engine/Editor/): each is one step on the song's undo stack (PatchEditAction), compiled off the
// audio thread and swapped in at a block boundary by the engine. Macros 1 to 16 are the machine's parameters: the strip writes them as the knobs do.

using System;
using System.Collections.Generic;
using System.Linq;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
#endif
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Patch
{
    internal sealed class NeoPatchEditor : NeoEditor
    {
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Synth, NeoColor.FromRgb(0xFF, 0x5C, 0x8A));

        protected override string Title => "Neo Patch";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        /// <summary>What the body built, for tests.</summary>
        internal PatchSurface Surface { get; private set; }
        internal PatchEditModel Model { get; private set; }
        internal InteractiveGraph View { get; private set; }
        internal TextBlock VoicesReadout { get; private set; }
        internal TextBlock SampleReadout { get; private set; }

        static string FormatSampleLabel(NeoPatchMachine machine) =>
            string.IsNullOrEmpty(machine?.UserSampleName) ? "No user sample" : "Sample: " + machine.UserSampleName;

        static string FormatVoicesLabel(NeoPatchMachine machine, EditorContext ctx) =>
            $"{machine?.Engine.Runtime.ActiveVoices ?? 0}/{(int)Math.Round(ctx.Value(P.Voices))} voices";

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoPatchMachine;
            if (machine == null) return new TextBlock { Text = "Neo Patch's engine is not loaded.", Foreground = Theme.Text, Margin = new Thickness(10) };

            var sampleLabel = new TextBlock
            {
                Foreground = Theme.DimText,
                FontFamily = Theme.FontFamily,
                FontSize = 11,
                Width = 150,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = FormatSampleLabel(machine),
            };
            SampleReadout = sampleLabel;

            var voicesLabel = new TextBlock
            {
                Foreground = Theme.DimText,
                FontFamily = Theme.FontFamily,
                FontSize = 11,
                Width = 86,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Text = FormatVoicesLabel(machine, ctx),
            };
            VoicesReadout = voicesLabel;

            var loadSample = new ActionButton("Load Sample…", AccentColor, 108)
            {
                ToolTip = "Load a WAV file as the user sample played by Sample nodes (User source)",
            };

            void OpenSampleDialog()
            {
                EditorFiles.Open(loadSample, "Load a sample", "Samples (*.wav)|*.wav|All files (*.*)|*.*", file =>
                {
                    try
                    {
                        StateEdit.Run(ctx, "Load sample", machine, m => m.CloneState(), (m, s) => m.MachineState = s, () =>
                        {
                            machine.LoadUserSample(file);
                            sampleLabel.Text = FormatSampleLabel(machine);
                        });
                        ctx.RaiseChanged();
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't load {System.IO.Path.GetFileName(file)}: {e.Message}", "Neo Patch", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            }
            loadSample.Click += OpenSampleDialog;

            void OpenImportPatchDialog()
            {
                EditorFiles.Open(loadSample, "Import patch", "Neo Patch (*.txt)|*.txt|All files (*.*)|*.*", file =>
                {
                    try
                    {
                        string text = System.IO.File.ReadAllText(file);
                        if (PatchText.Load(text) == null)
                            throw new InvalidOperationException("Not a valid Neo Patch text file.");
                        StateEdit.Run(ctx, "Import patch", machine, m => m.CloneState(), (m, s) => m.MachineState = s, () =>
                        {
                            var next = machine.CloneState();
                            next.Patch = text;
                            machine.MachineState = next;
                        });
                        ctx.RaiseChanged();
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't import {System.IO.Path.GetFileName(file)}: {e.Message}", "Neo Patch", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            }

            void OpenExportPatchDialog()
            {
                string suggested = string.IsNullOrWhiteSpace(machine.Engine.Graph.Name) ? "patch.txt" : machine.Engine.Graph.Name.Trim() + ".txt";
                EditorFiles.Save(loadSample, "Export patch", "Neo Patch (*.txt)|*.txt|All files (*.*)|*.*", suggested, file =>
                {
                    try
                    {
                        System.IO.File.WriteAllText(file, machine.Engine.Text());
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't export {System.IO.Path.GetFileName(file)}: {e.Message}", "Neo Patch", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            }

            var model = new PatchEditModel(machine.Engine, new SongHistory(ctx.Machine));
            var surface = new PatchSurface(model, new MacroHost(ctx, machine, OpenSampleDialog, OpenImportPatchDialog, OpenExportPatchDialog), AccentColor);
            Model = model;
            surface.TidyIfStacked();
            Surface = surface;
            bool restored = !string.IsNullOrEmpty(machine.View);
            surface.ViewText = machine.View;
            if (!restored) surface.Fit();
            string saved = surface.ViewText;
            var view = new InteractiveGraph(PatchSurface.Width, PatchSurface.Height, (g, r) =>
            {
                surface.Draw(g, r);
                string now = surface.ViewText;
                if (now != saved) { saved = now; machine.View = now; }
            }, surface, animate: true);
            View = view;

            Poll.Every(voicesLabel, 0.25, () =>
            {
                string vt = FormatVoicesLabel(machine, ctx);
                if (voicesLabel.Text != vt) voicesLabel.Text = vt;
                string st = FormatSampleLabel(machine);
                if (sampleLabel.Text != st) sampleLabel.Text = st;
            });

            var voiceBar = new Section("Voice and Output", AccentColor, Layout.Row(
                new ParamKnob(ctx, P.Volume, "Volume", 34),
                new ParamKnob(ctx, P.Voices, "Voices", 34),
                new ParamKnob(ctx, P.Glide, "Glide", 34),
                new ParamKnob(ctx, P.VelLevel, "Velocity", 34),
                Layout.Gap(12),
                Layout.Column(Layout.Gap(1, 6), new ParamChoice(ctx, P.AudioMod, "Audio-Rate Mod", 44)),
                Layout.Gap(18),
                Layout.Column(Layout.Gap(1, 18), loadSample),
                Layout.Gap(8),
                sampleLabel,
                Layout.Gap(12),
                voicesLabel));

            Action replaced = () =>
            {
                model.Replaced();
                sampleLabel.Text = FormatSampleLabel(machine);
            };
            machine.PatchReplaced += replaced;
            view.Unloaded += (s, e) => machine.PatchReplaced -= replaced;
            return Layout.Rows(view, voiceBar);
        }

        /// <summary>The macros are the machine's parameters, 0 to 1000 raw.</summary>
        sealed class MacroHost : IPatchSurfaceHost
        {
            readonly EditorContext ctx;
            readonly NeoPatchMachine machine;
            readonly Action pickSample, importPatch, exportPatch;
            public MacroHost(EditorContext ctx, NeoPatchMachine machine, Action pickSample, Action importPatch, Action exportPatch)
            {
                this.ctx = ctx;
                this.machine = machine;
                this.pickSample = pickSample;
                this.importPatch = importPatch;
                this.exportPatch = exportPatch;
            }
            public float Macro(int i) => ctx.Raw(P.Macro1 + i) / 1000f;
            public void SetMacro(int i, float value01) => ctx.Set(P.Macro1 + i, (int)Math.Round(Math.Clamp(value01, 0f, 1f) * 1000));
            public void BeginMacro() => ctx.Edits?.Begin();
            public void EndMacro() => ctx.Edits?.End();
            public int Voices => (int)Math.Round(ctx.Value(P.Voices));
            public int ActiveVoices => machine?.Engine.Runtime.ActiveVoices ?? 0;
            public string UserSampleName => machine?.UserSampleName ?? "";
            public void PickUserSample() => pickSample?.Invoke();
            public void ImportPatch() => importPatch?.Invoke();
            public void ExportPatch() => exportPatch?.Invoke();
            public double Tempo => ctx.SongTempo();
        }
    }
}
