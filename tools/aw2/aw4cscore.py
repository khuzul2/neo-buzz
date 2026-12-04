#!/usr/bin/env python3
"""Scores AutoWarpEval --hybrid results (docs/specs/neo-audio.md, AW4c as built): today's auto-warp (aw2, as main has it), the network alone (aw4, AW4b) and the hybrid (today's beats, the
network's vote on bar 1 and the bar lines), per set: beat F at +-25 and +-70 ms, downbeat F at +-70 ms, bar 1 correct, and the gates of the brief.

    aw4cscore.py tune results.json [more.json ...] [--out tune.md] [--half val]
        sweeps the vote's minimum strength on the validation halves (never the test halves) and prints the one the code takes: TAU=<value>.
    aw4cscore.py score results.json [more.json ...] --tau T --out report.md [--half test] [--csv per-file.csv] [--main main-ref.json --branch branch-ref.json]
        the test halves, the hybrid at T (a vote under T keeps today's bar 1), the gates, and (--main/--branch: the outputs of --main-ref from origin/main's build and this branch's) the
        comparison of the beat times: the same bits on every file.

Bar 1 correct, beat F and downbeat F are as tools/aw2/aw4score.py has them (the first 5 s do not count). Sets marked * are in the network's own training data (not a fair test of the network;
the vote is its downbeats). AW4b's figures (docs/specs/neo-audio.md, AW4b) are printed beside for reference; the gate compares with the aw4 of the same run.
"""
import argparse, collections, json
import numpy as np
import aw3score as s3
import aw4score as s4

SEEN = {"gmd", "guitarset", "candombe", "ballroom"}
# AW4b report (test halves): F25, F70, down F, bar 1.
AW4B = {"aam": (0.848, 0.907, 0.855, 0.870), "gtzan": (0.646, 0.851, 0.699, 0.719), "candombe": (0.927, 0.998, 0.998, 1.000),
        "guitarset": (0.527, 0.676, 0.548, 0.542), "gmd": (0.783, 0.931, 0.923, 0.957), "ballroom": (0.799, 0.932, 0.760, 0.731)}


def metrics(it, key):
    """(F25, F70, down F, bar 1) of one method on one item; zeros when no beats were found."""
    r = it["res"].get(key)
    gt = sorted(set(it["gt_beats"])); gd = sorted(set(it["gt_downbeats"]))
    if r is None or not r["found"]:
        return (0.0, 0.0, 0.0, 0.0)
    est = sorted(set(r["beats"])); dn = sorted(set(r["downbeats"]))
    f25, f70, d, b1 = s3.fscore(gt, est, 0.025), s3.fscore(gt, est, 0.07), s3.fscore(gd, dn, 0.07), s4.bar1(gd, dn)
    return tuple(float('nan') if v is None else v for v in (f25, f70, d, b1))


def pick(it, tau, theta=None):
    """The hybrid at tau (and, AW4d, the octave minimum theta): the network's metrical level when it is confident (its beats land on that level's beats at least theta), the vote's bar 1 when it is
    strong enough, else today's (what the app does). theta None: AW4c, today's level."""
    v = it["vote"]
    if theta is not None and v.get("oct_kind", 0) != 0 and v["oct_agree"] >= theta:
        return "octv" if v["oct_strength"] >= tau and v["oct_moved"] else "oct0"
    return "hyb0" if v["strength"] >= tau and v["moved"] else "aw2"


def load(paths, halves):
    items = []
    for p in paths:
        items += json.load(open(p))
    return [i for i in items if i["half"] in halves.split(",")]


def mean(xs):
    xs = [x for x in xs if x is not None and x == x]
    return float(np.mean(xs)) if xs else float("nan")


