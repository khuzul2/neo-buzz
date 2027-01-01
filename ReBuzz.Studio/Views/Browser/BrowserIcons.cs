// #373: identity-colored icon tiles, door icons and quiet-line text helpers shared by the browser and Pick in Place.

using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Agent.Browser;
using ReBuzz.Agent.Guides;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Browser
{
    internal static class BrowserIcons
    {
        // Simple 16x16 vector glyphs so every icon scales cleanly in light and dark themes (#373).
        const string GlyphSynth = "M2,11 L5,5 L8,11 L11,5 L14,11";
        const string GlyphDrums = "M3,5 A5,2.2 0 1 1 13,5 A5,2.2 0 1 1 3,5 M3,5 L3,11 A5,2.2 0 0 0 13,11 L13,5";
        const string GlyphSampler = "M2,8 L4,8 L5.5,3 L7.5,13 L9.5,5 L11,10 L12.5,8 L14,8";
        const string GlyphEffects = "M3,4 H13 M3,8 H13 M3,12 H13 M6,2.5 V5.5 M10,6.5 V9.5 M5,10.5 V13.5";
        const string GlyphEq = "M2,10 C4,10 5,4 8,4 C11,4 12,11 14,11";
        const string GlyphSpace = "M8,8 M5.5,8 A2.5,2.5 0 1 1 10.5,8 A2.5,2.5 0 1 1 5.5,8 M3,8 A5,5 0 1 1 13,8 A5,5 0 1 1 3,8";
        const string GlyphDirt = "M9,2 L4,9 H8 L7,14 L12,7 H8 Z";
        const string GlyphModulation = "M2,8 C4,3 6,3 8,8 C10,13 12,13 14,8";
        const string GlyphDynamics = "M3,12 L8,7 L13,5 M3,12 H13";
        const string GlyphUtility = "M8,3 V13 M3,8 H13 M5,5 L11,11";
        const string GlyphNoteTools = "M6,12 V4 L12,3 V10 M4,12 A2,1.5 0 1 1 6,12 M10,10 A2,1.5 0 1 1 12,10";
        const string GlyphPlugin = "M6,3 V6 M10,3 V6 M4,6 H12 V9 A4,4 0 0 1 4,9 Z M8,13 V14";
        const string GlyphPreset = "M4,4 H12 M4,8 H10 M4,12 H8 M11,10 L12.5,12.5 L14,10";
        const string GlyphClip = "M3,4 H13 V12 H3 Z M5,7 H9 M7,9.5 H11";
        const string GlyphMidi = "M3,5 H13 V11 H3 Z M5.5,5 V8.5 M8,5 V8.5 M10.5,5 V8.5";

        /// <summary>Maps a machine entry to its identity category for tile color and icon (#373).</summary>
        public static MachineCategory CategoryOf(MachineEntry e)
        {
            if (e == null) return MachineCategory.Utility;
            int idx = MachineCatalog.Categories.ToList().IndexOf(e.Category);
            if (idx >= 0 && idx < Enum.GetValues(typeof(MachineCategory)).Length)
                return (MachineCategory)idx;
            if (e.Gear?.Instrument is { } inst)
            {
                if (inst.Type == InstrumentType.Control) return MachineCategory.Control;
                if (inst.Type == InstrumentType.Generator) return MachineCategory.Synth;
            }
            return MachineCategory.Utility;
        }

        /// <summary>Maps any browser item to its identity category (#373).</summary>
        public static MachineCategory CategoryOf(BrowserItem item)
        {
            if (item == null) return MachineCategory.Utility;
            if (item.Machine != null) return CategoryOf(item.Machine);
            return item.Kind switch
            {
                BrowserKind.Audio => MachineCategory.Sampler,
                BrowserKind.Midi => MachineCategory.Control,
                BrowserKind.Clip => MachineCategory.Modulation,
                BrowserKind.Preset => MachineCategory.Synth,
                _ => MachineCategory.Utility,
            };
        }

        static string GlyphFor(MachineEntry e)
        {
            if (e == null) return GlyphUtility;
            if (e.IsPlugin) return GlyphPlugin;
            return CategoryOf(e) switch
            {
                MachineCategory.Synth => GlyphSynth,
                MachineCategory.Drums => GlyphDrums,
                MachineCategory.Sampler => GlyphSampler,
                MachineCategory.Dynamics => GlyphDynamics,
                MachineCategory.EqFilter => GlyphEq,
                MachineCategory.DelayReverb => GlyphSpace,
                MachineCategory.Modulation => GlyphModulation,
                MachineCategory.Distortion => GlyphDirt,
                MachineCategory.Control => GlyphNoteTools,
                _ => GlyphUtility,
            };
        }

        static string GlyphFor(BrowserItem item)
        {
            if (item == null) return GlyphUtility;
            return item.Kind switch
            {
                BrowserKind.Plugin => GlyphPlugin,
                BrowserKind.Machine => GlyphFor(item.Machine),
                BrowserKind.Preset => GlyphPreset,
                BrowserKind.Audio => GlyphSampler,
                BrowserKind.Midi => GlyphMidi,
                BrowserKind.Clip => GlyphClip,
                _ => GlyphUtility,
            };
        }

        /// <summary>Vector glyph for one of the six door buttons (#373).</summary>
        public static string DoorGlyph(string sourceId) => sourceId switch
        {
            "cat:instruments" => GlyphSynth,
            "cat:drums" => GlyphDrums,
            "cat:effects" => GlyphEffects,
            "cat:control" => GlyphNoteTools,
            "cat:samples" => GlyphSampler,
            "cat:clips" => GlyphClip,
            _ => GlyphUtility,
        };

        /// <summary>A 14x14 stroked vector icon using the given brush (#373).</summary>
        public static Avalonia.Controls.Shapes.Path Icon(string geometry, IBrush stroke, double size = 14) => new()
        {
            Data = StreamGeometry.Parse(geometry),
            Stroke = stroke,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };

        /// <summary>A rounded icon tile in the category's identity color with guaranteed-contrast ink (#373).</summary>
        public static Border Tile(MachineCategory category, string glyph, double size = 28)
        {
            var ink = StudioTokens.Themed(() => StudioTokens.TextOn(StudioTokens.Identity(category)));
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(6),
                Background = StudioTokens.IdentityBrush(category),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Child = Icon(glyph, ink, size * 0.54),
                IsHitTestVisible = false,
            };
        }

        public static Border TileOf(MachineEntry entry) => Tile(CategoryOf(entry), GlyphFor(entry));

        public static Border TileOf(BrowserItem item) => Tile(CategoryOf(item), GlyphFor(item));

        public static Border ClipTile() => Tile(MachineCategory.Modulation, GlyphClip);

        /// <summary>Shortens UseFor at a natural clause boundary so it fits on one quiet line (#373).</summary>
        public static string ShortClause(string text, int maxChars = 64)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = text.Trim();
            // Prefer stopping at a colon, semicolon, em-dash or sentence end.
            int cut = s.IndexOfAny(new[] { ':', ';', '\u2014' });
            if (cut >= 12 && cut <= maxChars)
                return s[..cut].TrimEnd();
            int dot = s.IndexOf('.');
            if (dot >= 12 && dot <= maxChars)
                return s[..dot].TrimEnd();
            if (s.Length <= maxChars)
                return s.TrimEnd('.');
            // Otherwise shorten at the last comma or word boundary within maxChars.
            int comma = s.LastIndexOf(',', Math.Min(maxChars, s.Length - 1));
            if (comma >= 18)
                return s[..comma].TrimEnd();
            int space = s.LastIndexOf(' ', Math.Min(maxChars, s.Length - 1));
            return (space >= 16 ? s[..space] : s[..maxChars]).TrimEnd(',', ' ', '.');
        }

        /// <summary>Quiet second line for a machine or plug-in row (#373).</summary>
        public static string QuietLine(MachineEntry e)
        {
            if (e == null) return "";
            if (e.IsPlugin) return e.Vendor.Length > 0 ? e.Vendor : "Plug-in";
            if (e.UseFor.Length > 0) return ShortClause(e.UseFor);
            return BrowserRows.TagLineOf(e);
        }

        /// <summary>Quiet second line for any browser item (machine, plug-in, preset, sample, clip) (#373).</summary>
        public static string QuietLine(BrowserItem item)
        {
            if (item == null) return "";
            if (item.Kind == BrowserKind.Preset)
                return item.Group.Length > 0 ? item.Group : item.Id;
            if (item.Machine != null)
                return QuietLine(item.Machine);
            if (item.Kind == BrowserKind.Audio)
            {
                string ext = item.Path != null ? System.IO.Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant() : "";
                if (item.File is { SampleRate: > 0 } f)
                    return ext.Length > 0 ? $"{f.Seconds:0.0#}\u00A0s · {ext}" : $"{f.Seconds:0.0#}\u00A0s";
                if (item.Detail.Length > 0)
                    return ext.Length > 0 && !item.Detail.Contains(ext, StringComparison.OrdinalIgnoreCase)
                        ? $"{item.Detail} · {ext}"
                        : item.Detail;
                return ext.Length > 0 ? ext : "Audio";
            }
            if (item.Kind == BrowserKind.Midi) return "MIDI";
            if (item.Kind == BrowserKind.Clip)
                return item.Group.Length > 0 && item.Detail.Length > 0 ? $"{item.Group} · {item.Detail}" : item.Detail;
            return item.Detail;
        }
    }
}
