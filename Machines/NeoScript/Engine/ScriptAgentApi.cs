#nullable disable
// Neo Script's agent API (docs/specs/neo-script.md §7), in the shape of Neo Patch's (Engine/Editor/PatchAgentApi.cs): one operation name and a JSON object in, a JSON
// object out, and a refusal is {"error": "..."} with what to do about it. The machine hands each call here (NeoScriptMachine.Invoke); a script set here is compiled on the
// caller's thread (never the audio thread), takes over at the next step or bar and, when it does not compile, changes nothing and says where and why.
//
//   describe     the script, whether it runs, its problem (line, column, message), the grid, the targets with what each is bound to, the variables
//   read         the script's text
//   set_script   {script: "..."}: replaces the script; the reply is "running" or the problem with its line and column
//   bind_target  {target: name or slot, machine, parameter, track?}: binds a target to a parameter of a machine
//   builtins     the language: handlers, actions, built-in functions, read-only names, scales and chord shapes

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace NeoBuzz.Script
{
    /// <summary>What the API needs from the machine besides the engine.</summary>
    internal interface IScriptAgentHost
    {
        /// <summary>Binds target slot <paramref name="slot"/> to a parameter; null when it worked, else the reason it did not.</summary>
        string Bind(int slot, string machine, string parameter, int track);

        /// <summary>What each slot is bound to (a slot with nothing is absent): machine, parameter, and whether it is being driven.</summary>
        IReadOnlyList<(int Slot, string Machine, string Parameter, string State)> Bindings();

        /// <summary>The script changed (so the machine's saved state and its editor follow).</summary>
        void ScriptChanged(string text);
    }

    internal sealed class ScriptAgentError : Exception
    {
        public ScriptAgentError(string message) : base(message) { }
    }

    internal sealed class ScriptAgentApi
    {
        readonly ScriptEngine engine;
        readonly IScriptAgentHost host;

        public static readonly string[] Ops = { "describe", "read", "set_script", "bind_target", "builtins" };

        public ScriptAgentApi(ScriptEngine engine, IScriptAgentHost host)
        {
            this.engine = engine;
            this.host = host;
        }

        /// <summary>Whether the last call changed the script (the machine tells the open editor).</summary>
        public bool Edited { get; private set; }

        public string Invoke(string op, string argsJson)
        {
            Edited = false;
            try
            {
                var args = string.IsNullOrWhiteSpace(argsJson) ? new JsonObject() : JsonNode.Parse(argsJson) as JsonObject ?? throw new ScriptAgentError("The arguments must be a JSON object.");
                var result = op switch
                {
                    "describe" => Describe(),
                    "read" => new JsonObject { ["script"] = engine.Text },
                    "set_script" => SetScript(args),
                    "bind_target" => BindTarget(args),
                    "builtins" => Builtins(),
                    _ => throw new ScriptAgentError($"Neo Script has no operation \"{op}\" (it has {string.Join(", ", Ops)})."),
                };
                return result.ToJsonString();
            }
            catch (ScriptAgentError e)
            {
                return new JsonObject { ["error"] = e.Message }.ToJsonString();
            }
            catch (Exception e)
            {
                return new JsonObject { ["error"] = "Neo Script could not do that: " + e.Message }.ToJsonString();
            }
        }

        string StatusWord() => engine.Active == null && engine.Error == null ? "no script" : engine.Error != null ? "error (the last good script keeps running)" : engine.OverBudgetIn != null ? "over budget in " + engine.OverBudgetIn : "running";

        JsonObject Describe()
        {
            var o = new JsonObject
            {
                ["status"] = engine.StatusText(),
                ["script"] = engine.Text,
            };
            var err = engine.Error;
            if (err != null) o["error"] = new JsonObject { ["line"] = err.Value.Line, ["column"] = err.Value.Col, ["message"] = err.Value.Message };
            var p = engine.Active;
            if (p != null)
            {
                o["grid"] = p.GridText;
                o["seed"] = p.Seed;
                var handlers = new JsonArray();
                for (int h = 0; h < Handler.Count; h++) if (p.Has(h)) handlers.Add(Handler.Names[h]);
                o["handlers"] = handlers;
                var vars = new JsonArray();
                foreach (var v in p.Vars)
                {
                    if (v.IsList)
                    {
                        var values = new JsonArray();
                        for (int i = 0; i < v.Length; i++) values.Add(p.Mem[v.Offset + i]);
                        vars.Add(new JsonObject { ["name"] = v.Name, ["values"] = values });
                    }
                    else vars.Add(new JsonObject { ["name"] = v.Name, ["value"] = p.Mem[v.Offset] });
                }
                o["vars"] = vars;
            }
            var bindings = host?.Bindings();
            var targets = new JsonArray();
            string[] names = engine.TargetNames;
            for (int i = 0; i < names.Length; i++)
            {
                var t = new JsonObject { ["slot"] = i, ["name"] = names[i] };
                if (bindings != null)
                    foreach (var b in bindings)
                        if (b.Slot == i) { t["machine"] = b.Machine; t["parameter"] = b.Parameter; t["state"] = b.State; }
                targets.Add(t);
            }
            o["targets"] = targets;
            if (engine.OverBudgetIn != null) o["over_budget_in"] = engine.OverBudgetIn;
            return o;
        }

        JsonObject SetScript(JsonObject args)
        {
            if (args["script"] == null) throw new ScriptAgentError("Give the script's text as \"script\".");
            string text = args["script"].ToString();
            var r = engine.SetScript(text);
            if (!r.Ok)
            {
                var e = r.Error.Value;
                // The reply says where, so the next try can fix it; nothing changed and the last good script keeps running.
                return new JsonObject
                {
                    ["error"] = $"The script does not compile: line {e.Line}, column {e.Col}: {e.Message}. The last good script keeps running.",
                    ["line"] = e.Line,
                    ["column"] = e.Col,
                    ["message"] = e.Message,
                };
            }
            Edited = true;
            host?.ScriptChanged(text);
            var names = new JsonArray();
            foreach (var n in r.Program.TargetNames) names.Add(n);
            return new JsonObject
            {
                ["status"] = "running",
                ["note"] = "The new script takes over at the next step or bar line (Swap at); notes already sounding end normally.",
                ["grid"] = r.Program.GridText,
                ["targets"] = names,
                ["compile_ms"] = Math.Round(r.Milliseconds, 2),
            };
        }

        JsonObject BindTarget(JsonObject args)
        {
            if (host == null) throw new ScriptAgentError("This machine cannot bind targets here.");
            var t = args["target"];
            if (t == null) throw new ScriptAgentError("Say which target: its name from the script's targets list, or its slot number (0 to 7).");
            int slot;
            string[] names = engine.TargetNames;
            string asText = t.ToString();
            if (int.TryParse(asText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && !Array.Exists(names, x => x == asText)) slot = n;
            else
            {
                slot = Array.IndexOf(names, asText);
                if (slot < 0) throw new ScriptAgentError(names.Length == 0
                    ? $"The script has no targets. Add \"targets: [{asText}]\" to it with set_script first."
                    : $"The script has no target \"{asText}\". Its targets are: {string.Join(", ", names)}.");
            }
            if (slot < 0 || slot > 7) throw new ScriptAgentError("A slot is 0 to 7.");
            string machine = args["machine"]?.ToString();
            string parameter = args["parameter"]?.ToString() ?? args["param"]?.ToString();
            if (string.IsNullOrWhiteSpace(machine) || string.IsNullOrWhiteSpace(parameter)) throw new ScriptAgentError("Give the machine and the parameter to bind: \"machine\" and \"parameter\".");
            int track = 0;
            if (args["track"] != null) int.TryParse(args["track"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out track);
            string refusal = host.Bind(slot, machine, parameter, track);
            if (refusal != null) throw new ScriptAgentError(refusal);
            Edited = true;
            return new JsonObject { ["slot"] = slot, ["target"] = slot < names.Length ? names[slot] : "", ["machine"] = machine, ["parameter"] = parameter };
        }

        JsonObject Builtins()
        {
            var o = new JsonObject();
            var handlers = new JsonArray();
            foreach (var h in Handler.Names) handlers.Add(h);
            o["handlers"] = handlers;
            o["top_level"] = new JsonArray("grid", "seed", "vars", "targets", "on_start", "on_step", "on_bar", "on_note");
            o["actions"] = new JsonArray(
                "note: {pitch, vel, len, delay}", "chord: {root, shape, vel, len, delay}", "set: {target: value}", "let: {var: value}", "pass: true (on_note only)",
                "if: cond / then: [...] / else: [...]", "every: n / do: [...] (steps)", "chance: p / do: [...]", "repeat: n / do: [...] (bounded)");
            var fns = new JsonArray();
            foreach (var b in ScriptLanguage.Builtins) fns.Add(new JsonObject { ["call"] = b.Signature, ["what"] = b.What });
            o["functions"] = fns;
            o["read_only"] = new JsonArray("step", "bar", "beat", "tempo", "a", "b", "c", "d", "e", "f", "g", "h", "in.pitch", "in.vel (on_note)", "i, j, k (inside repeat)");
            var modes = new JsonArray();
            foreach (var m in ScriptLanguage.ModeNames) modes.Add(m);
            o["scales"] = modes;
            var shapes = new JsonArray();
            foreach (var s in ScriptLanguage.ShapeNames) shapes.Add(s);
            o["chord_shapes"] = shapes;
            o["notes"] = "C3 is MIDI 60 (middle C), F#2 and Bb4 are note names; or a number.";
            o["grid"] = "1/1 1/2 1/4 1/8 1/16 1/32 1/64, and with t for triplets: 1/8t";
            o["budget"] = ScriptProgram.Budget;
            return o;
        }
    }
}
