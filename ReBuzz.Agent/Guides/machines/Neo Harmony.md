## How it sounds

Live vocal harmonies: a sung line goes in, the lead plus one to four harmony voices come out, in key. The shared real-time pitch tracker follows the voice; each harmony voice is the singer's own sound moved to its note by pitch-synchronous overlap-add, so it sounds like another singer, not a pitch-shifted copy. `Formant` Keep leaves the vowel colour where it was; Follow lets it ride the pitch (smaller voices above, larger below). Consonants and breaths fade the harmonies out in a few milliseconds and the lead always passes, so only the vowels are doubled.

- `Mode` Scale: each voice is an `interval` in steps of the `Key` and `Scale` from the sung note (+2 a third above, +4 a fifth, -2 a third below; +7 an octave in a seven-note scale; the pentatonics have five steps to the octave, Chromatic counts semitones), plus a whole-octave shift (`octave`, -2 to +2). Mode Chords: the voices take chord tones from the notes held on the note input (Neo Chord, a clip or a keyboard): `interval` +1 is the next chord tone above the sung note, +2 the one after, -1 the next below, 0 the nearest.
- With no note held in Chords mode, `No chord` Hold last keeps the last chord, Use scale falls back to the key and scale; a stop (all notes off) forgets the chord. `Note channel` picks which MIDI channel counts as the chord (Any: all); the sustain pedal holds it.
- Each voice has `on`, `interval`, `octave`, `level` (dB), `pan`, `detune` (cents), `delay` (0 to 50 ms, for a looser ensemble, not counted in the reported latency) and `formant`. `Glide` is how long a voice takes to move to a new note (0 is at once). `Expression` is how much of the singer's vibrato, scoops and glides the voices carry: 100 % moves as the singer does, 0 % sits flat on the notes. `Dry level` is the lead in the output (Off: harmonies only).
- `Lowest note` and `Highest note` limit the sung notes that start harmonies (MIDI numbers). `Range` Low latency (10 ms, voices above 100 Hz) is for singing through it; choose Quality (28 ms, down to 70 Hz) for low voices (below about G2) or when recording. The latency is reported to the host and `Mix` is latency-compensated, so a 50 % blend has no comb filter.
- `Amount` scales every harmony voice's level against the dry (0 % is the delayed input bit for bit, 200 % is 6 dB up); `Mix` blends the whole output with the delayed dry.

## Use it for

- A lead vocal to thicken with a third or a fifth, an octave double, a small choir, or chord-following backing vocals from a Neo Chord progression; harmonies only (`Dry level` Off) beside a lead on another track.

## Key controls

| Parameter | Value | Why |
|---|---|---|
| Key | C | the song's key; the voices stay in it |
| Scale | Major | the notes the intervals count through |
| V1 on | On | voice 1, a third above by default |
| V1 interval | 2 | steps from the sung note: 2 a third, 4 a fifth |
| V1 level | -5 dB | harmonies sit just under the lead |
| Glide | 40 ms | quick but not stepped; 0 is hard |
| Expression | 100 % | the voices breathe with the lead's vibrato |
| Range | Low latency | Quality for low voices |

## Starting points

- "Duet — Third Above", "Duet — Thirds and Fifths", "Octaves — Octave Double", "Choir — Four-Part Choir", "Low — Low Drone", "Falling — Falling Thirds" (harmonies only), "Chords — Chords from the Note Input", "Stack — Dorian Stack".

## Pitfalls

- One voice at a time: a chord, a full mix or a noisy track has no single pitch to follow. Put it on a solo vocal track, dry and close-miked.
- Set the `Key` and `Scale` of the song; the voices stay in the key you give, whatever the singer sings. In Chords mode the notes must reach the machine's note input (it is an effect: route a Neo Chord or a keyboard to it).
- Low sung notes with a deep voice (an octave or two down) at Low latency can sound thin or drop out: the grains are cut short to keep the latency low. Use Quality for those.
- Delays and wide pans at once can thin the voice in mono; keep one of them modest if the track is heard in mono.
- It makes no harmony from a breath or a whisper; the voices fade out with the pitch.

## Pairs well with

- Neo Tune before it to correct the lead first (the harmonies then follow a clean line), Neo Chord for the chords, Neo Comp and Neo Verb after it for glue.

## Checklist

- [ ] `machine_readings(machine="Harmony")`: `voiced` is 1 while the voice sings, `voice1_note` is the lead's note plus the interval, `latency_samples` matches `Range`.
- [ ] With `Mix` at 0 % the output is the input, delayed (`param_set(machine="Harmony", changes=[{"param": "Mix", "value": "0%"}])`).
- [ ] `machine_readings(machine="Harmony")` in Chords mode with a chord held: `held_notes` counts the notes and every `voice*_note` is one of them (any octave).
