// Fork (UX20, docs/specs/ux-overhaul.md): the seam between the tracker and the studio's house style. The tracker (the Modern Pattern
// Editor's Avalonia view) is a machine loaded in its own context from Gear and references only Avalonia, so it can't see the studio's
// tokens, key text or number field. They meet here, in the assembly both share (as ClipLaneHost does for the lanes): the studio sets
// the provider before the editor is made, and the tracker reads it. Nothing here draws; no UI toolkit is referenced (a control is
// handed over as an object, an Avalonia Control). With no provider (the engine's tests, the portable build without the studio) the
// tracker uses its own copies of the colours and a plain number box.

using System;

namespace BuzzGUI.Common
{
    /// <summary>A whole-number field of the studio's own kind (drag, wheel, type), for the tracker's toolbar.</summary>
    public interface IClipNumberField
    {
        /// <summary>The Avalonia Control to put in the toolbar.</summary>
        object Control { get; }

        int Value { get; set; }

        bool IsEnabled { get; set; }

        void SetRange(int minimum, int maximum);

        /// <summary>The user (not <see cref="Value"/>'s setter) changed the value.</summary>
        event Action<int> ValueChanged;
    }

    /// <summary>What the studio gives the tracker.</summary>
    public interface IClipEditorHost
    {
        /// <summary>A design token's colour (ARGB) in the theme in use: SurfaceBase, SurfaceView, SurfacePanel, SurfaceControl, SurfaceBorder, GridLine, ControlTrack, TextPrimary, TextSecondary, TextPlaceholder, TextDisabled, Accent, SelectionFill, Play.</summary>
        uint Token(string name);

        /// <summary>Keys as this platform writes them: "Ctrl+Shift+I" is "⌘⇧I" on a Mac; "" for keys the platform doesn't have.</summary>
        string KeyText(string keys);

        /// <summary>A number field for a toolbar: whole numbers from <paramref name="minimum"/> to <paramref name="maximum"/>, with a tip.</summary>
        IClipNumberField CreateNumberField(int minimum, int maximum, string tip);

        /// <summary>
        /// A dialog's content as the studio's dialogs make it (StudioDialog.Compose): the title in the body, the controls, the row of buttons in
        /// the platform's order. <paramref name="content"/> are Avalonia Controls and <paramref name="buttons"/> Avalonia Buttons given in the
        /// elsewhere order, one of them the default (Return) and one the cancel (Escape). Returns the content, an Avalonia Control.
        /// </summary>
        object ComposeDialog(string title, System.Collections.Generic.IEnumerable<object> content, params object[] buttons);
    }

    public static class ClipEditorHost
    {
        public static IClipEditorHost Provider { get; set; }
    }
}
