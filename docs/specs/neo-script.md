# Neo Script

| | |
|---|---|
| Status | **Parked on 2026-11-30: out of scope, perhaps later** (the project owner's call). Issue #206. |
| Decided | 2026-11-30: our own small language written in YAML (option A), compiled off the audio thread to code that never allocates, run in time on the audio thread, sandboxed by design. |
| Code on this branch | Work in progress from the first build (SCR1), stopped before review and CI: the YAML subset parser (`ScriptYaml.cs`), compiler (`ScriptCompiler.cs`), program and VM (`ScriptProgram.cs`, `ScriptVm.cs`), engine, targets, agent API, the machine, 8 presets and first tests. Not reviewed, not CI-tested, not built against main after 2026-11-30. |
| Not done | The editor, the gates of section 4 beyond the first tests, the guide, catalogue and doc rows, the gallery shots, the listening pack. |

This file is the contract a later build follows. It is the brief the build started from, kept as written.

## 1. What
The owner's decision (2026-11-30): **our own small language, written in YAML**, compiled to code that never allocates and runs in time on the audio thread, sandboxed by design. Neo Script is a note machine (notes in and notes out, as Neo Arp and Neo Chord: a note insert or free note wires) that also drives up to 8 parameters of any machine (as Neo Random does, smoothed, with the target picker and the stored range FU3 added). The agent can write its scripts. Patterns to follow: **Neo Arp** (note machine, timing), **Neo Random** (targets), **Neo Patch** (text kept in the state and in presets, compile off the audio thread and swap at a boundary, its agent API).

## 2. The language
- **YAML, a strict documented subset, parsed by our own code** (no library): block mappings and sequences, flow `[ ]` and `{ }`, plain and quoted scalars, `#` comments. Anchors, aliases, tags, block scalars and several documents are refused with a clear message. Every error has a line, a column and a plain-English message.
- **Top-level keys:** `grid` (step length, 1/1 to 1/64, with t for triplets; default 1/16), `seed`, `vars` (named numbers and fixed-length lists with their start values), `targets` (up to 8 names; each is bound to a parameter in the editor or by the agent, with optional `smooth` in ms), and the handlers `on_start`, `on_step`, `on_bar`, `on_note` (a note arrives: `in.pitch`, `in.vel`; `pass: true` lets it through).
- **Actions** (a handler is a list of them): `note: {pitch, vel, len, delay}`, `chord: {root, shape, vel, len}`, `set: {target: value}`, `let: {var: value}`, `if:` with `then:` and `else:`, `every: n` (steps), `chance: p`, `repeat: n` with `do:` (bounded).
- **Expressions** in the values: numbers, note names (C3, F#2), `+ - * / %`, comparisons, `and or not`, lists `[0, 3, 7]` with `list[i]` (wraps), and built-ins: `rand(a, b)`, `irand(a, b)`, `chance(p)`, `choose(list)`, `scale(root, mode, degree)`, `euclid(hits, steps, rotate)`, `sin`, `tri`, `saw` of a phase, `clamp`, `abs`, `min`, `max`; the read-only `step`, `bar`, `beat`, `tempo`, and the eight macro knobs `a` to `h` (0 to 1).
- **Semantics:** deterministic: the random functions use a PRNG seeded by `seed`, so a song renders the same every time and on every platform. Variables keep their values between steps; Reset (and transport start, an option) restores the start values.
- **Run:** the YAML is parsed and compiled **off the audio thread** into a flat instruction array with all variables, lists and note buffers allocated at compile time. The audio thread runs a handler at the exact sample of its step. Each event has an instruction budget (10,000); a script that exceeds it is stopped for that event, the editor says so, audio carries on. A script that fails to compile leaves the last good one running. A new script takes over at the next step or the next bar (`Swap at`), and notes already sounding end normally (no stuck notes).
- **Sandbox:** no files, no network, no host calls; the only outputs are its notes and its 8 targets; bounded loops; no recursion; fixed memory.

## 3. The machine
- **Parameters:** `Run` (on/off), `Swap at` (Step, Bar), `Reset on start` (on/off), the eight macro knobs `A` to `H` (0 to 100 %, MIDI-mappable for playing live). Versioned state, version 0; the script text and the target bindings live in the state.
- **Editor**, house style: a code panel (monospace, YAML colouring, line numbers, the error line marked, typing with the usual editing keys, undo), a status line (Running, Error at line N with the message, Over budget in on_step), the step and bar, the eight macro knobs, the targets with the target picker, Run, Swap at, Reset, and the preset menu.
- **Agent:** read the script, set it (the reply carries the compile errors with line and column, or "running"), bind targets, list the built-ins. The guide teaches the language with short examples, within its token budget; add an agent-eval task if the self-test asks.
- **8 presets**, example scripts that sound clearly different at first listen, generic names, for example: Four on the Floor with Ghost Hats, Euclidean Percussion, Generative Minor Melody, Acid Line, Offbeat Chord Stabs, Arpeggio from Held Notes (on_note), Filter Sweep Every Four Bars (a target), Random Walk Bass.

## 4. Gates (a unit test each)
- **Parser:** every construct of the subset parses; each refused construct gives its line and column; 10,000 random mutations of the presets: no crash, no hang, compile time under 50 ms each.
- **Timing:** each note starts at the exact sample of its step at 3 tempos and across a tempo change; `delay` lands exactly.
- **Determinism:** the same song renders bit-identical twice, and identical on Linux and Mac CI (compare a hash of the note events).
- **Budget:** a script that loops 10^9 times is cut at the budget, the audio goes on, the editor shows the message, 0 bytes allocated.
- **Live swap:** a script replaced while playing takes over at the next step (and at the next bar with Swap at Bar), no stuck notes, no timing jump. A broken script leaves the old one running.
- **Targets:** values reach their parameters smoothed (no zipper noise above -60 dB) and inside the stored range.
- **Notes in:** on_note sees every note; pass works.
- **Agent:** a bad script returns its error position; a good one runs.
- **Audio thread:** 0 bytes per block over 2000 blocks with a busy script; CPU of each preset.
- **The rest of §4:** catalogue 0 problems, generators `--check`, guide and guide tests, state layouts, rows in machines.md and FORK.md, docs/specs/neo-script.md, Mac gallery shots (dark and light: a preset running, and one with an error) that you read.