def tune(a):
    """AW4d: the octave minimum theta on the validation halves, at the vote minimum tau (--tau, the code's). The score per file is the mean of F25, down F and bar 1; the table is the mean over the
    sets. The one taken is the best mean among the minimums that leave no set below today's on F25, down F or bar 1 (else the best mean), the largest on a tie."""
    items = load(a.results, a.half)
    sets = sorted({i["set"] for i in items})
    n_of = collections.Counter(i["set"] for i in items)
    thetas = [round(t, 3) for t in np.arange(0.5, 1.0001, 0.02)] + [2.0]
    out = [f"# AW4d: the octave minimum, on the validation halves ({a.half}); the test halves are not read\n",
           f"{len(items)} files in {', '.join(f'{s} ({n_of[s]})' for s in sets)}; the vote's minimum is {a.tau:.2f}. Per file the score is the mean of F25, down F and bar 1 of the hybrid; "
           "the table is the mean over the sets (each counts once). 'switch' is the number of files whose metrical level the network changes (all sets), 'below today' the sets under today's on F25, down F or bar 1 "
           "(by more than 0.001). The last row is the minimum 2: the level never changes (AW4c).\n",
           "| minimum | " + " | ".join(sets) + " | mean of sets | switch | below today |", "|---|" + "---|" * (len(sets) + 3)]
    def agg(theta, s, k):
        its = [i for i in items if i["set"] == s]
        m = np.array([list(metrics(i, pick(i, a.tau, theta))) for i in its], float)
        return np.nanmean(m, axis=0)[k]
    today = {s: [float(np.nanmean(np.array([metrics(i, "aw2")[k] for i in items if i["set"] == s], float))) for k in (0, 2, 3)] for s in sets}
    rows = []
    for t in thetas:
        per, below = [], 0
        for s in sets:
            v = [agg(t, s, k) for k in (0, 2, 3)]
            per.append(float(np.mean(v)))
            if any(x < y - 0.001 for x, y in zip(v, today[s])): below += 1
        sw = sum(1 for i in items if pick(i, a.tau, t) in ("octv", "oct0"))
        rows.append((t, per, float(np.mean(per)), sw, below))
    ok = [r for r in rows if r[4] == 0] or rows
    bestm = max(r[2] for r in ok)
    chosen = max(r[0] for r in ok if r[2] >= bestm - 1e-9 and r[0] <= 1.0) if any(r[2] >= bestm - 1e-9 and r[0] <= 1.0 for r in ok) else 2.0
    for t, per, m, sw, below in rows:
        out.append(f"| {t:.2f}{' <- chosen' if t == chosen else ''} | " + " | ".join(f"{v:.3f}" for v in per) + f" | {m:.3f} | {sw} | {below} |")
    out.append(f"\nChosen: {chosen:.2f} (mean {bestm:.3f}).\n")
    cnt = collections.Counter((i["set"], i["vote"].get("oct_kind", 0)) for i in items)
    out.append("Files whose period is 2x or 0.5x today's (kind +1 double, -1 half), by set: " + ", ".join(f"{s}: +1 {cnt[(s, 1)]}, -1 {cnt[(s, -1)]}" for s in sets) + ".\n")
    # The vote's minimum again (AW4d found that a bar 1 before today's was not taken in the steady case, which the AW4c numbers had): the level never changes (AW4c's table).
    out.append("\n## The vote's minimum, level unchanged (AW4c's table, on the same files)\n")
    out.append("| minimum | " + " | ".join(sets) + " | mean of sets | moved |")
    out.append("|---|" + "---|" * (len(sets) + 2))
    taus = [round(t, 3) for t in np.arange(0.0, 1.0001, 0.02)]
    trows = []
    for t in taus:
        per = []
        for s_ in sets:
            m = np.array([[metrics(i, pick(i, t))[k] for k in (2, 3)] for i in items if i["set"] == s_], float)
            per.append(float(np.mean(np.nanmean(m, axis=0))))
        trows.append((t, per, float(np.mean(per)), mean([1.0 if pick(i, t) != "aw2" else 0.0 for i in items])))
    tbest = max(r[2] for r in trows)
    tplateau = [r[0] for r in trows if r[2] >= tbest - 0.002]
    for t, per, m, moved in trows:
        out.append(f"| {t:.2f}{' <- plateau' if t in tplateau else ''} | " + " | ".join(f"{v:.3f}" for v in per) + f" | {m:.3f} | {moved:.2f} |")
    out.append(f"\nThe best mean is {tbest:.3f}; within 0.002 of it from {min(tplateau):.2f} to {max(tplateau):.2f}, the middle of that is {(min(tplateau) + max(tplateau)) / 2:.2f} (the code has {a.tau:.2f}).\n")
    text = "\n".join(out) + "\n"
    open(a.out, "w").write(text)
    print(text)
    print(f"OCT={chosen:.2f}")


