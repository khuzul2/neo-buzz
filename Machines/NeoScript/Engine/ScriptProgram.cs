#nullable disable
// Neo Script's compiled program (docs/specs/neo-script.md §3): a flat instruction array with every variable, list and counter in one fixed block of
// memory, all allocated when the script is compiled (off the audio thread). The audio thread only reads the instructions and writes the memory.

using System;
using System.Collections.Generic;

namespace NeoBuzz.Script
{
    internal enum Op : byte
    {
        End, PushC, Load, LoadIdx, Step, Bar, Beat, Tempo, Knob, InPitch, InVel,
        Add, Sub, Mul, Div, Mod, Lt, Gt, Le, Ge, Eq, Ne, And, Or, Neg, Not,
        Rand, Irand, Chance, Choose, Scale, Euclid, Sin, Tri, Saw, Clamp, Abs, Min, Max, Floor, Round,
        Store, StoreIdx, Jmp, Jz,
        Note, ChordT, ChordL, SetT, Pass, RepeatInit, RepeatNext,
    }

    internal struct Ins
    {
        public Op Op;
        public int A, B;
        public double D;

        public override string ToString() => $"{Op} {A} {B} {D}";
    }

    /// <summary>The handlers a script can define.</summary>
    internal static class Handler
    {
        public const int OnStart = 0, OnStep = 1, OnBar = 2, OnNote = 3, Count = 4;
        public static readonly string[] Names = { "on_start", "on_step", "on_bar", "on_note" };
    }

    internal sealed class ScriptProgram
    {
        /// <summary>The instruction budget of one event.</summary>
        public const int Budget = 10000;
        public const int MaxTargets = 8;
        public const int MaxInstructions = 24000;
        public const int MaxMemory = 2048;

        public Ins[] Code;
        /// <summary>The working memory (variables, lists, counters) and the start values it is put back to.</summary>
        public double[] Mem;
        public double[] MemInit;
        /// <summary>First instruction of each handler, or -1.</summary>
        public readonly int[] Start = { -1, -1, -1, -1 };

        /// <summary>One grid step in beats (a quarter note is 1).</summary>
        public double GridBeats = 0.25;
        public string GridText = "1/16";
        public int Seed = 1;
        public string[] TargetNames = Array.Empty<string>();
        /// <summary>Per target: the smoothing time in milliseconds.</summary>
        public double[] TargetSmoothMs = Array.Empty<double>();

        public readonly List<ScriptVar> Vars = new List<ScriptVar>();
        public string Text = "";
        /// <summary>A hash of the text, so two programs compiled from the same text compare equal.</summary>
        public int TextHash;

        public int TargetCount => TargetNames.Length;
        public bool Has(int handler) => Start[handler] >= 0;

        /// <summary>Puts every variable back to its start value.</summary>
        public void ResetMemory() => Array.Copy(MemInit, Mem, Mem.Length);

        public int TargetIndex(string name)
        {
            for (int i = 0; i < TargetNames.Length; i++) if (TargetNames[i] == name) return i;
            return -1;
        }
    }

    internal sealed class ScriptVar
    {
        public string Name;
        public int Offset;
        /// <summary>0 for a number, else the length of the list.</summary>
        public int Length;
        public bool IsList => Length > 0;
    }

    /// <summary>What compiling a script gave: a program, or the first problem.</summary>
    internal sealed class ScriptCompileResult
    {
        public ScriptProgram Program;
        public ScriptDiagnostic? Error;
        public bool Ok => Program != null;
        public double Milliseconds;
    }
}
