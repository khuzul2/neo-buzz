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


def pick(it, tau):
    """The hybrid at tau: the vote's result when it is strong enough, else today's (what the app does)."""
    v = it["vote"]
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
    items = load(a.results, a.half)
    sets = sorted({i["set"] for i in items})
    taus = [round(t, 3) for t in np.arange(0.0, 1.0001, 0.02)]
    out = [f"# AW4c: the vote's minimum strength, on the validation halves ({a.half}); the test halves are not read\n",
           f"{len(items)} files in {', '.join(f'{s} ({sum(1 for i in items if i['set'] == s)})' for s in sets)}. Per file the score is (down F + bar 1) / 2 of the hybrid at that minimum; the "
           "table is the mean over the sets (each set counts once). 'moved' is the share of files whose bar 1 the vote moves; today's is the minimum of 1 (the vote never moves it).\n",
           "| minimum | " + " | ".join(sets) + " | mean of sets | moved |", "|---|" + "---|" * (len(sets) + 2)]
    best = None
    rows = []
    for t in taus:
        per = []
        for s in sets:
            sc = [(lambda m: mean([m[2], m[3]]))(metrics(i, pick(i, t))) for i in items if i["set"] == s]
            per.append(mean(sc))
        moved = mean([1.0 if pick(i, t) == "hyb0" else 0.0 for i in items])
        m = mean(per)
        rows.append((t, per, m, moved))
        if best is None or m >= best[1] - 1e-12:
            best = (t, m)
    today = [mean([(lambda m: mean([m[2], m[3]]))(metrics(i, "aw2")) for i in items if i["set"] == s]) for s in sets]
    net = [mean([(lambda m: mean([m[2], m[3]]))(metrics(i, "aw4")) for i in items if i["set"] == s]) for s in sets]
    for t, per, m, moved in rows:
        out.append(f"| {t:.2f}{' <- chosen' if t == best[0] else ''} | " + " | ".join(f"{v:.3f}" for v in per) + f" | {m:.3f} | {moved:.2f} |")
    out.append("| today's (aw2) | " + " | ".join(f"{v:.3f}" for v in today) + f" | {mean(today):.3f} | 0 |")
    out.append("| the network alone (aw4) | " + " | ".join(f"{v:.3f}" for v in net) + f" | {mean(net):.3f} | - |")
    out.append(f"\nChosen: the largest minimum with the best mean, {best[0]:.2f} (mean {best[1]:.3f}).\n")
    text = "\n".join(out) + "\n"
    open(a.out, "w").write(text)
    print(text)
    print(f"TAU={best[0]:.2f}")


def score(a):
    items = load(a.results, a.half)
    sets = sorted({i["set"] for i in items})
    out = [f"# AW4c measurements, {a.half} halves, the vote's minimum {a.tau:.2f}\n",
           "Beat F at +-25 and +-70 ms, downbeat F at +-70 ms, bar 1 correct (share of files). aw2: today's auto-warp as main has it; hybrid: today's beats and tempo, bar 1 and the bar lines from the vote; "
           "aw4: the network alone (AW4b, run now). Sets marked * are in the network's own training data (GMD, GuitarSet, Candombe, Ballroom: its own downbeats there are not a fair test).\n",
           "| set | method | files | F25 | F70 | down F | bar 1 | bar 1 moved | ms/file |", "|---|---|---|---|---|---|---|---|---|"]
    gates = ["\n## Gates\n", "| set | down F hybrid | aw4 - 0.02 | today's | down F ok | bar 1 hybrid | aw4 - 0.02 | today's | bar 1 ok |", "|---|---|---|---|---|---|---|---|---|"]
    allok = True
    per_file = []
    for s in sets:
        its = [i for i in items if i["set"] == s]
        res = {}
        for name, pickkey in (("aw2", lambda i: "aw2"), ("hybrid", lambda i: pick(i, a.tau)), ("aw4", lambda i: "aw4")):
            m = np.array([[np.nan if v is None else v for v in metrics(i, pickkey(i))] for i in its], float)
            res[name] = np.nanmean(m, axis=0)
            moved = mean([1.0 if (name == "hybrid" and pick(i, a.tau) == "hyb0") else 0.0 for i in its]) if name == "hybrid" else 0.0
            ms = mean([i["ms"].get("aw2" if name != "aw4" else "network", float("nan")) + (i["ms"].get("network", 0) if name == "hybrid" else 0) for i in its])
            out.append(f"| {s}{'*' if s in SEEN else ''} | {name} | {len(its)} | {res[name][0]:.3f} | {res[name][1]:.3f} | {res[name][2]:.3f} | {res[name][3]:.3f} | {moved:.2f} | {ms:.0f} |")
        if s in AW4B:
            r = AW4B[s]
            out.append(f"| {s}{'*' if s in SEEN else ''} | AW4b report | | {r[0]:.3f} | {r[1]:.3f} | {r[2]:.3f} | {r[3]:.3f} | | |")
        h, t, n = res["hybrid"], res["aw2"], (AW4B[s] if s in AW4B else res["aw4"])      # the gate is against the AW4b report's figures
        okd = h[2] >= n[2] - 0.02 - 1e-9 and h[2] >= t[2] - 1e-9
        okb = h[3] >= n[3] - 0.02 - 1e-9 and h[3] >= t[3] - 1e-9
        allok &= okd and okb
        gates.append(f"| {s}{'*' if s in SEEN else ''} | {h[2]:.3f} | {n[2] - 0.02:.3f} | {t[2]:.3f} | {'yes' if okd else 'NO'} | {h[3]:.3f} | {n[3] - 0.02:.3f} | {t[3]:.3f} | {'yes' if okb else 'NO'} |")
        for i in its:
            v = i["vote"]
            per_file.append((s, i["name"], round(v["strength"], 3), int(v["moved"]), int(pick(i, a.tau) == "hyb0"),
                             *[round(x, 3) for x in metrics(i, "aw2")], *[round(x, 3) for x in metrics(i, "hyb0" if pick(i, a.tau) == "hyb0" else "aw2")], *[round(x, 3) for x in metrics(i, "aw4")]))
    gates.append(f"\nAccuracy gate over these sets: {'met' if allok else 'NOT met'}.")
    ident = sum(1 for i in items if i["vote"]["identical"])
    gates.append(f"\n## Beat times, tempo and the steady or loop choice against today's, in this build\n\n{ident} of {len(items)} files: the hybrid's tracker beats, tempo and steadiness are today's bit for bit"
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
            fh.write("set,name,vote_strength,vote_moves,moved_at_tau,aw2_F25,aw2_F70,aw2_down,aw2_bar1,hyb_F25,hyb_F70,hyb_down,hyb_bar1,aw4_F25,aw4_F70,aw4_down,aw4_bar1\n")
            for r in per_file:
                fh.write(",".join(str(v) for v in r) + "\n")
    return 0 if allok else 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("mode", choices=["tune", "score"]); ap.add_argument("results", nargs="+")
    ap.add_argument("--out", default="aw4c-report.md"); ap.add_argument("--csv"); ap.add_argument("--half", default=None); ap.add_argument("--tau", type=float, default=0.0)
    ap.add_argument("--main"); ap.add_argument("--branch")
    a = ap.parse_args()
    a.half = a.half or ("val" if a.mode == "tune" else "test")
    if a.mode == "tune":
        tune(a)
    else:
        raise SystemExit(score(a))


if __name__ == "__main__":
    main()
