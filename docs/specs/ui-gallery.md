# UI gallery — screenshots of both apps for UI/UX reviews

| | |
|---|---|
| Status | Built 2026-11-06 (branch `ui/screenshots`) |
| Scope | A complete, regenerable screenshot set of NeoBuzz Live's Mac app (the studio, `ReBuzz.Studio`, Avalonia) and its Windows app (`NeoBuzzLive.exe`, WPF) with one demo song, for reviews of the UI |

## 1. What it is

Two harnesses draw every view, menu, context menu, window and dialog that can be reached without a person, with the same demo song loaded, and write an index beside the pictures: what each shows, how a user gets there, the window's size and scale, notes on the capture.

| | Mac app (the studio) | Windows app (NeoBuzzLive.exe) |
|---|---|---|
| Harness | `ReBuzz.Studio.Tests/GalleryTests.cs` (the harness and the test methods) with the shots in `ReBuzz.Studio.Tests/Gallery/` (section 7), NUnit category `Gallery`, `[Explicit]` | `NeoBuzzLive.exe --ui-shots <folder>` (`ReBuzz/AppViews/MainWindow.UiShots.cs`), run by `ReBuzzTests/UiGalleryTests.cs` |
| Where it runs | Anywhere the studio's headless tests run (Linux, macOS), on demand | Every package run (Windows), as the other WPF screenshots |
| Drawn | Avalonia.Headless with Skia, 1440×900 points at scale 2 (2880×1800 px, a Retina Mac) | The real app, started as people start it; the window's client area by RenderTargetBitmap, 1440×900, 96 dpi |
| Output | `mac-NNN-*.png`, `index-mac.md` | `win-NNN-*.png`, `index-windows.md`, on the `ci-artifacts` branch |
| Normal CI cost | None: explicit tests run only when a filter names them | About a minute of the package run's tests |

The demo song is one builder for both, `ReBuzz.Studio.Tests/GallerySong.cs`, engine APIs only: *Night Drive*, 124 BPM. Neo Drums, Neo Poly (Bass), Neo FM6 (Lead) and Neo Wave (Pad) through Neo Drive, Neo Comp (Drum Bus), Neo Delay, Neo Verb (a send and a Session return), Neo EQ and Neo Limiter to the Master. Nine patterns with notes, most moved onto the Pattern View's MIDI note lanes (Lead's Hook stays in its clip, for the piano roll); a 16-bar arrangement; five Session scenes (Intro, Verse, Drop at 128 BPM, Break, Fill) with clip, track and scene colours (none of them Red or Orange, the colours kept for record and override state); song notes in Markdown. The galleries save it as `Night Drive.nbl`, so the title shows a named song.

## 2. Regenerating

**Mac app** (any Linux or macOS machine with the .NET 10 SDK; nothing else):

```
dotnet test ReBuzz.Studio.Tests -c Release --filter TestCategory=Gallery
```

The pictures and `index-mac.md` go to `$GALLERY_DIR` if set, else `ReBuzz.Studio.Tests/bin/Release/net10.0/screenshots/gallery/`. It takes about 12 minutes on two cores. Each section is its own test (Views, Menus, ContextMenus, WindowsAndDialogs, MachineWindows, SongsAndStates); a shot that fails is listed under *Not captured* in the index and the test fails at its end, after taking the rest. On a Mac the same command draws with macOS's fonts and ⌘ in the shortcuts.

**The studio on Windows** draws the same gallery in the package workflow's `studio-windows` job (section 3). The step *Publish screenshots* force-pushes the pictures and indexes to the `ci-artifacts` branch:

```
git fetch origin ci-artifacts && git show origin/ci-artifacts:README.md     # names the run that wrote it
git archive origin/ci-artifacts | tar -x -C <folder>
```

Every package run of every branch overwrites `ci-artifacts`: fetch it as soon as the run ends and check that its README names the run.

## 3. What each harness does, and its limits

