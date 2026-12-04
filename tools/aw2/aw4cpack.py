#!/usr/bin/env python3
"""The blind A/B pack of AW4d round 6: the renders NN-name--hyb.wav (the hybrid: today's beats, the network's bar lines) and NN-name--today.wav (today's auto-warp) of AutoWarpEval --pack4c
become NN-a.wav and NN-b.wav, 48 kHz, 24-bit PCM (lossless), loudness matched.

    aw4cpack.py RENDER_DIR OUT_DIR [--seed 5] [--info RENDER_DIR/pack-info.tsv]

Loudness (tasks' common rules): the two files of an item are matched by integrated loudness, ITU-R BS.1770-4 (K-weighted, gated), equal within 0.1 LU, then one common gain brings the higher
sample peak of the pair to -3 dBFS. A seeded shuffle puts the hybrid in slot A in exactly half the items and sets the order; KEY.txt (apart from the pack: do not open it before listening)
says per item what is in slot A, the clip, its source and licence, and what each bar 1 was against the annotation. README.txt tells the listener what to do and not what is where.
"""
import argparse, csv, glob, os, random, re
import numpy as np
from scipy.signal import lfilter, resample_poly
import soundfile as sf

# BS.1770-4 K-weighting at 48 kHz: the shelving filter, then the high-pass (RLB).
B1 = [1.53512485958697, -2.69169618940638, 1.19839281085285]; A1 = [1.0, -1.69065929318241, 0.73248077421585]
B2 = [1.0, -2.0, 1.0]; A2 = [1.0, -1.99004745483398, 0.99007225036621]


def lufs(x, sr=48000):
    assert sr == 48000
    y = lfilter(B2, A2, lfilter(B1, A1, x))
    blk, hop = int(0.4 * sr), int(0.1 * sr)
    z = np.array([np.mean(y[i:i + blk] ** 2) for i in range(0, len(y) - blk + 1, hop)])
    l = -0.691 + 10 * np.log10(z + 1e-20)
    g = z[l > -70]
    la = -0.691 + 10 * np.log10(g.mean())
    g2 = g[(-0.691 + 10 * np.log10(g)) > la - 10]
    return -0.691 + 10 * np.log10(g2.mean())


