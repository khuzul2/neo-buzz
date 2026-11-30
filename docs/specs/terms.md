# Terms and style: how NeoBuzz Live words things

| | |
|---|---|
| Status | Written 2026-11-30 (UX5, #243). The rules bind every string a person reads in the studio: menus, labels, hints, dialogs, Preferences, error text, machine editors, presets |
| Decision (binding) | The owner's decisions D1, D2, D3, D4 and D5 of 2026-11-30 (section 1) |
| Checked by | `WordingTests` (section 9): a ratchet that scans the string literals of the studio, the clip editor, the editor kit, every `Params.def` and every `Presets.txt` |
| Related | ux-overhaul.md (the phases; section 3.2 holds the type and the spacing), machines.md (the label rule, section 4), ui-gallery.md (the shots the rules are read against), AGENTS.md section 3 (the product rules) |

The UI audit (AUD1, finding PA-7) found the same feature under three names, "Colour" beside "Color", "-7.2dB" beside "−6.0 dB", "Track 0" beside "Scene 1" and sentence case in one menu beside Title Case in the rest. This page is the one answer to each; the test keeps it that way.

## 1. The owner's decisions

| | Decision |
|---|---|
| D1 | **American spelling** in all UI text: Color, Quantize, Normalize, Maximize, Center, License, Canceled. |
| D2 | **No space before %**: "100%", "0–200%". **A no-break space (U+00A0) before every other unit**: "−6.0 dB", "440 Hz", "12 st", "250 ms". |
| D3 | **Product names are allowed as test material in the gallery's controller fixtures** (tests only, never in UI text). |
| D4 | **No third-party names anywhere in the UI**, Preferences ▸ Sync, Stems and Agent included. They may appear only as credits in a deliberately low-key About section, and in licence files. The UI changes themselves belong to UX25. |
| D5 | **Mix and Amount are not required on machines that pass audio unchanged or only route** (Neo Follow, Neo Audio to MIDI, Neo Voice to MIDI, Neo Audio, Neo Split, and the meters and analysers). Neo Plug FX gets a host-side Mix and no Amount. |

## 2. Capitalization

- **Menus, menu items, buttons, dialog titles, tab names, page names, section titles and labels are Title Case**: "Clip Settings", "Remove Track", "Select All". Small words stay lower case inside a title (a, an, and, as, at, by, for, in, of, on, or, the, to, with), never at its start: "Send to Return", "Export as WAV".
- **Hints, help lines, status text and error text are sentences**: a capital at the start, a full stop at the end of a whole sentence, none on a fragment.
- A unit or a standard keeps its own case: dB, Hz, kHz, ms, st, BPM, LUFS, MIDI, WAV, OK.
- **"OK"**, never "Ok". A dialog's two buttons are "OK" and "Cancel", or a verb and "Cancel" ("Delete", "Replace"); a verb is better than OK when the dialog says what will happen.

## 3. Spelling

American English everywhere in the UI (D1). The words the audit found, and a few more that slip in:

| Write | Not |
|---|---|
| Color | Colour |
| Quantize | Quantise |
| Normalize | Normalise |
| Maximize, Minimize | Maximise, Minimise |
| Center | Centre |
| Optimize, Synchronize, Initialize, Customize, Organize, Analyze | the -ise forms |
| Behavior, Favorite, Neighbor | Behaviour, Favourite, Neighbour |
| License (noun and verb) | Licence |
| Canceled, Labeled, Modeling | Cancelled, Labelled, Modelling |
| Gray | Grey |

The docs and the code comments keep whatever spelling they have; the rule is for what a person reads in the app.

## 4. Numbers and units (D2)

- **Minus is U+2212 ("−")**, never the hyphen: "−6.0 dB", "−12 st". A hyphen is for ranges of words and compounds only.
- **A no-break space before every unit except %**: "440 Hz", "−6.0 dB", "250 ms", "12 st", "−14 LUFS", "−1.0 dBFS", "120 BPM", "48 kHz". A plain space lets a value wrap away from its unit, and "−7.2dB" glues them in a way that reads as one word. The formatter writes the no-break space in every value it shows; a string written by hand in source may use a plain or a no-break space before a unit, and the test flags only a missing space ("12dB").
- **No space before % or °**: "100%", "0.0%", "CPU 7%", "Amount 0–200%", "90°".
- **An en dash for a range**, with no spaces: "0–200%", "20 Hz–20 kHz", "1–8". The plus sign is written for a signed value that can be both: "+3.0 dB".
- **One formatter** writes a value with its unit (UX10); nothing formats a unit by hand.
- **Counts start at 1**: "Track 1", "Voice 1", "Scene 1", "Clip 1", "1. Answer", "Tap 1". A zero is written only where the thing really starts at zero: a time (0:00), an offset or a parameter that is off.
- **Bars, beats and ticks** read "9.1.1", the bar first; a length is "4 bars" or "1/4".

## 5. Punctuation

- **"…" (U+2026) ends an item that opens a dialog or asks for more**: "Save As…", "Preferences…", "Rename Machine…". An item that acts at once has none ("Save", "Duplicate"). Never three dots.
- **"▸" (U+25B8) joins a path to a setting**: "Preferences ▸ Audio", "Browser ▸ Instruments". Used in text only; a submenu's arrow is the platform's.
- **The em dash separates a preset's group from its name**: "Mix — Dotted Eighth Throw". No other use in UI text.

## 6. The glossary

One word for each thing. The left column is the word; the right is what it replaces.

| Word | Means | Never |
|---|---|---|
| **Clip** | A block of notes, audio or automation: one in the Session View, one placed in the Arrangement | Pattern, Sequence (as a thing you edit) |
| **Arrangement** | The timeline of clips | Sequence, Sequence editor, Sequence tab, Song view |
| **Session View** | The clip grid | Launcher, Live view |
| **instrument** | A machine that makes sound from notes | Generator, synth (unless it is one) |
| **MIDI Map** | The table that binds a controller to a control; "MIDI Map" is also the mode that edits it | MIDI learn, MIDI Map Mode, Bind to MIDI Controller |
| **Deselect All** | Clears the selection | Select None, Unselect All, Clear Selection |
| **Preferences ▸ Page** | A page of Preferences, written with the arrow and titled as its sidebar entry reads | a page title that differs from its sidebar name |
| **Mix** | The dry and wet balance of an effect | Wet, Blend |
| **Amount** | The strength of an effect, 0–200% (100% = the settings as they are) | Intensity |

The words in this table are the ones the app uses; where the code still says "pattern" for a clip, `tools/clip-rename.py` is the check.

## 7. Names: no products, no brands, no artists

AGENTS.md section 3 bans trademarked names in UI text, machine names, preset names, guides and docs. In detail:

- **Name a sound by what it is**: "Electric Piano", "Tape Delay", "Rotary Speaker", not what it was called by a maker or a player.
- **Name a feature by what it does**: "Sync", "MIDI Clock", "the link helper", not the brand of the technology.
- **UI text names no third party at all (D4).** The Preferences pages (Sync, Stems, Agent), the stem and pitch model choices, the controller names in a message: described, not named. Credits live in one low-key About section, and the licences in the licence files.
- **Tests may use product names as material (D3)**: the gallery's controller fixtures, a MIDI port called as the hardware calls it. Never in a string a person reads.
- **Docs name no products, brands or artists** either. Published papers are cited by their authors and titles (that is a citation, not a product), the licence of a library by its text, and a format by its own name (MIDI, WAV, CLAP, VST3). The legacy Buzz machines the Neo machines succeed are called "the classic" machine of their kind, with no vendor. `banned-names.txt` (next to `WordingTests`) lists the names; a docs test fails on any of them.

## 8. Labels of machine editors

The rule is in machines.md section 4 (Labels): a label never repeats its panel, is Title Case, has no cryptic abbreviation, a title is at most three words, and a hint follows the hint style. It is checked here too, for what a string scan can see.

## 9. How it is checked

`ReBuzz.Studio.Tests/Ux/WordingTests.cs` scans:

- the string literals of `ReBuzz.Studio/**`, `ModernPatternEditor/Avalonia/**`, `Machines/NeoBuzz.Editor/**` and `Machines/NeoBuzz.Editor.Avalonia/**` (comments are not read);
- the quoted names, the descriptions (after `|`), the `summary`, `how` and `sound` lines of every `Machines/*/Params.def`;
- the preset and group names of every `Machines/*/Presets.txt`.

The banned forms, each one rule with its own name in the report:

| Rule | Banned | Write |
|---|---|---|
| `british` | the -our, -ise, -re and -lled spellings of section 3 | the American form |
| `ok-case` | "Ok" | "OK" |
| `ascii-minus` | a hyphen before a number: "-6.0 dB" | "−6.0 dB" |
| `unit-glued` | a number touching its unit: "-7.2dB", "250ms" | a space before the unit (any space in source text; the formatter writes the no-break one) |
| `percent-space` | a space before % or °: "100 %", "12 °" | "100%", "12°" |
| `ascii-ellipsis` | three dots | "…" |
| `term` | a word of the glossary's "Never" column that is exact: "MIDI learn", "MIDI Map Mode", "Bind to MIDI Controller", "Select None", "Sequence editor" | the glossary word |
| `banned-name` | a name in `banned-names.txt` | none: describe it |

It is a **ratchet**: `Ux/Baselines/wording.txt` holds the violations that exist (a count for each file and rule); the test fails when a file has more of a rule than its baseline says, and prints the new ones with their line. A task fixes the violations in its files, and the coordinator regenerates the baseline (`NEOBUZZ_WRITE_BASELINES=1`). UX51 deletes it, and every rule is then a hard failure.

An intended exception (a format string that really holds a hyphen, a test fixture) puts `wording-ok` in a comment on its line.

A second, hard test (`DocsNameNoProducts`) scans `docs/**` and `FORK.md` for the names of `banned-names.txt`; it has no baseline.
