#!/usr/bin/env python3
"""R3-M 3: Beat This! small (MIT; CPJKU/beat_this, checkpoint small0, 2 M parameters), the ONNX export of AW4 (tools/r3m/beat_this_model.py, copied from branch audio/auto-warp-aw4).
Speed only: model time and front-end time for 60 s and for 10 min of audio, 1 thread and all threads. The reference point between runners (AW4: 11.8 s for 10 min on the 4-core runner)."""
import os, subprocess, sys, time
import numpy as np
from common import *
import data

HERE = os.path.dirname(os.path.abspath(__file__))


def speed(threads):
    import onnxruntime as ort, torch
    torch.set_num_threads(threads)
    d = os.path.join(WORK, "beat")
    r = subprocess.run([sys.executable, os.path.join(HERE, "beat_this_model.py"), "fetch", d], capture_output=True, text=True)
    print(r.stdout[-3000:], r.stderr[-1500:])
    if r.returncode:
        raise SystemExit("export failed")
    onnx_path = os.path.join(d, "beat_this_small.onnx")
    ck = os.path.join(d, "small0.ckpt")
    res = {"model": "Beat This! small (small0)", "runtime": f"ONNX Runtime {ort.__version__} (CPU) on the AW4 export (attentions fused); front end: beat_this package (PyTorch {torch.__version__}, torchaudio)", "threads": threads,
           "onnx_bytes": os.path.getsize(onnx_path), "onnx_sha256": sha256_file(onnx_path), "ckpt_bytes": os.path.getsize(ck), "ckpt_sha256": sha256_file(ck)}
    so = ort.SessionOptions(); so.intra_op_num_threads = threads; so.inter_op_num_threads = 1
    t0 = time.perf_counter(); sess = ort.InferenceSession(onnx_path, so, providers=["CPUExecutionProvider"]); res["load_s"] = round(time.perf_counter() - t0, 3)
    from beat_this.inference import Audio2Beats
    a2b = Audio2Beats(checkpoint_path=ck, device="cpu", dbn=False)
    x60 = data.speed_clip(22050)
    clips = {"60s": x60, "600s": np.tile(x60, 10)}
    CH, BORDER = 1500, 6
    for name, x in clips.items():
        sig = x
        fe = bench(lambda: a2b.signal2spect(sig, 22050), repeats=2 if name == "60s" else 1, warmup=1 if name == "60s" else 0)
        spect = a2b.signal2spect(sig, 22050).detach().numpy().astype(np.float32)
        T = spect.shape[0]
        starts = list(range(0, max(1, T - 2 * BORDER), CH - 2 * BORDER))
        def run():
            for s in starts:
                sess.run(None, {"spect": spect[None, s:s + CH]})
        ts = bench(run, repeats=3 if name == "60s" else 1, warmup=1 if name == "60s" else 0)
        secs = len(x) / 22050
        res[name] = {"frames": int(T), "chunks": len(starts), "frontend_s": [round(v, 3) for v in fe], "model_s": [round(v, 3) for v in ts],
                     "rtf_model": round(median(ts) / secs, 5), "rtf_frontend": round(median(fe) / secs, 5), "rtf_total": round((median(ts) + median(fe)) / secs, 5), "total_s": round(median(ts) + median(fe), 2)}
    if True:
        sig = x60
        ts = bench(lambda: a2b(sig, 22050), repeats=1, warmup=1)
        res["pytorch_package_60s_s"] = [round(v, 3) for v in ts]
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"beat-speed-t{threads}.json", res)


if __name__ == "__main__":
    speed(threads_arg(sys.argv))
