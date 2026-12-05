## How it sounds

Neo Groove makes no sound of its own: it takes notes and sends the same notes, moved in time and velocity to match a groove. Put it before an instrument as a note insert (`note_chain(instrument="Hats", inserts=["Groove"])`) or on a note wire (`note_wire_connect(source="Groove", target="Hats")`, with the notes coming in on a wire of their own). The groove is laid out in steps over 1, 2 or 4 bars (`Bars`) on a `Grid` of 1/8, 1/16 or 1/32 with a `Feel` of Straight or Triplet. Each step holds how far its hit sits from the grid line (a % of a step, so it follows the tempo) and how loud it is against the other hits (dB). A note is moved toward the groove position of the nearest step and its velocity is scaled by that step's level; the song has to be playing, because the steps are placed by the song's beat (stopped, notes pass unchanged).

- `Source` is Built-in or Wave. Built-in plays the `Groove` you pick: Straight, Light swing, Medium swing, Heavy shuffle, Laid back, Pushed, Triplet roll, Backbeat accent, Dragged offbeats, Rushing sixteenths, Human drift, Ghost notes (all made by our own code, so no audio is needed). Wave takes the groove from the wave in the `Wave` slot (1 to 200): its timing against the grid and its accents, step by step.
- The wave is analyzed in the background when you pick a slot or run `Analyze the Wave` from the machine's menu (never when a song opens). `Grid from` Loop reads the wave as exactly `Bars` bars of a steady loop with its first beat at its start; Beats finds the beats and bars with the auto-warp beat model, for a recording that drifts. While it runs, the groove it had keeps playing.
- The template is saved in the song: the song plays the same when the wave changes or is removed (the editor says so). The grid, feel and bars of a saved template stay as they were analyzed.
- `Timing` (0 to 150 %) is how far each note moves toward its step's groove position: 0 % leaves it where it was, 100 % puts it on the groove, 150 % pushes further. `Velocity` (0 to 150 %) applies each step's accent the same way; at 0 % the velocities pass unchanged.
- `Length`: As played moves a note's end with its start, so lengths are kept; Follow groove moves the end by the groove position of the step it falls on, opening and closing gaps as the groove does.
- `Lookahead` (0 to 60 ms, 20 at first): every note leaves that long after it arrives, so a note can be pushed earlier than it came; the engine compensates the track by the same time, so the song sounds as written. Live MIDI played through it is that late. 0 turns it off, and then a shift earlier than the note's arrival is cut to it.
- Every note it sends ends: note-offs move with their notes, and a stop, a tempo change or a new template leaves nothing hanging.

## Use it for

- Giving a stiff drum, hat, arpeggio or chord part the swing, push or drag of a drummer, or the feel of a record you have as a wave.

## Key controls

| Parameter | Value | Why |
|---|---|---|
| Source | Wave | take the groove from the wave in `Wave` |
| Groove | Heavy shuffle | a built-in groove when `Source` is Built-in |
| Grid | 1/16 | the step size the groove is laid out in |
| Bars | 2 | a groove that changes from bar to bar |
| Timing | 100 % | 0 leaves the notes where they were |
| Velocity | 100 % | 0 leaves every velocity as it was |
| Lookahead | 20 ms | room for notes pushed early |

## Starting points

- preset="Swing — Light Swing", preset="Swing — Heavy Shuffle", preset="Feel — Laid Back", preset="Feel — Pushed".
- preset="Triplet — Triplet Roll", preset="Accent — Backbeat Accent", preset="Feel — Dragged Offbeats", preset="Feel — Rushing Sixteenths".
- Groove from a drum loop: put the loop in a wave slot, `Source` Wave, `Wave` to its slot, `Grid from` Loop, `Bars` to its length in bars, `Grid` 1/16, and wait for the editor to say "Template from wave".

## Pitfalls

- It takes notes only: it does nothing if nothing sends it notes, and nothing while the song is stopped.
- The track is compensated by `Lookahead`: other tracks are delayed to match, so the whole song starts that much later. Notes you play live through it are that late too; set `Lookahead` to 0 for live play.
- Timing pulls every note toward its step's groove position, so a part played loosely is tightened to the groove at 100 %.
- A saved template keeps the grid, feel and bars it was analyzed with; to change them, run `Analyze the Wave` again with the wave in its slot.
- Numbers for a choice are positions: write the text ("Heavy shuffle", "1/16"), not a number.

## Pairs well with

- Neo Arp or Neo Chord before it (their notes, then the feel), Neo Notes before or after it, and Neo Drums, Neo Poly or Neo Organ after it for the sound.

## Checklist

- [ ] The insert or wire is there: `note_wires` lists it.
- [ ] `param_set(machine="Groove", changes=[{"param": "Groove", "value": "Heavy shuffle"}, {"param": "Timing", "value": 100}])`, then `midi_play` on the track and `render(probes=["Hats"])`: the notes sound moved to the groove.
- [ ] `machine_describe(machine="Groove", group="Amounts")` lists the amounts with their units.
