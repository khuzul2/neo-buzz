// Fork (docs/specs/ux-overhaul.md §4): the studio's one keymap. The menus (both menu bars), the shortcuts window and the
// tooltips are made from it, so a key is written once: the app's commands (with their menu, title and keys, the first the
// one shown in menus, the others alternates such as Buzz's F-keys), and each view's own keys (the tracker's note entry,
// the Session View's scene digits…), which the views handle themselves and the shortcuts window lists by view.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;

namespace ReBuzz.Studio.Shell.Commands
{
    /// <summary>One of the app's commands: where it is, what it's called, its keys, and a line of help.</summary>
    internal sealed class CommandInfo
    {
        public string Id { get; init; }
        public string Menu { get; init; }
        /// <summary>Its menu text, with the in-window menu's access key ("Cu_t").</summary>
        public string Title { get; init; }

        /// <summary>Its text without the access key ("Cut").</summary>
        public string Text => Title?.Replace("_", "");

        /// <summary>Its keys on Windows and Linux ("Cmd+D|F7"): the first is shown in menus, the others are alternates.</summary>
        public string Keys { get; init; }

        /// <summary>Its keys on a Mac, when they differ.</summary>
        public string MacKeys { get; init; }

        /// <summary>
        /// Whether the first key is a macOS menu-bar key equivalent. Off for keys a view or a text box also has (Space, ⌫,
        /// the single-key transport keys): the menu bar would take them first; the item's text names them instead.
        /// </summary>
        public bool Native { get; init; } = true;

        /// <summary>Where a key that isn't everywhere acts ("Machines, Session and Song Notes").</summary>
        public string Where { get; init; }

        public string Help { get; init; }

        public string KeysFor(bool mac) => mac && MacKeys != null ? MacKeys : Keys;

        /// <summary>The key a menu shows (the first), or null.</summary>
        public KeyGesture Gesture(bool? mac = null) => KeyText.Parse(KeyText.Split(KeysFor(mac ?? KeyText.IsMac)).FirstOrDefault(), mac);

        /// <summary>Every key, the first one first.</summary>
        public IEnumerable<KeyGesture> Gestures(bool? mac = null) => KeyText.Split(KeysFor(mac ?? KeyText.IsMac)).Select(k => KeyText.Parse(k, mac));

        /// <summary>The keys as the user reads them: "R or F7".</summary>
        public string KeyLabel(bool? mac = null) => KeyText.Of(KeysFor(mac ?? KeyText.IsMac), mac);

        /// <summary>A tooltip: "Record (R or F7)", and the help line under it.</summary>
        public string Tip(string extra = null)
        {
            string keys = KeyLabel();
            string tip = keys.Length > 0 ? $"{Text.TrimEnd('…')} ({keys})" : Text.TrimEnd('…');
            if (!string.IsNullOrEmpty(Help)) tip += "\n" + Help;
            if (!string.IsNullOrEmpty(extra)) tip += "\n" + extra;
            return tip;
        }
    }

    /// <summary>A view's own key, for the shortcuts window: "Machines", "M", "mute the selected machines".</summary>
    internal sealed record ViewKey(string Section, string Keys, string What);

    internal static class StudioKeymap
    {
        /// <summary>The id of "Maximize Detail Panel": the saved key maps know it by this spelling, so it is kept.</summary>
        public const string MaximizeId = "view.maximise"; // wording-ok: the id saved key maps use

        /// <summary>Where the single transport keys act: the Arrangement, the Clip editor and Song Notes type letters, so the F-key or the button is the way there.</summary>
        public const string SingleKeyViews = "Machines and Session";

        static CommandInfo C(string id, string menu, string title, string keys = null, string mac = null, bool native = true, string where = null, string help = null) =>
            new CommandInfo { Id = id, Menu = menu, Title = title, Keys = keys, MacKeys = mac, Native = native, Where = where, Help = help };

