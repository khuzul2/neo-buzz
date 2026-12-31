// Agent server (clips.md §8, CU4): clip_get, one read of a clip: its lanes, its notes and its placements.
// A clip is a clip, in a Session slot or placed in the arrangement (addressed as clip_envelope does).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using BuzzGUI.Interfaces;
using ReBuzz.Agent.Mcp;
using ReBuzz.Agent.Model;
using ReBuzz.Core;
using static ReBuzz.Agent.Mcp.Schema;

namespace ReBuzz.Agent
{
    internal static class ClipTools
    {
        public static void Register(ToolRegistry tools, AgentHost host)
        {
            var core = host.Core;
            tools.Add(new ToolDef
            {
                Name = "clip_get",
                Title = "Read a clip",
                Description =
                    "Everything a MIDI clip holds: its lanes (the Notes lane and one lane per parameter and track, each with its event count and source: " +
                    "notes, clip, or automation), its notes (as notes_read gives them), and how many times it is placed in the arrangement. " +
                    "Say which clip: clip=<its name>, or scene=<Session scene, from 1>, or lane with placement=<id> or at=<a position inside it>. " +
                    "automation_read gives the points of the parameter lanes. Example: clip_get(machine=\"Bass\", clip=\"Verse\").",
                Input = Object(null,
                    Req("machine", String("The machine")),
                    Opt("clip", String("The clip's name")),
                    Opt("scene", Integer("A Session slot: the scene, from 1 (the clip in this machine's track)", 1, 999)),
                    Opt("lane", Integer("An arrangement placement: the machine's lane number (arrangement_get; default its first main lane)", 0)),
                    Opt("placement", Integer("An arrangement placement: its id")),
                    Opt("at", AnyOf("An arrangement placement: a position inside it", Number("Beats (0 = the start)", 0), String("\"bar.beat\"")))),
                Output = Object(null,
                    Req("machine", String("Machine")), Req("clip", String("The clip's name")), Req("length_beats", Number("The clip's length")),
                    Opt("input", String("midi or tracks: where the machine takes its notes; absent when it takes none")),
                    Req("notes", Array(Object(null, Req("pitch", Integer("MIDI")), Req("start", Number("Beats")), Req("length", Number("Beats")), Req("velocity", Integer("1–127")), Opt("slide", Boolean("The note has the Slide flag: it glides into its pitch"))), "The notes")),
                    Req("lanes", Array(Object(null,
                        Req("kind", String("notes or parameter", "notes", "parameter")), Opt("param", String("Parameter")), Opt("machine", String("Another machine's parameter")),
                        Opt("track", Integer("Track")), Req("events", Integer("Events in the lane")),
                        Req("source", String("clip, automation or notes", "clip", "automation", "notes"))), "The lanes")),
                    Req("view", Object(null,
                        Req("placements", Integer("Times the clip is placed in the arrangement"))))),
                Annotations = ToolAnnotations.Read,
                Handler = async c =>
                {
                    var r = await host.Engine("clip_get", false, _ => Get(core, c), c.Cancellation);
                    int lanes = r["lanes"]!.AsArray().Count, notes = r["notes"]!.AsArray().Count;
                    return ToolResult.Ok($"{r["machine"]} \"{r["clip"]}\" ({r["length_beats"]} beats): {notes} note(s), {lanes} lane(s).", r);
                },
            });
        }

        static JsonObject Get(ReBuzzCore core, ToolContext c)
        {
            var m = SongModel.Machine(core, c.RequiredString("machine"));
            var p = ClipEnvelopeTools.ClipOf(core, m, c);
            int tpb = SongModel.Tpb(core);
            var result = new JsonObject { ["machine"] = m.Name, ["clip"] = p.Name, ["length_beats"] = SongModel.Beats(core, p.Length) };
            var notes = new JsonArray();
            if (!SongModel.IsMaster(m) && ReBuzz.Core.Notes.SongNotes.For(core, p) != null)
            {
                var input = MachineNotes.For(m);
                result["input"] = input.Mode;
                var read = MachineNotes.Read(p, input);
                foreach (var n in read) notes.Add(NoteList.ToJson(n, tpb));
            }
            result["notes"] = notes;

            var lanes = new JsonArray();
            foreach (var col in p.Columns)
            {
                var o = new JsonObject();
                bool marked = col.Metadata.ContainsKey(ClipColumnCore.SessionAutomationKey);
                if (col.Type == ClipColumnType.MIDI && (col.Parameter == null || col.Parameter.IndexInGroup < 0))
                {
                    o["kind"] = "notes";
                    o["source"] = "notes";
                }
                else if (col.Type == ClipColumnType.Parameter && col.Parameter != null)
                {
                    o["kind"] = "parameter";
                    o["param"] = col.Parameter.Name;
                    if (col.Machine != null && !ReferenceEquals(col.Machine, p.Machine)) o["machine"] = col.Machine.Name;
                    if (col.Parameter.Group.Type == ParameterGroupType.Track) o["track"] = col.Track;
                    o["source"] = marked ? "automation" : "clip";
                }
                else continue;
                int count = col.GetEvents(int.MinValue, int.MaxValue).Count();
                o["events"] = count;
                if (count == 0) continue;
                lanes.Add(o);
            }
            result["lanes"] = lanes;
            result["view"] = new JsonObject
            {
                ["placements"] = SongModel.Placements(core, p).Count,
            };
            return result;
        }
    }
}
