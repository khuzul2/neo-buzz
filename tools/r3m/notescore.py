"""Note-level scoring shared by the transcription measurements (mir_eval, MIT)."""
import numpy as np


def hz(p):
    return 440.0 * 2.0 ** ((np.asarray(p, float) - 69.0) / 12.0)


def match(ref, est, offset_ratio=None, onset_tol=0.05, pitch_cents=50.0):
    """ref, est: arrays (n, 3) of onset, offset, midi pitch. Returns the number of matched notes (mir_eval's one-to-one match_notes)."""
    import mir_eval
    if len(ref) == 0 or len(est) == 0:
        return 0
    ri = np.stack([ref[:, 0], np.maximum(ref[:, 1], ref[:, 0] + 0.01)], 1)
    ei = np.stack([est[:, 0], np.maximum(est[:, 1], est[:, 0] + 0.01)], 1)
    m = mir_eval.transcription.match_notes(ri, hz(ref[:, 2]), ei, hz(est[:, 2]), onset_tolerance=onset_tol, pitch_tolerance=pitch_cents,
                                          offset_ratio=offset_ratio, offset_min_tolerance=0.05)
    return len(m)


class Acc:
    def __init__(self):
        self.tp = self.nref = self.nest = 0
        self.f_files = []

    def add(self, ref, est, **kw):
        tp = match(ref, est, **kw)
        self.tp += tp; self.nref += len(ref); self.nest += len(est)
        p = tp / len(est) if len(est) else 0.0
        r = tp / len(ref) if len(ref) else 0.0
        self.f_files.append(2 * p * r / (p + r) if p + r else 0.0)

    def summary(self):
        p = self.tp / self.nest if self.nest else 0.0
        r = self.tp / self.nref if self.nref else 0.0
        f = 2 * p * r / (p + r) if p + r else 0.0
        return {"precision": round(p, 4), "recall": round(r, 4), "F_pooled": round(f, 4), "F_mean_of_files": round(float(np.mean(self.f_files)), 4) if self.f_files else None,
                "ref_notes": self.nref, "est_notes": self.nest, "files": len(self.f_files)}


DRUM_GROUP = {36: "kick", 38: "snare", 37: "snare", 40: "snare", 42: "closed hat", 44: "closed hat", 22: "closed hat", 46: "open hat", 26: "open hat",
              41: "tom", 43: "tom", 45: "tom", 47: "tom", 48: "tom", 50: "tom", 58: "tom", 49: "cymbal", 55: "cymbal", 57: "cymbal", 51: "cymbal", 53: "cymbal", 59: "cymbal", 52: "cymbal"}


def match_times(ref_t, est_t, tol=0.05):
    """Greedy one-to-one in time order: an estimate is right when within tol of a free reference. Returns the count."""
    used = [False] * len(ref_t)
    tp = 0
    ref_t = list(ref_t)
    for t in sorted(est_t):
        best, bd = -1, 1e9
        for i, r in enumerate(ref_t):
            if used[i]:
                continue
            d = abs(r - t)
            if d <= tol and d < bd:
                best, bd = i, d
        if best >= 0:
            used[best] = True; tp += 1
    return tp