def load48(path):
    x, sr = sf.read(path, dtype="float64")
    if x.ndim > 1:
        x = x.mean(axis=1)
    if sr != 48000:
        g = np.gcd(sr, 48000)
        x = resample_poly(x, 48000 // g, sr // g)
    return x


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("render"); ap.add_argument("out"); ap.add_argument("--seed", type=int, default=5); ap.add_argument("--info", default=None)
    a = ap.parse_args()
    info = {}
    with open(a.info or os.path.join(a.render, "pack-info.tsv")) as fh:
        for row in csv.DictReader(fh, delimiter="\t"):
            info[row["name"]] = row
    clips = sorted({re.match(r"\d+-(.*)--(hyb|today)\.wav$", os.path.basename(f)).group(1) for f in glob.glob(os.path.join(a.render, "*--hyb.wav"))})
    assert len(clips) % 2 == 0, "an even number of clips, so that the hybrid is in A in exactly half"
    rng = random.Random(a.seed)
    order = list(clips); rng.shuffle(order)
    hyb_in_a = set(rng.sample(range(len(order)), len(order) // 2))
    os.makedirs(a.out, exist_ok=True)
    failed = []
    rows, loud = [], ["item\tLUFS A before\tLUFS B before\tgain applied to B (dB)\tcommon gain (dB)\tLUFS A after\tLUFS B after\tdifference (LU)\tpeak A (dBFS)\tpeak B (dBFS)\tlength A (s)\tlength B (s)\tlength ratio"]
    for i, clip in enumerate(order, 1):
        src = {k: glob.glob(os.path.join(a.render, f"*-{clip}--{k}.wav"))[0] for k in ("hyb", "today")}
        first = "hyb" if (i - 1) in hyb_in_a else "today"
        second = "today" if first == "hyb" else "hyb"
        xa, xb = load48(src[first]), load48(src[second])
        la, lb = lufs(xa), lufs(xb)
        xb = xb * 10 ** ((la - lb) / 20)                     # B to A's loudness
        peak = max(np.abs(xa).max(), np.abs(xb).max())
        common = 10 ** (-3 / 20) / peak                     # the higher peak at -3 dBFS
        xa, xb = xa * common, xb * common
        sf.write(os.path.join(a.out, f"{i:02d}-a.wav"), xa, 48000, subtype="PCM_24")
        sf.write(os.path.join(a.out, f"{i:02d}-b.wav"), xb, 48000, subtype="PCM_24")
        # What was written (read back, so the 24-bit rounding is in it).
        ra, _ = sf.read(os.path.join(a.out, f"{i:02d}-a.wav"), dtype="float64"); rb, _ = sf.read(os.path.join(a.out, f"{i:02d}-b.wav"), dtype="float64")
        fa, fb = lufs(ra), lufs(rb)
        assert abs(fa - fb) < 0.1, f"item {i}: {fa:.3f} against {fb:.3f} LU"
        loud.append(f"{i:02d}\t{la:.2f}\t{lb:.2f}\t{la - lb:+.2f}\t{20 * np.log10(common):+.2f}\t{fa:.2f}\t{fb:.2f}\t{abs(fa - fb):.3f}\t{20 * np.log10(np.abs(ra).max()):.2f}\t{20 * np.log10(np.abs(rb).max()):.2f}\t{len(ra) / 48000:.2f}\t{len(rb) / 48000:.2f}\t{len(ra) / len(rb):.3f}")
        if abs(len(ra) / len(rb) - 1) > 0.05:
            print(f"LENGTH CHECK FAILED, item {i} ({clip}): {len(ra) / 48000:.2f} s against {len(rb) / 48000:.2f} s")
            failed.append(f"{i:02d} {clip}")
        m = info[clip]
        rows.append((i, f"A={'the hybrid (network bar lines)' if first == 'hyb' else 'today' + chr(39) + 's auto-warp'}", clip, m))
    assert sum("hybrid" in r[1] for r in rows) == len(rows) // 2
    with open(os.path.join(a.out, "KEY.txt"), "w") as fh:
        fh.write("NN\tslot A\tclip\tset\trender tempo today / hybrid (BPM)\tlength today / hybrid (s)\ttoday's bar 1 (beat)\thybrid's bar 1 (beat)\tmetrical level (hybrid vs today: +1 double, -1 half, 0 same)\ttoday's level right\thybrid's level right\tvote strength\ttoday's bar 1 right\thybrid's bar 1 right\tclicks today\tclicks hybrid\n")
        for i, who, clip, m in rows:
            fh.write(f"{i:02d}\t{who}\t{clip}\t{m['set']}\t{m['render_today']} / {m['render_hyb']}\t{m['secs_today']} / {m['secs_hyb']}\t{m['today_phase']}\t{m['hyb_phase']}\t{m['oct_kind']}\t{m['today_level_right']}\t{m['hyb_level_right']}\t{m['strength']}\t{m['today_right']}\t{m['hyb_right']}\t{m['clicks_today']}\t{m['clicks_hyb']}\n")
        fh.write("\nLength check (5%): " + ("passed on every pair" if not failed else "FAILED on " + ", ".join(failed)) + "\n")
        fh.write(f"\nbar 1 right: the first annotated downbeat of the excerpt (from 1 s on) has a bar line of the grid within 70 ms.\nSeed {a.seed}; the hybrid is in slot A in {len(rows) // 2} of {len(rows)} items.\n")
    with open(os.path.join(a.out, "SOURCES.txt"), "w") as fh:
        fh.write("Each item is a 15 s excerpt of a recording of a CC BY or CC0 dataset, starting 10 s into it (or a quarter of it).\n\n")
        for i, who, clip, m in rows:
            fh.write(f"{i:02d}\t{clip}\t{m['source']}\t{m['licence']}\n")
    with open(os.path.join(a.out, "loudness.txt"), "w") as fh:
        fh.write("Integrated loudness (ITU-R BS.1770-4, K-weighted, gated) of each pair before and after matching, then one common gain so that the higher sample peak is -3 dBFS.\n"
                 "'after' is read back from the 24-bit files.\n\n" + "\n".join(loud) + "\n")
    with open(os.path.join(a.out, "README.txt"), "w") as fh:
        fh.write("Auto-warp listening pack, round 6 (AW4d).\n\n"
                 "For each item NN, NN-a.wav and NN-b.wav are the same 15 s of music, each played at the tempo its auto-warp found (so the music is at its natural speed in both) against a click on the grid\n"
                 "that auto-warp found (a higher, louder tick on each bar line). One is today's auto-warp, the other finds the beats the same way and lets a trained network say where the first beat of the\n"
                 "bar is and, when it is sure, whether the music is at double or half the speed the beats were counted at; which is which, and the tempo each played at, is in KEY.txt, which you should not\n"
                 "open until you have chosen. Each version plays at the tempo it found, so the click shows its beats and bar lines: judge which grid fits the music. For each item say: A is better, B is better,\n"
                 "same, or neither (both off). Better = the high tick falls on the first beat of the bar, where the music's bar starts, and the click's beats sit on the beats of the music at their natural\n"
                 "speed (not twice as fast or half as slow).\n"
                 f"48 kHz, 24-bit WAV; each pair has the same integrated loudness (within 0.1 LU). Seed {a.seed}; the hybrid is in slot A in {len(rows) // 2} of {len(rows)} items.\n")
    print(open(os.path.join(a.out, "KEY.txt")).read())
    print("\n".join(loud))


if __name__ == "__main__":
    main()