        /// <summary>The app's commands, in menu order.</summary>
        public static IReadOnlyList<CommandInfo> Commands { get; } = new[]
        {
            C("file.new", "File", "_New", "Cmd+N"),
            C("file.open", "File", "_Open…", "Cmd+O"),
            C("file.close", "File", "_Close Window", "Cmd+W", help: "Closes the window in front; on the main window, closes the song (it asks to save first)"),
            C("file.save", "File", "_Save", "Cmd+S"),
            C("file.saveas", "File", "Save _As…", "Shift+Cmd+S"),
            C("file.export", "File", "_Export Audio…", "Shift+Cmd+R", help: "Renders the song, or its loop, to a WAV file (16, 24 or 32 bit float, dither, sample rate, stems)"),
            C("file.revert", "File", "Re_vert to Saved", help: "Opens the saved song again, after asking: the changes since are lost"),
            C("file.exit", "File", "E_xit", "Cmd+Q"),

            C("edit.undo", "Edit", "_Undo", "Cmd+Z", help: "The selected view's last edit first, then the song's"),
            C("edit.redo", "Edit", "_Redo", "Cmd+Y", "Shift+Cmd+Z"),
            C("edit.cut", "Edit", "Cu_t", "Cmd+X"),
            C("edit.copy", "Edit", "_Copy", "Cmd+C"),
            C("edit.paste", "Edit", "_Paste", "Cmd+V"),
            C("edit.duplicate", "Edit", "_Duplicate", "Cmd+D", help: "Machines, arrangement blocks and clips, placed right after themselves"),
            C("edit.delete", "Edit", "De_lete", "Delete|Back", "Back|Delete", native: false, help: "The selection; in the Session View the clip leaves its slot (with Shift its clip goes)"),
            C("edit.selectall", "Edit", "Select _All", "Cmd+A"),
            C("edit.deselect", "Edit", "Deselect All", "Shift+Cmd+A|Esc"),
            C("edit.rename", "Edit", "Re_name…", "Cmd+R", help: "The selected machine, track or clip"),
            C("edit.mapmode", "Edit", "MIDI _Map Mode", "Ctrl+Alt+K", "Alt+Cmd+K", help: "Outlines every control a MIDI controller can drive: click one, then move a knob or press a key on any controller to map it. Esc ends it, Delete unmaps the control waiting"),
            C("track.previous", "Edit", "Pre_vious Track", "Alt+Up", native: false, help: "Selects the track before: the knobs and keys of your MIDI controllers drive it (a controller button can do it too)"),
            C("track.next", "Edit", "Ne_xt Track", "Alt+Down", native: false, help: "Selects the next track: the knobs and keys of your MIDI controllers drive it (a controller button can do it too)"),
            C("edit.preferences", "Edit", "Pr_eferences…", "Cmd+Comma"),

            C("transport.playstop", "Transport", "Play or St_op", "Space", native: false, help: "In every view, not while typing in a box"),
            // UX44 (A-071): F5 and F8 are Buzz's own keys and stay (the buttons' tooltips and the shortcuts window name them), but the Transport menu has the one Play or Stop item.
            C("transport.play", "Transport", "_Play", "F5"),
            C("transport.stop", "Transport", "_Stop", "F8", help: "Stop again to silence everything"),
            C("transport.record", "Transport", "_Record", "R|F7", native: false, where: SingleKeyViews),
            C("transport.loop", "Transport", "_Loop", "C", native: false, where: SingleKeyViews),
            C("transport.metronome", "Transport", "_Metronome", "K", native: false, where: SingleKeyViews, help: "A click on every beat, heard and never recorded"),
            C("transport.start", "Transport", "_Go to Start", "Home", native: false, where: SingleKeyViews),
            C("transport.restartaudio", "Transport", "Restart _Audio", "F12", help: "Opens the audio device again"),

            C("view.sequence", "View", "_Arrangement", "Cmd+1|F4", help: "The arrangement"),
            C("view.session", "View", "S_ession", "Cmd+2|Ctrl+Tab", help: "Ctrl+Tab again: back to the arrangement"),
            C("view.machines", "View", "_Machines", "Cmd+3|F3"),
            C("view.pattern", "View", "_Tracker", "Cmd+4|Ctrl+Alt+1", "Cmd+4|Alt+Cmd+1", help: "The detail panel's Tracker, docked under the view"),
            C(MaximizeId, "View", "_Maximize Detail Panel", "Shift+Cmd+F|F2", help: "The detail panel's page (the Tracker, or the Mixer: Compact becomes Full) over the whole window, and back (F2 renames a clip in the Session View)"),
            C("view.notes", "View", "Song _Notes", "Cmd+5|F10", help: "Opens the Song Notes window"),
            C("view.history", "View", "_History & Snapshots", "Ctrl+Alt+H", "Alt+Cmd+H", help: "Shows or hides the History & Snapshots window"),
            C("view.inspector", "View", "_Inspector", "Ctrl+Alt+I", "Alt+Cmd+I", help: "Shows or hides the clip and machine inspector"),
            C("view.browser", "View", "_Browser", "Ctrl+Alt+B", "Alt+Cmd+B", help: "Shows or hides the panel on the left: the machines to add, and the clips of the selection"),
            C("view.detail", "View", "Show _Detail Panel", "Ctrl+Alt+D", "Alt+Cmd+D", help: "Shows or hides the panel under the view: the Tracker and the piano roll"),
            C("view.pianoroll", "View", "_Piano Roll", "Ctrl+Alt+2", "Alt+Cmd+2", help: "The detail panel's piano roll: the Tracker's notes as a grid, edited in the same clip"),
            C("view.device", "View", "D_evice", "Ctrl+Alt+3", "Alt+Cmd+3", help: "The detail panel's Device page: the selected machine's parameters, grouped and searchable, its editor, and the piano keyboard under it"),
            C("view.detailaudio", "View", "_Audio", "Ctrl+Alt+4", "Alt+Cmd+4", help: "The detail panel's Audio page: the selected audio clip, its waveform and warp markers"),
            C("view.detailmixer", "View", "Mi_xer", "Ctrl+Alt+5", "Alt+Cmd+5", help: "The detail panel's Mixer page: every track, group and return and the Master, Compact; the maximize key makes it Full"),
            C("device.find", "View", "_Find Parameter", "Cmd+F", help: "Searches the parameters of the Device page"),
            C("device.window", "View", "Open Device _Window", "Ctrl+Alt+O", "Alt+Cmd+O", help: "Opens the selected track's plug-in UI or device editor window"),
            C("view.addmachine", "View", "Add _Machine…", "Shift+Cmd+N", help: "Opens the machine browser on the Machine View, to search and add a machine (a double click on empty canvas does too)"),
            C("view.cpu", "View", "C_PU Monitor", help: "Every machine's share of the audio engine's time, and the engine's total"),
            C("view.recorder", "View", "_Hard Disk Recorder", help: "Records the Master to a wave file as it plays, or over the song's loop"),
            C("view.console", "View", "_Debug Console", help: "The engine's log: what machines and the engine report"),
            C("view.midibindings", "View", "MI_DI Bindings", help: "Every parameter a MIDI controller drives, with its channel and controller"),
            C("view.midipage", "View", "MIDI _Controller Page", help: "The selected track's controller knob page (K1..K8, Teach knobs)"),
            C("view.pianokeyboard", "View", "Piano _Keyboard", help: "An on-screen keyboard that plays the machine with the MIDI focus (the Keys button in the MIDI bar does the same)"),
            C("view.samples", "View", "Samp_les", help: "The song's wavetable: the slots (hex, as Buzz shows them), their names, loops and waveforms; load, replace, clear, play"),
            C("view.modulation", "View", "Mod_ulation Matrix", help: "Every modulation in the song as a table, with + Add; the keyboard's way to drag-to-modulate"),
            // UX44 (A-070): not a View menu item (the menu has the one Mixer); its key stays, listed under Session.
            C("view.mixer", "Session", "Session Mi_xer", "Ctrl+Alt+M", "Alt+Cmd+M", help: "Shows or hides the mixer under the Session View's grid"),

            C("edit.songproperties", "Edit", "Song P_roperties…", help: "Tempo and ticks per beat of the song"),

            C("window.minimize", "Window", "_Minimize", null, "Cmd+M"),
            C("window.zoom", "Window", "_Zoom"),
            C("window.front", "Window", "_Bring All to Front"),
            C("window.agent", "Window", "_Agent Connection…", help: "Preferences ▸ Agent: lets an AI agent work in the studio"),

            C("help.guide", "Help", Product.Name + " _Guide", help: "Opens the guide to the studio, the machines and the agent"),
            C("help.shortcuts", "Help", "_Keyboard Shortcuts…", "Cmd+Slash", help: "This list, searchable"),
            C("help.report", "Help", "_Report a Problem…", help: "Opens a new problem report with this version and system filled in"),
            C("help.logfolder", "Help", "Show _Log Folder", help: "Opens the folder with the log files, to attach to a report"),
            C("help.about", "Help", "_About " + Product.Name),
            C("app.about", "App", "About " + Product.Name),
            C("app.preferences", "App", "Preferences…", null, "Cmd+Comma"),
        };