**Mac (headless).**
- The main window is drawn as macOS has it: no in-window menu. The menu shots (1xx) draw the Mac menu model (`MainWindow.MenuModel(mac: true)` and the app menu, `AppMenuModel`) as an in-window Avalonia menu, because headless can't draw the macOS menu bar (the app menu is the studio's whole: About, Preferences…, Services, Hide, Hide Others, Show All, Quit). The real menu bar is in Fork Mac's `gallery` job (`tools/ui-gallery-mac.sh`): each menu, Preferences as it opens and a second later, and the menus while Preferences is the key window (`mac-real-*`; the app's log beside them says when Preferences was made, drawn and filled). macOS shows Preferences… as "Settings…" on macOS 13 and later. The Session View's real shot (mac-real-210) goes through the View menu (Command+2 if System Events cannot click it), as Ctrl+Tab sent by System Events left the Machines View showing.
- Dialogs are windows of their own: each is drawn over the main window, centred, with a shadow (the harness's composite), from inside its modal frame where it has one (`DialogOnOpen`).
- No window frame or title bar; text is in the headless platform's fonts, greyscale-antialiased; shortcuts that the code spells by platform (`OperatingSystem.IsMacOS()`) show Ctrl off a Mac.
- No audio device: the engine is run offline (a WorkManager filling buffers) for the playing and recording states; the Audio page's device lists are injected.
- Tooltips are off in the headless tests (HeadlessInput), except where a shot turns them on.
- Machine windows (8xx and 9xx) are kept inside the work area of the Mac drawn, 1440 × 875 pt (its screen less the menu bar), as the app keeps them inside a real screen's (`MachineWindowFit`, a fixed size): an editor taller than that scrolls. The headless platform's own screen is 1920 × 1280 and it cuts windows off at 1080 pt.

**The studio on Windows (ux-overhaul.md P6c).** The package workflow's `studio-windows` job runs the Mac harness's headless gallery on the Windows runner after the studio's tests, dark and light, with `GALLERY_PREFIX=win` (files `win-NNN-*.png` in `dark/` and `light/`, `index-win.md`), and force-pushes it to the branch `ci-artifacts-studio-windows`. Same limits as the Mac's headless run (no title bar, no audio device, native machines as placeholders), with Windows' fonts and the Windows engine. A real-window run of the published exe is not built. Note that the `win-` names of `ci-artifacts` are the WPF app's (now NeoBuzz Live Classic, `Classic\\NeoBuzzLiveClassic.exe --ui-shots`).

**Windows (NeoBuzzLive.exe).**
- The app starts normally (`--ui-shots` changes only: no autosave recovery question, no update check, message boxes go to stderr instead of waiting for a click), builds the demo song, draws, writes `index-windows.md` and `done.txt`, and kills itself.
- The window's client area is drawn (no Windows title bar). Popups (menus, context menus) are drawn over it at the place Windows gave them (`PopupsOver`); a window on another UI thread (the debug console) is drawn on its thread, without popups.
- Windows limits a window to its screen's size; the runner's screen may be smaller than 1440×900, so the gallery lets the window be larger (WM_GETMINMAXINFO). A popup near a small screen's edge is moved by Windows, as it would be for a user with that screen.
- The runner has no audio device: the playing state is run offline, as on the Mac.

**The machine keyboard** (docs/specs/studio-mvp.md §3.12) is in both: under every Neo synth's editor and the parameter windows of machines that play notes (mac-8xx, mac-9xx, mac-450), playing, with a key held by the pointer and a chord lit from MIDI (mac-470), and hidden (mac-471).

**The Device panel** (ux-overhaul.md, PP1: the parameter panel) is in the Mac gallery: mac-454 (docked, one row of cards scrolling sideways) and mac-455 (floating, wrapping) for Neo Filter, Neo Poly, Neo Drums and Dye Essence, mac-456 (List mode), mac-457 (the Inspector's macros and pinned parameters), mac-453 (a knob's right-click menu). PP2 redrew them and added mac-458 (the menu with Automate, Modulate, Lock, Hide) and mac-459 (Edit features: lock marks, hidden parameters shown dimmed, the Morph flyout). Dark and light are two runs of the harness (`GALLERY_THEME=light`). The old parameter window's shot (mac-450) shows the same panel floating.

**Old songs** (CB1): opening a `.bmx`, `.bmw` or `.bmxml` is refused in one plain message, drawn in mac-349 (`349-error-old-format`) beside mac-338 (a file that isn't a song). The old formats' other shots (500 to 502, 600) were dropped with them.

## 4. What it found, fixed

The first gallery's capture (2026-11-06) found these, each fixed on `fix/ui-gallery-bugs` with a regression test: WPF View ▸ Settings… threw on the Agent page's free-text Port (a text box now; win-43x); the real Mac's app menu was Avalonia's "About Avalonia", the app's About and Preferences never reached the menu bar, a key Preferences window left the app menu alone in it, and Preferences was blank 2 s after ⌘, (the app menu set before Avalonia's exporter starts, every window given the menus, Preferences drawn before it lists the devices; mac-real-100, -200…-204); WPF's Hard Disk Recorder threw with no audio device (it says there's nothing to record; win-701); switching the WPF theme with a song open threw in the Machine View (wires of machines it doesn't show are left out; win-30x, switched with the demo song open); notes moved onto a pattern's note lanes before it was shown appeared only after the song was opened again (both apps; the galleries no longer open it again); the Mac Beats box cut "32" to "3:" and Pattern Properties' column list was empty (mac-053, mac-056). The UX review that followed added: the View menu's key equivalents, Hide Others on ⌥⌘H, "Quit NeoBuzz Live", Minimize on ⌘M (mute on M in the Machine View on a Mac); the main window kept within the screen in both apps; dangerous questions naming their actions with the safe answer on Return and Escape (mac-321, -332, -337); Preferences pages that scroll.

## 5. Changing it

Add a shot where its section is, with the next free number in its hundred (the numbers order the gallery: 0xx views and states, 1xx menus, 2xx context menus, 3xx windows and dialogs (Mac) or themes (Windows), 4xx machine windows (Mac) or Preferences and Settings (Windows), 5xx songs and states (Mac) or About and dialogs (Windows), 6xx parameter windows (Windows), 7xx tool windows, 8xx machine editors (Mac, section 6), 9xx the editors of every Neo machine (Mac)). Each shot gives what it shows and how a user reaches it; the index is written from them. Content the shots need belongs in `GallerySong.cs`, so both apps keep showing the same song.

## 6. Machine editor numbers (UX1)

Before UX1 the editor shots of the machines were numbered by whoever added them, and ten numbers (650, 651, 655, 660 to 667, 670 to 672) were used by two or three shots, the sync editors (590 to 593) shared theirs with the takes, and the files said "mac-662" for five different editors. Every machine editor shot is now in one block, **800 to 884**, grouped by machine (alphabetical), one number each; the editors the harness opens for every Neo machine by a double click are **900 and up** (before: 400 and up, in the Device panel's range). A new editor shot takes the next free number in the 8xx block (the machine's group may then be out of order; the order is the number, the machine is in the name). The old-to-new map:

| Old number | New number | Shot |
|---|---|---|
| 680 | 800 | dye-lfo-sync |
| 681 | 801 | dye-lfo-free |
| 682 | 802 | dye-arp-sync |
| 683 | 803 | dye-arp-free |
| 665 | 804 | neo-amp-editor |
| 666 | 805 | neo-amp-tuner |
| 667 | 806 | neo-amp-missing-wave |
| 654 | 807 | neo-arp-editor |
| 645 | 808 | neo-chip-editor |
| 646 | 809 | neo-chip-hardware |
| 676 | 810 | neo-chip-sync |
| 660 | 811 | neo-chop-editor |
| 661 | 812 | neo-chop-gate |
| 672 | 813 | neo-chop-tape-sync |
| 673 | 814 | neo-chop-gate-sync |
| 674 | 815 | neo-chop-gate-free |
| 675 | 816 | neo-chop-pan-free |
| 660 | 817 | neo-chord-editor |
| 650 | 818 | editor-neo-comp-amount-mix |
| 740 | 819 | neo-delay-taps-none |
| 741 | 820 | neo-delay-taps-3 |
| 742 | 821 | neo-delay-taps-8 |
| 743 | 822 | neo-delay-main |
| 655 | 823 | editor-neo-drive-ten-modes |
| 492 | 824 | editor-neo-drums-snare |
| 661 | 825 | neo-envelope-editor |
| 651 | 826 | editor-neo-eq-amount-mix |
| 493 | 827 | modulation-ring-and-drop-targets |
| 493b | 828 | editor-neo-filter-vowel |
| 493c | 829 | editor-neo-filter-vowel-dimmed |
| 491 | 830 | editor-neo-fm6-operator-4 |
| 592 | 831 | neo-fm6-sync |
| 663 | 832 | neo-follow-editor |
| 662 | 833 | neo-grain-editor |
| 669 | 834 | neo-grain-live-editor |
| 664 | 835 | neo-groove-editor |
| 657 | 836 | neo-harmony-editor |
| 590 | 837 | neo-keys-sync |
| 662 | 838 | neo-keys-editor |
| 640 | 839 | neo-lofi-editor |
| 641 | 840 | neo-lofi-amount |
| 663 | 841 | neo-looper-editor |
| 591 | 842 | neo-mallet-sync |
| 660 | 843 | neo-mallet-editor |
| 668 | 844 | neo-mallet-resonator-editor |
| 656 | 845 | neo-mutate-editor |
| 662 | 846 | neo-notes-editor |
| 650 | 847 | neo-organ-editor |
| 480 | 848 | neo-patch-empty |
| 481 | 849 | neo-patch-twenty-nodes |
| 482 | 850 | neo-patch-selected-node |
| 483 | 851 | neo-patch-node-menu |
| 484 | 852 | neo-patch-refused-loop |
| 595 | 853 | neo-patch-sync-delay |
| 596 | 854 | neo-patch-sync-lfo |
| 490 | 855 | editor-neo-poly-modulation |
| 496 | 856 | editor-neo-poly-acid-view |
| 497 | 857 | editor-neo-poly-acid-synth-page |
| 662 | 858 | neo-prism-editor |
| 663 | 859 | neo-prism-scramble |
| 677 | 860 | neo-prism-delay-sync |
| 678 | 861 | neo-prism-delay-free |
| 679 | 862 | neo-prism-scramble-sync |
| 655 | 863 | neo-pulse-editor |
| 651 | 864 | neo-random-editor |
| 670 | 865 | neo-shift-pitch |
| 671 | 866 | neo-shift-frequency |
| 672 | 867 | neo-shift-ring |
| 594 | 868 | neo-space-sync |
| 662 | 869 | neo-space-editor |
| 663 | 870 | neo-space-reverse |
| 664 | 871 | neo-space-missing-wave |
| 665 | 872 | neo-split-bands |
| 666 | 873 | neo-split-transient |
| 667 | 874 | neo-split-midside |
| 670 | 875 | neo-step-sync |
| 671 | 876 | neo-step-free |
| 580 | 877 | neo-tune-live |
| 581 | 878 | neo-tune-custom-scale |
| 653 | 879 | editor-neo-utility-amount-mix |
| 593 | 880 | neo-verb-sync |
| 652 | 881 | editor-neo-verb-amount-mix |
| 665 | 882 | neo-vocoder-editor |
| 666 | 883 | neo-vocoder-choir |
| 667 | 884 | neo-vocoder-sidechain |

**Numbers used twice, repaired by UX51.** Four pairs had grown since the map above: Neo FM6 and the Neo Filter state shots (830 and 831), the top-bar shots and the narrow-window shots (620 and 621), and the AutoEditors run against the fixed shots of the 970s (the run had 74 machines, so Neo Tune and Neo Harmony, its last two, were 972 and 973, the numbers of the Scope and Sampler editors). The Neo FM6 shots keep 830 and 831 and the Neo Filter shots are now **673** (`editor-neo-filter-state-variable`) and **674** (`editor-neo-filter-peak`); the narrow-window shots keep 620 and 621 and the top-bar shots are now **627** (`top-bar-1024`) and **628** (`top-bar-1280`); the five machines with a fixed shot (`HasFixedShot` in `Editors.cs`) are no longer in the AutoEditors run. The run (900 plus the machine's place in its list) **now ends at 968**, and **972 and up are taken** (972 to 993 by `Editors/Coverage.cs`, 994 to 999 by the Neo Amp shots); 969 to 971 stay free for the next three Neo machines, and a fourth needs the fixed shots moved first. 8xx has no free number left, so a new editor shot takes a free number of the 6xx block (629, 638 and 639, 644 to 649, and so on) until the blocks are laid out again. Before adding a number, search `ReBuzz.Studio.Tests/Gallery/**` for its three digits.

The shots' names are otherwise unchanged. Other numbers that several shots share (029, 035, 036, 040, 044, 046, 049, 054, 067, 207, and the Preferences and Device panel families 304, 320, 321, 454, 455) are families of one screen in its states or an old collision of different screens; they are not editors and are not renumbered here.

## 7. Where the shots are (UX1)

`GalleryTests` is a partial class. `GalleryTests.cs` holds the harness (`Shot`, `DialogShot`, `Try`, the index, `Open`, `NewSong`, the helpers) and the test methods (`Views`, `Menus`, `ContextMenus`, `WindowsAndDialogs`, `MachineWindows`, `SongsAndStates`, the audio and input ones), which open the window, load the demo song and call the shot groups in their order. The shots are in `ReBuzz.Studio.Tests/Gallery/`, one file for each part of the app: `Views.Start`, `Views.Machines`, `Views.Session`, `Views.Arrangement`, `Views.Tracker`, `Views.Roll`, `Views.Audio`, `Views.Device`, `Views.Mixer`, `Views.Inspector`, `Views.Shell`, `Views.Midi`; `Menus`; `ContextMenus.Session`, `.Arrangement`, `.Machines`, `.Device`, `.Tracker`; `Preferences`, `Dialogs`, `Tools`, `States`; and `Editors/<Machine>.cs` for the machine editors (`Editors/Editors.cs` has the helpers they share, `Editors/Sync.cs` and `Editors/FxAmountMix.cs` the shots made by one helper for several machines). A new shot goes into the file of its part, as a call in a group the test method already runs, or in a new group that the test method calls where the shot belongs in the order. What the shots share between groups (the window, the demo song, the machines a shot made) are static fields of the harness, set by the test method. Grouping the shots into files changed no picture.

## 8. The checks every shot goes through (UX1)

`Shot()` and `DialogShot()` run two checks on the window and the frame they have just drawn (`Gallery/Checks.cs`), and the index has a **Checks** column with the result for each shot:

| Check | A violation is | Why |
|---|---|---|
| Trimmed text | a Button (a ToggleButton too) or a ComboBox whose text block is narrower than its text, or sticks out of the control: the text is cut off or replaced by "…" | ux-overhaul.md §3.2: two lines, not "…" (audit PA-3) |
| The default accent | a pixel of exactly `#0078D7` in the frame, the colour Fluent gives a control that was never given the house style (audit PA-1) | one accent, from the tokens |

Both are **hard failures** (UX51 deleted the baselines they were ratcheted against). A violation is listed in the index and makes the test method fail at its end; the list names the shot, the theme's prefix and the control. The checks are drawn with the Mac gallery's fonts (macOS), so they fail only when the gallery runs on a Mac with the default `mac` naming; anywhere else they only report. A task's gate is that no violation is left in the screens it changes. `GalleryChecksTests` shows that the checks find a cramped button, a narrow combo box and the accent pixel, and leave fitting controls and other blues alone.
