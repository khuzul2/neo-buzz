## How it sounds

A guitar or bass amp for a DI signal: noise gate, preamp, tone stack, power stage, cabinet and a tuner in one machine. Input is mono (the `Input` choice takes Left, Right or both summed) and the amp, cabinet and both outputs carry the same signal. Eight voicings (`Voicing`) set how many gain stages (1-4) the sound goes through and how they are shaped; the Bass-Mid-Treble knobs are a passive tone stack worked out from its resistors and capacitors, so the knobs interact like the real thing and the stack always costs some level (made up inside). Oversampling (`Quality` 2x, 4x, 8x) keeps the distortion of high notes free of aliasing. Changing `Voicing`, `Quality`, `Cabinet`, a section switch, a mic or a wave while the song plays crossfades over 30 ms: no click.

One engine, a switch per section; any of the eight mixes works and each switch changes one part of the amp, so you can hear what it does. A new amp is Shaped + Simple + Designed; each factory preset names its sections (see below).
- `Preamp`: Shaped (designed gain stages) or Tube (each triode stage solved as a circuit, sample by sample: it blocks and recovers on a hard hit and cleans up as the guitar's volume drops). Tube has its own controls, set to the voicing's own values when you pick the voicing: `Stages` (1-4), `Triode` (High gain, Medium, Low), `Bias` (colder is rounder, more even harmonics), `Supply` (more is cleaner for longer), `Cathode bypass` (Off, Partial, Full), `Coupling` (the low cut between stages, 5-700 Hz; also how long a stage blocks), `Stage high cut` (3-40 kHz, the first stage's band limit as shown) and `Bright` (a capacitor that lifts the highs at low `Gain`).
- `Power amp`: Simple (a curve with a sag follower, `Presence` and `Resonance` as shelves) or Push-pull (phase inverter, output transformer, feedback that `Presence` and `Resonance` act inside, the speaker's own impedance as its load, and a supply that sags with `Sag`).
- `Cabinet model`: Designed (the six cabinets as before) or Physical: the speaker from its physics, with `Speaker size` (8-15 in), `Speakers` (1, 2, 4, 8), `Speaker back` (Closed, Open), `Box resonance` and `Box damping`, `Breakup` (cone breakup, 0–200%) and `Breakup tone` (+-1 octave), picked up by `Mics` 1 or 2 with `Mic type` (Dynamic, Condenser, Ribbon, Condenser omni: no proximity bass), `Mic distance` (1-100 cm; close is bassy), `Mic angle` (0-90 degrees; darker) and, for the second mic, its own settings, `Mic blend` and `Mic 2 align` (Off keeps the real time difference, which makes a comb filter; On removes it). Picking a cabinet sets the speaker controls to its own values.
- Songs and presets of earlier versions load unchanged: Engine Classic as Shaped + Simple + Designed, Engine Circuit as Tube + Push-pull + Physical. The `Engine` parameter is only kept for that.

| Voicing | Character | Use it for |
|---|---|---|
| Clean, Bright clean | open, glassy; the bright one sparkles at low Gain | chords, arpeggios, jazz |
| Crunch | breaks up when played hard | rhythm, blues |
| Classic rock | full, rough, medium gain | power chords, riffs |
| Lead | smooth, long sustain, singing | solos |
| High gain | tight, heavy | palm-muted rhythm |
| Bass clean, Bass drive | round and deep; growl with grit | bass guitar |

## Use it for

- A DI guitar or bass into a played-through-an-amp sound; `Cabinet` Off for the raw amp into a cabinet or impulse response of your own; the tuner to tune a track.

## Key controls

| Parameter | Value | Why |
|---|---|---|
| Voicing | Classic rock | pick by gain; the knobs then fine-tune; on Circuit no Mid in Clean, Bright clean and Bass clean (two-knob stacks) |
| Gain | 20 dB | how hard the later stages are driven: 0-40 dB |
| Preamp | Shaped | Tube for the circuit stages and their controls |
| Power amp | Simple | Push-pull for the transformer, feedback and the speaker's load |
| Cabinet | Closed 4x12 | six made by code; Wave uses the song's wave in slot `Wave` as the cabinet (`Wave 2` and `Wave blend` mix in a second wave) |
| Cabinet model | Designed | Physical for the speaker and microphone controls |
| Master | 60% | how hard the power stage is driven; its level is made up |
| Tuner | Off | On mutes the output and reads the note and cents (the editor shows them) |

`Bass`, `Mid` and `Treble` (the tone stack's knobs, 50% each), `Sag` (power-supply droop, a slow compression that makes chords bloom), `Presence` and `Resonance` (the highs and lows of the power stage), `Mic position` (0 the center of the cone, bright; 100% the edge, dark), `Gate` (about -60 dB for high gain: it opens at the level and closes 6 dB lower; the lowest setting is off) and `Trim` (the level into the amp; the editor's meter shows it) shape the rest.

`Amount` (default 100%) scales the drive: 0% is the bypass (bit for bit the input, delayed by the latency), 200% doubles the Gain in dB and `Master`. `Mix` blends the dry input in, delayed to match. `Output` sets the level in dB.

## Starting points

- Sections per preset: Warm Jazz, Edge of Breakup and Round Clean are all Classic (Shaped + Simple + Designed); Classic Rock is Tube + Simple + Physical; Tight Rhythm and Singing Sustain are Shaped + Push-pull + Designed; Glassy and Growl are all Circuit (Tube + Push-pull + Physical).
- "Clean — Glassy", "Clean — Warm Jazz", "Crunch — Edge of Breakup", "Crunch — Classic Rock", "Lead — Singing Sustain", "High Gain — Tight Rhythm", "Bass — Round Clean", "Bass — Growl".

## Pitfalls

- A DI that is too hot overdrives the first stage: lower `Trim`, not `Gain`, when a clean tone breaks up too soon.
- The speaker and mic controls do nothing on `Cabinet model` Designed, with `Cabinet` Off or on Wave (a wave is a recording with its mic in it); the Tube controls do nothing on Shaped. Two mics 15 cm apart, unaligned, notch the sound near 1 kHz: that is the comb; use `Mic 2 align` On to avoid it.
- With `Cabinet` on Wave the song saves the wave, not the machine: the slot must hold a short impulse response (up to 250 ms is used). An empty slot plays the closed 4x12 and the editor says so.
- High `Gain` raises hiss: use `Gate` (about -60 dB) and a `Gate release` of 60-150 ms for tight rhythm.
- `Quality` 4× is the default. On a high note at full gain, aliasing sits about 77 dB down on the Shaped preamp but only 43 to 48 dB down on the Tube preamp; 8× brings the Tube preamp to 60 to 67 dB down, so use 8× for high-gain solos on it. 2× saves processing power and aliases more.
- Swapping one section keeps the loudness within about 1 LU of the amp it started from on typical material (median; worst case 3 LU); the two ends differ by what they are.
- The tuner mutes the sound: switch it off again before you play the part.
- The latency (what the host compensates) is the oversampler's, 62 samples, at every quality.

## Pairs well with

- Neo EQ after it for a final tilt; Neo Verb or Neo Space after it for a room; Neo Delay before the reverb; Neo Comp before it for a steadier DI.

## Checklist

- [ ] `param_set(machine="Amp", changes=[{"param": "Voicing", "value": "Crunch"}, {"param": "Gain", "value": 18}])`, then `render(probes=["Amp"])`: the render waits for the cabinet. To compare a section, change only `Preamp`, `Power amp` or `Cabinet model` and render again.
- [ ] `machine_readings(machine="Amp")` gives `rms_db` and `peak_db`: keep the peak under 0 dBFS with `Output`.
- [ ] With `Cabinet` Wave: `machine_describe(machine="Amp")` shows the `Wave` slot; it must hold a wave, or the closed 4x12 plays instead.