def score(a):
    items = load(a.results, a.half)
    sets = sorted({i["set"] for i in items})
    out = [f"# AW4d measurements, {a.half} halves, the vote's minimum {a.tau:.2f}, the octave minimum {a.oct:.2f}\n",
           "Beat F at +-25 and +-70 ms, downbeat F at +-70 ms, bar 1 correct (share of files). aw2: today's auto-warp as main has it; hybrid: today's beats and tempo, bar 1 and the bar lines from the vote; "
           "aw4: the network alone (AW4b, run now). Sets marked * are in the network's own training data (GMD, GuitarSet, Candombe, Ballroom: its own downbeats there are not a fair test).\n",
           "| set | method | files | F25 | F70 | down F | bar 1 | bar 1 moved | ms/file |", "|---|---|---|---|---|---|---|---|---|"]
    gates = ["\n## Gates (AW4d)\n", "(a) F25, down F and bar 1 of the hybrid never below today's (0.002 allowed: the same beats on a different bar 1 move the scored F by a hair); (b) at least half of the bar-1 gap to AW4b closed on GMD and Ballroom.\n",
             "| set | F25 hybrid | today's | down F hybrid | today's | bar 1 hybrid | today's | (a) | bar 1 gap closed | AW4b bar 1 | (b) | files switched (+1 / -1) |", "|---|---|---|---|---|---|---|---|---|---|---|---|"]
    allok = True
    per_file = []
    mism = []
    for s in sets:
        its = [i for i in items if i["set"] == s]
        res = {}
        for name, pickkey in (("aw2", lambda i: "aw2"), ("hybrid", lambda i: pick(i, a.tau, a.oct)), ("aw4c", lambda i: pick(i, a.tau)), ("aw4", lambda i: "aw4")):
            m = np.array([[np.nan if v is None else v for v in metrics(i, pickkey(i))] for i in its], float)
            res[name] = np.nanmean(m, axis=0)
            moved = mean([1.0 if pick(i, a.tau, a.oct if name == "hybrid" else None) != "aw2" else 0.0 for i in its]) if name in ("hybrid", "aw4c") else 0.0
            ms = mean([i["ms"].get("aw2" if name != "aw4" else "network", float("nan")) + (i["ms"].get("network", 0) if name in ("hybrid", "aw4c") else 0) for i in its])
            out.append(f"| {s}{'*' if s in SEEN else ''} | {name} | {len(its)} | {res[name][0]:.3f} | {res[name][1]:.3f} | {res[name][2]:.3f} | {res[name][3]:.3f} | {moved:.2f} | {ms:.0f} |")
        if s in AW4B:
            r = AW4B[s]
            out.append(f"| {s}{'*' if s in SEEN else ''} | AW4b report | | {r[0]:.3f} | {r[1]:.3f} | {r[2]:.3f} | {r[3]:.3f} | | |")
        h, t = res["hybrid"], res["aw2"]
        n = AW4B[s] if s in AW4B else res["aw4"]                    # the gap is to the AW4b report's figures
        oka = all(h[k] >= t[k] - 0.002 for k in (0, 2, 3))
        closed = (h[3] - t[3]) / (n[3] - t[3]) if n[3] - t[3] > 1e-9 else float("nan")
        okb = (not (s in ("gmd", "ballroom"))) or (closed == closed and closed >= 0.5 - 1e-9)
        allok &= oka and okb
        up = sum(1 for i in its if pick(i, a.tau, a.oct) in ("octv", "oct0") and i["vote"]["oct_kind"] == 1)
        dn = sum(1 for i in its if pick(i, a.tau, a.oct) in ("octv", "oct0") and i["vote"]["oct_kind"] == -1)
        gates.append(f"| {s}{'*' if s in SEEN else ''} | {h[0]:.3f} | {t[0]:.3f} | {h[2]:.3f} | {t[2]:.3f} | {h[3]:.3f} | {t[3]:.3f} | {'yes' if oka else 'NO'} | {closed:.2f} | {n[3]:.3f} | {('yes' if okb else 'NO') if s in ('gmd', 'ballroom') else '-'} | {up} / {dn} |")
        for i in its:
            v = i["vote"]
            pk = pick(i, a.tau, a.oct)
            if abs(v.get("octave_min", -1) - a.oct) < 1e-9 and abs(v["tau"] - a.tau) < 1e-9 and not np.allclose(metrics(i, pk), metrics(i, "hyb"), equal_nan=True):
                mism.append(f"{s}/{i['name']}")
            per_file.append((s, i["name"], round(v["strength"], 3), int(v["moved"]), pk, v.get("oct_kind", 0), v.get("oct_agree", -1),
                             *[round(x, 3) for x in metrics(i, "aw2")], *[round(x, 3) for x in metrics(i, pk)], *[round(x, 3) for x in metrics(i, "aw4")]))
    gates.append(f"\nAccuracy gates over these sets: {'met' if allok else 'NOT met'}. The scorer's pick agrees with the build's own hybrid on {len(per_file) - len(mism)} of {len(per_file)} files" + ("." if not mism else " (differs on " + ", ".join(mism[:10]) + ")."))
    allok &= not mism
    ident = sum(1 for i in items if i["vote"]["identical"])
    sw = sum(1 for i in items if i["vote"].get("octave_at_min", 0) != 0)
    gates.append(f"\n## Beat times, tempo and the steady or loop choice against today's, in this build\n\n{sw} of {len(items)} files switch their metrical level; on the other {len(items) - sw}, and for the AW4c variant on all, the hybrid's tracker beats, tempo and steadiness are today's bit for bit"
                 + ("" if ident == len(items) else f" (**{len(items) - ident} differ**: " + ", ".join(f"{i['set']}/{i['name']}" for i in items if not i["vote"]["identical"])[:600] + ")") + ".")
    if a.main and a.branch:
        m = {(r["set"], r["name"]): r for r in json.load(open(a.main))}
        b = {(r["set"], r["name"]): r for r in json.load(open(a.branch))}
        keys = sorted(set(m) & set(b))
        bad = [k for k in keys if any(m[k][f] != b[k][f] for f in ("found", "beats", "beats_hash", "bpm_bits", "steady", "loop", "markers"))]
        gates.append(f"\n## Beat times against origin/main's build\n\n{len(keys)} files (only in one: {len(set(m) ^ set(b))}): the tracker's beat times (a hash of their bits), the tempo (its bits), steady, loop and the number of markers of today's "
                     f"auto-warp are {'identical on every one' if not bad else 'DIFFERENT on ' + str(len(bad)) + ': ' + ', '.join('/'.join(k) for k in bad[:20])}.")
        allok &= not bad and len(keys) > 0
    allok &= ident == len(items)
    gates.append(f"\nAll gates of this run: {'met' if allok else 'NOT met'}.\n")
    text = "\n".join(out + gates) + "\n"
    open(a.out, "w").write(text)
    print(text)
    if a.csv:
        with open(a.csv, "w") as fh:
            fh.write("set,name,vote_strength,vote_moves,pick,oct_kind,oct_agree,aw2_F25,aw2_F70,aw2_down,aw2_bar1,hyb_F25,hyb_F70,hyb_down,hyb_bar1,aw4_F25,aw4_F70,aw4_down,aw4_bar1\n")
            for r in per_file:
                fh.write(",".join(str(v) for v in r) + "\n")
    return 0 if allok else 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("mode", choices=["tune", "score"]); ap.add_argument("results", nargs="+")
    ap.add_argument("--out", default="aw4c-report.md"); ap.add_argument("--csv"); ap.add_argument("--half", default=None); ap.add_argument("--tau", type=float, default=0.0)
    ap.add_argument("--main"); ap.add_argument("--branch"); ap.add_argument("--oct", type=float, default=2.0)
    a = ap.parse_args()
    a.half = a.half or ("val" if a.mode == "tune" else "test")
    if a.mode == "tune":
        tune(a)
    else:
        raise SystemExit(score(a))


if __name__ == "__main__":
    main()