        public static CommandInfo Get(string id) => Commands.First(c => c.Id == id);

        /// <summary>A command's tooltip: "Record (R or F7)" and its help line.</summary>
        public static string Tip(string id, string extra = null) => Get(id).Tip(extra);

        /// <summary>
        /// The five pages of the Detail panel in tab order, each with the key that shows it (UX44, A-070): ⌥⌘1 to ⌥⌘5 on a Mac,
        /// Ctrl+Alt+1 to 5 elsewhere. The Tracker's ⌘4 is its place in the view list and stays.
        /// </summary>
        public static readonly string[] DetailPages = { "view.pattern", "view.pianoroll", "view.device", "view.detailaudio", "view.detailmixer" };

        /// <summary>The key that shows Detail page <paramref name="page"/> (0 = Tracker … 4 = Mixer).</summary>
        public static KeyGesture DetailKey(int page, bool? mac = null) => Get(DetailPages[page]).Gestures(mac).Last();

        /// <summary>
        /// Each view's own keys, which the views handle themselves, as a Mac (or not; default: this platform) writes them. One line each:
        /// a short fragment starting with a capital, no full stop; the sections are the views' names (UX44, A-082).
        /// </summary>
        public static IEnumerable<ViewKey> ViewKeys(bool? onMac = null)
        {
            bool mac = onMac ?? KeyText.IsMac;
            string K(string keys) => KeyText.Of(keys, mac);
            string cmd = mac ? "⌘" : "Ctrl";
            string alt = mac ? "⌥" : "Alt";
            yield return new ViewKey("Transport", K("Shift+Space"), "Play the clip from the cursor, or stop it");

            const string M = "Machines";
            yield return new ViewKey(M, "Shift+drag", "Connect one machine to another");
            yield return new ViewKey(M, "Double-click", "Open a machine's editor or parameters");
            yield return new ViewKey(M, K("Cmd+D"), "Duplicate the selected machines");
            yield return new ViewKey(M, K(mac ? "Back|Delete" : "Delete|Back"), "Delete the selected machines");
            yield return new ViewKey(M, K("Cmd+A"), "Select all");
            yield return new ViewKey(M, K("Shift+Cmd+A|Esc"), "Deselect all");
            yield return new ViewKey(M, K(mac ? "M" : "M|Ctrl+M"), "Mute the selected machines");
            yield return new ViewKey(M, "S", "Solo the selected generators");
            yield return new ViewKey(M, "B", "Bypass the selected effects");
            yield return new ViewKey(M, K("Cmd+U"), "Unmute every machine");
            yield return new ViewKey(M, K("Cmd+R"), "Rename the selected machine");
            yield return new ViewKey(M, cmd + " + wheel, or pinch", "Zoom");
            yield return new ViewKey(M, "Tracks button", "Color the machines by track");
            yield return new ViewKey(M, "Point at a chip", "Light that track's path");
            yield return new ViewKey(M, "Click a chip", "Select the track's generator");
            yield return new ViewKey(M, "← → Home End", "Move from chip to chip");

            const string X = "Mixer";
            yield return new ViewKey(X, K(Get("view.detailmixer").KeysFor(mac)), "Show the Detail mixer");
            yield return new ViewKey(X, "Double-click the Master", "Open the Full mixer over the window");
            yield return new ViewKey(X, "A group's ▾ line", "Fold the group's tracks into its strip");
            yield return new ViewKey(X, "Right-click a strip's name", "Choose the track's color");
            yield return new ViewKey(X, "Drag or wheel", "Move a fader, pan or send (Shift: fine)");
            yield return new ViewKey(X, "Double-click", "Reset a fader, pan or send");
            yield return new ViewKey(X, "Click the Master peak", "Reset the peak hold");

            const string A = "Arrangement";
            yield return new ViewKey(A, "Arrows, Page Up/Down, Home, End", "Move the cursor (Shift: select)");
            yield return new ViewKey(A, "0–9, a–z", "Place the clip with that key");
            yield return new ViewKey(A, ", - _ .", "Break, mute, thru, clear the step");
            yield return new ViewKey(A, K("Enter"), "Edit the clip under the cursor");
            yield return new ViewKey(A, K("Insert") + " / " + K("Delete"), "Insert or delete a bar on the track");
            yield return new ViewKey(A, K("Back"), "Clear the step before the cursor");
            yield return new ViewKey(A, K("Cmd+D"), "Duplicate the selection after itself");
            yield return new ViewKey(A, K("Cmd+X") + " " + K("Cmd+C") + " " + K("Cmd+V"), "Cut, copy, paste");
            yield return new ViewKey(A, K("Cmd+I") + " / " + K(mac ? "Shift+Cmd+Back" : "Shift+Cmd+Delete"), "Insert or delete a bar on every track");
            yield return new ViewKey(A, K("Cmd+Up") + " / " + K("Cmd+Down"), "Move the track up or down");
            yield return new ViewKey(A, K("Cmd+Delete"), "Delete the track");
            yield return new ViewKey(A, K("Cmd+M") + " / " + K("Cmd+L"), "Mute or solo the track's machine");
            yield return new ViewKey(A, K("Cmd+B") + " / " + K("Cmd+E"), "Set loop start or song end at the cursor");
            yield return new ViewKey(A, K("Cmd+T"), "Set the time signature from the cursor");
            yield return new ViewKey(A, K("Cmd+R"), "Rename the track's machine");
            yield return new ViewKey(A, K("Cmd+Enter"), "Open the menu");
            yield return new ViewKey(A, "E", "Show or hide the envelope curves");
            yield return new ViewKey(A, K("Esc"), "Deselect");

            const string S = "Session";
            yield return new ViewKey(S, "Arrows", "Move the selection");
            yield return new ViewKey(S, K("Enter"), "Launch the selected slot");
            yield return new ViewKey(S, "1–9", "Launch scene 1–9");
            yield return new ViewKey(S, K(mac ? "Back|Delete" : "Delete|Back"), "Remove the clip from its slot");
            yield return new ViewKey(S, K(mac ? "Shift+Back|Shift+Delete" : "Shift+Delete|Shift+Back"), "Delete the clip itself (asks first)");
            yield return new ViewKey(S, K("Cmd+D"), "Duplicate the clip into the slot below");
            yield return new ViewKey(S, K("Cmd+R") + " or F2", "Rename the clip");
            yield return new ViewKey(S, K("Shift+Cmd+M"), "Create a clip in the selected slot");
            yield return new ViewKey(S, K("Cmd+I"), "Insert a scene below the selection");
            yield return new ViewKey(S, K("Cmd+Z") + " / " + K(mac ? "Shift+Cmd+Z" : "Cmd+Y"), "Undo or redo grid edits");
            yield return new ViewKey(S, K("Alt+Cmd+Z"), "Undo the last launch");
            yield return new ViewKey(S, K("Esc"), "Cancel MIDI Map");
            yield return new ViewKey(S, cmd + " + double-click", "Open a clip's notes in the Piano Roll");

            const string R = "Piano Roll";
            yield return new ViewKey(R, "Double-click", "Add a note, or delete one");
            yield return new ViewKey(R, "Drag", "Move notes (a note's end: its length)");
            yield return new ViewKey(R, "Shift or " + alt + " while dragging", "Move off the grid");
            yield return new ViewKey(R, K(mac ? "Back|Delete" : "Delete|Back"), "Delete the selected notes");
            yield return new ViewKey(R, K("Cmd+A"), "Select all notes");
            yield return new ViewKey(R, "Left / Right", "Move the notes (Shift: change their length)");
            yield return new ViewKey(R, "Up / Down", "Transpose the notes (Shift: an octave)");
            yield return new ViewKey(R, K("Cmd+Up") + " / " + K("Cmd+Down"), "Change the notes' velocity");
            yield return new ViewKey(R, K("Cmd+D"), "Duplicate the selected notes after themselves");
            yield return new ViewKey(R, "Q", "Quantize the selected notes");

            const string EN = "Envelopes";
            yield return new ViewKey(EN, "Click", "Add a point (a double click deletes one)");
            yield return new ViewKey(EN, "Drag a point", "Move it in time and value (Shift: off the grid)");
            yield return new ViewKey(EN, "Drag on empty space", "Select the points inside the box");
            yield return new ViewKey(EN, "Shift or " + cmd + " + click", "Add a point to the selection, or take it out");
            yield return new ViewKey(EN, K("Cmd+A") + " · Esc · Delete", "Select all · clear the selection · delete");
            yield return new ViewKey(EN, "R", "Ramp or step the line after the selected points");
            yield return new ViewKey(EN, K("Cmd+C") + " · " + K("Cmd+X") + " · " + K("Cmd+V"), "Copy, cut, paste points");
            yield return new ViewKey(EN, cmd + " + wheel · Shift + wheel", "Zoom · scroll");
            yield return new ViewKey(EN, K("Cmd+Z"), "Undo a gesture (each is one step)");

            const string AW = "Audio";
            yield return new ViewKey(AW, "Hover a transient, then drag", "Make a marker and warp in one step");
            yield return new ViewKey(AW, "Click · Shift or " + cmd + " + click", "Select a marker · add it or take it out");
            yield return new ViewKey(AW, "Drag on the waveform", "Select a time range and its markers");
            yield return new ViewKey(AW, K("Cmd+A") + " · Esc · Delete", "Select all · clear the selection · delete");
            yield return new ViewKey(AW, "Drag a selected marker", "Move the selection (" + alt + ": off the grid)");
            yield return new ViewKey(AW, "Shift + drag a marker", "Move it along the audio, keeping its beat");
            yield return new ViewKey(AW, "Double-click the waveform", "Add a marker there");
            yield return new ViewKey(AW, "Right-click a selected range", "Auto-warp the range only");
            yield return new ViewKey(AW, K("Cmd+U"), "Quantize the selected markers");
            yield return new ViewKey(AW, K("Cmd+B") + " · " + K("Shift+Cmd+B"), "Set bar 1 here · a marker on every bar");
            yield return new ViewKey(AW, K("Cmd+T") + " · " + K("Cmd+L"), "Markers at the transients · warp as a loop");
            yield return new ViewKey(AW, "Wheel · pinch", "Zoom around the pointer");

            const string N = "Song Notes";
            yield return new ViewKey(N, K("Cmd+B") + " " + K("Cmd+I") + " " + K("Cmd+K"), "Bold, italic, link");

            const string W = "Machine Windows";
            yield return new ViewKey(W, K("Cmd+K"), "Show or hide the keyboard under the window");
            yield return new ViewKey(W, K("Left") + " / " + K("Right"), "Move the keyboard an octave down or up");
        }

        /// <summary>The Clip editor's own keys (its help panel's, from the editor's view), or a pointer to them.</summary>
        public static IEnumerable<ViewKey> ClipKeys(IEnumerable<string[]> editorRows, bool? onMac = null)
        {
            bool mac = onMac ?? KeyText.IsMac;
            const string P = "Clip";
            var rows = editorRows?.ToList();
            if (rows == null || rows.Count == 0)
            {
                yield return new ViewKey(P, "F1", "the editor's keys, in its help panel");
                yield break;
            }
            foreach (var r in rows)
                yield return new ViewKey(P, mac ? r[0].Replace("Ctrl+", "⌘").Replace("Shift+", "⇧").Replace("Alt+", "⌥") : r[0], r[1]);
        }
    }
}
