#nullable disable
// Neo Script's virtual machine (docs/specs/neo-script.md §3): runs one handler of a compiled program. A stack machine over doubles with a fixed stack, no
// recursion and no allocation; every instruction counts against the event's budget (10,000), so a script that loops without end is cut and the audio goes on.
// Random numbers come from one 32-bit generator seeded by the script (xorshift: whole-number arithmetic only, so every platform draws the same numbers).
// Anything that is not a finite number is treated as 0. A division by zero is 0.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Script
{
    /// <summary>Where a handler's notes and target values go (the engine).</summary>
    internal interface IScriptSink
    {
        void Note(double pitch, double vel, double len, double delay);
        void SetTarget(int slot, double value);
    }

    /// <summary>What a handler reads and the generator it draws from; one per engine, allocated once.</summary>
    internal sealed class ScriptContext
    {
        public double Step, Bar, Beat, Tempo, InPitch, InVel;
        public readonly double[] Knobs = new double[8];
        public bool Pass;
        public uint Rng = 0x9E3779B9u;
        public readonly double[] Stack = new double[64];
        public IScriptSink Sink;
        /// <summary>Instructions the last <see cref="ScriptVm.Run"/> took.</summary>
        public int Executed;

        public void SeedRandom(int seed)
        {
            uint x = unchecked((uint)seed * 2654435761u + 0x9E3779B9u);
            if (x == 0) x = 0x9E3779B9u;
            Rng = x;
            for (int i = 0; i < 4; i++) NextU();
        }

        public uint NextU()
        {
            uint x = Rng;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            Rng = x;
            return x;
        }

        /// <summary>A number from 0 up to (not including) 1, with 24 bits: exact in a double.</summary>
        public double NextUnit() => (NextU() >> 8) * (1.0 / 16777216.0);
    }

    internal static class ScriptVm
    {
        static double Fin(double x) => double.IsFinite(x) ? x : 0;

        static int Wrap(double x, int length)
        {
            if (!double.IsFinite(x) || x > 1e15 || x < -1e15) return 0;
            long i = (long)Math.Floor(x);
            long m = i % length;
            if (m < 0) m += length;
            return (int)m;
        }

        static double Mod(double a, double b)
        {
            if (b == 0) return 0;
            return a - b * Math.Floor(a / b);
        }

        /// <summary>Runs handler <paramref name="handler"/>. True when it ran to its end, false when the budget cut it.</summary>
        public static bool Run(ScriptProgram p, int handler, ScriptContext c)
        {
            int pc = p.Start[handler];
            c.Executed = 0;
            if (pc < 0) return true;
            var code = p.Code;
            var mem = p.Mem;
            var st = c.Stack;
            int sp = 0;
            int n = 0;
            const int budget = ScriptProgram.Budget;
            while (true)
            {
                if (++n > budget) { c.Executed = n; return false; }
                ref readonly Ins ins = ref code[pc++];
                switch (ins.Op)
                {
                    case Op.End: c.Executed = n; return true;
                    case Op.PushC: st[sp++] = ins.D; break;
                    case Op.Load: st[sp++] = mem[ins.A]; break;
                    case Op.LoadIdx: st[sp - 1] = mem[ins.A + Wrap(st[sp - 1], ins.B)]; break;
                    case Op.Step: st[sp++] = c.Step; break;
                    case Op.Bar: st[sp++] = c.Bar; break;
                    case Op.Beat: st[sp++] = c.Beat; break;
                    case Op.Tempo: st[sp++] = c.Tempo; break;
                    case Op.Knob: st[sp++] = c.Knobs[ins.A]; break;
                    case Op.InPitch: st[sp++] = c.InPitch; break;
                    case Op.InVel: st[sp++] = c.InVel; break;
                    case Op.Add: sp--; st[sp - 1] = Fin(st[sp - 1] + st[sp]); break;
                    case Op.Sub: sp--; st[sp - 1] = Fin(st[sp - 1] - st[sp]); break;
                    case Op.Mul: sp--; st[sp - 1] = Fin(st[sp - 1] * st[sp]); break;
                    case Op.Div: sp--; st[sp - 1] = st[sp] == 0 ? 0 : Fin(st[sp - 1] / st[sp]); break;
                    case Op.Mod: sp--; st[sp - 1] = Mod(st[sp - 1], st[sp]); break;
                    case Op.Lt: sp--; st[sp - 1] = st[sp - 1] < st[sp] ? 1 : 0; break;
                    case Op.Gt: sp--; st[sp - 1] = st[sp - 1] > st[sp] ? 1 : 0; break;
                    case Op.Le: sp--; st[sp - 1] = st[sp - 1] <= st[sp] ? 1 : 0; break;
                    case Op.Ge: sp--; st[sp - 1] = st[sp - 1] >= st[sp] ? 1 : 0; break;
                    case Op.Eq: sp--; st[sp - 1] = st[sp - 1] == st[sp] ? 1 : 0; break;
                    case Op.Ne: sp--; st[sp - 1] = st[sp - 1] != st[sp] ? 1 : 0; break;
                    case Op.And: sp--; st[sp - 1] = st[sp - 1] != 0 && st[sp] != 0 ? 1 : 0; break;
                    case Op.Or: sp--; st[sp - 1] = st[sp - 1] != 0 || st[sp] != 0 ? 1 : 0; break;
                    case Op.Neg: st[sp - 1] = -st[sp - 1]; break;
                    case Op.Not: st[sp - 1] = st[sp - 1] == 0 ? 1 : 0; break;
                    case Op.Rand:
                    {
                        sp--;
                        double a = st[sp - 1], b = st[sp];
                        st[sp - 1] = Fin(a + c.NextUnit() * (b - a));
                        break;
                    }
                    case Op.Irand:
                    {
                        sp--;
                        double a = Math.Floor(Fin(st[sp - 1])), b = Math.Floor(Fin(st[sp]));
                        double lo = Math.Min(a, b), hi = Math.Max(a, b);
                        st[sp - 1] = lo + Math.Floor(c.NextUnit() * (hi - lo + 1));
                        break;
                    }
                    case Op.Chance: st[sp - 1] = c.NextUnit() < st[sp - 1] ? 1 : 0; break;
                    case Op.Choose:
                        st[sp++] = mem[ins.A + Math.Min(ins.B - 1, (int)(c.NextUnit() * ins.B))];
                        break;
                    case Op.Scale:
                    {
                        sp -= 2;
                        double root = st[sp - 1];
                        int mode = (int)Math.Clamp(Math.Floor(Fin(st[sp])), 0, NoteScale.Steps.Length - 1);
                        double degree = Math.Floor(Fin(st[sp + 1]));
                        var steps = NoteScale.Steps[mode];
                        double octave = Math.Floor(degree / steps.Length);
                        int idx = (int)(degree - octave * steps.Length);
                        st[sp - 1] = Fin(root + steps[idx] + 12 * octave);
                        break;
                    }
                    case Op.Euclid:
                    {
                        sp -= 2;
                        int hits = (int)Math.Clamp(Math.Floor(Fin(st[sp - 1])), 0, 64);
                        int steps = (int)Math.Clamp(Math.Floor(Fin(st[sp])), 1, 64);
                        double rot = Math.Floor(Fin(st[sp + 1]));
                        int i = (int)Mod(c.Step + rot, steps);
                        st[sp - 1] = (i * hits) % steps < hits ? 1 : 0;
                        break;
                    }
                    case Op.Sin:
                    {
                        double x = Fin(st[sp - 1]);
                        x -= Math.Floor(x);
                        st[sp - 1] = PortableMath.Sin(6.283185307179586 * x);
                        break;
                    }
                    case Op.Tri:
                    {
                        double x = Fin(st[sp - 1]) + 0.25;
                        x -= Math.Floor(x);
                        st[sp - 1] = 1 - 4 * Math.Abs(x - 0.5);
                        break;
                    }
                    case Op.Saw:
                    {
                        double x = Fin(st[sp - 1]);
                        x -= Math.Floor(x);
                        st[sp - 1] = 2 * x - 1;
                        break;
                    }
                    case Op.Clamp:
                    {
                        sp -= 2;
                        double x = st[sp - 1], lo = st[sp], hi = st[sp + 1];
                        if (lo > hi) (lo, hi) = (hi, lo);
                        st[sp - 1] = x < lo ? lo : x > hi ? hi : x;
                        break;
                    }
                    case Op.Abs: st[sp - 1] = Math.Abs(st[sp - 1]); break;
                    case Op.Min: sp--; st[sp - 1] = Math.Min(st[sp - 1], st[sp]); break;
                    case Op.Max: sp--; st[sp - 1] = Math.Max(st[sp - 1], st[sp]); break;
                    case Op.Floor: st[sp - 1] = Math.Floor(st[sp - 1]); break;
                    case Op.Round: st[sp - 1] = Math.Round(st[sp - 1], MidpointRounding.AwayFromZero); break;
                    case Op.Store: mem[ins.A] = st[--sp]; break;
                    case Op.StoreIdx:
                        sp -= 2;
                        mem[ins.A + Wrap(st[sp], ins.B)] = st[sp + 1];
                        break;
                    case Op.Jmp: pc = ins.A; break;
                    case Op.Jz: if (st[--sp] == 0) pc = ins.A; break;
                    case Op.Note:
                        sp -= 4;
                        c.Sink.Note(st[sp], st[sp + 1], st[sp + 2], st[sp + 3]);
                        break;
                    case Op.ChordT:
                    {
                        sp -= 5;
                        double root = st[sp];
                        int shape = (int)Math.Clamp(Math.Floor(Fin(st[sp + 4])), 0, ScriptLanguage.Shapes.Length - 1);
                        var iv = ScriptLanguage.Shapes[shape];
                        for (int i = 0; i < iv.Length; i++) c.Sink.Note(root + iv[i], st[sp + 1], st[sp + 2], st[sp + 3]);
                        break;
                    }
                    case Op.ChordL:
                    {
                        sp -= 4;
                        double root = st[sp];
                        for (int i = 0; i < ins.B; i++) c.Sink.Note(root + mem[ins.A + i], st[sp + 1], st[sp + 2], st[sp + 3]);
                        break;
                    }
                    case Op.SetT: c.Sink.SetTarget(ins.A, st[--sp]); break;
                    case Op.Pass: c.Pass = st[--sp] != 0; break;
                    case Op.RepeatInit:
                    {
                        double count = Math.Floor(Fin(st[--sp]));
                        mem[ins.A] = count < 0 ? 0 : count > 2e9 ? 2e9 : count;
                        mem[ins.A + 1] = -1;
                        break;
                    }
                    case Op.RepeatNext:
                        if (mem[ins.A] <= 0) pc = ins.B;
                        else
                        {
                            mem[ins.A] -= 1;
                            mem[ins.A + 1] += 1;
                        }
                        break;
                    default:
                        c.Executed = n;
                        return true;
                }
            }
        }
    }
}
