#!/usr/bin/env python3
"""R3-M 8: Magenta RealTime 2 small (code Apache-2.0, weights CC BY 4.0; google/magenta-realtime-2) as the audio-cpp GGUF build run by audio.cpp (Apache-2.0), CPU backend.
  run --variant small-f16|small-q8_0 --threads N --mode streaming|offline --dur SECONDS
Reads the CLI's own log with a timestamp on every line: time to the first audio block, the interval between blocks (a block is up to 160 ms of audio), the real-time factor (wall seconds per second of audio produced)."""
import json, os, re, subprocess, sys, threading, time, resource
import numpy as np
from common import *

REPO = "audio-cpp/Magenta-RealTime-2-GGUF"
REV = os.environ.get("MRT2_GGUF_REV", "16ebc99233e394fdb673ca1de94f1c81b560b5a0")
FILES = {"small-f16": "magenta-rt2-small-f16.gguf", "small-q8_0": "magenta-rt2-small-q8_0.gguf", "base-q8_0": "magenta-rt2-base-q8_0.gguf"}


def run(variant, threads, mode, dur):
    exe = os.environ["AUDIOCPP_CLI"]
    gguf, rec = hf_get(REPO, REV, FILES[variant], os.path.join(WORK, "dl"))
    out = os.path.join(WORK, f"mrt2-{variant}-{mode}.wav")
    cmd = [exe, "--model", gguf, "--family", "magenta_realtime_2", "--task", "gen", "--backend", "cpu", "--threads", str(threads), "--text", "disco funk", "--request-option", f"duration_sec={dur}",
           "--out", out, "--log"] + (["--mode", "streaming"] if mode == "streaming" else [])
    res = {"model": f"Magenta RealTime 2 {variant}", "runtime": f"audio.cpp audiocpp_cli (ggml CPU backend) at {os.environ.get('AUDIOCPP_HEAD', '?')[:10]}; GGUF by audio-cpp/Magenta-RealTime-2-GGUF @ {REV[:10]}", "threads": threads, "mode": mode, "requested_s": dur,
           "gguf_bytes": rec["bytes"], "gguf_sha256": rec["sha256"], "cmd": " ".join(cmd[1:])}
    lines = []
    t0 = time.perf_counter()
    p = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1)
    def rd():
        for l in p.stdout:
            lines.append((time.perf_counter() - t0, l.rstrip()))
    th = threading.Thread(target=rd); th.start()
    try:
        p.wait(timeout=int(os.environ.get("MRT2_TIMEOUT", "1500")))
    except subprocess.TimeoutExpired:
        p.kill(); res["timeout"] = True
    th.join()
    wall = time.perf_counter() - t0
    res["exit"] = p.returncode; res["wall_s"] = round(wall, 2)
    res["peak_rss_mb_child"] = round(resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss / (2**20 if sys.platform == "darwin" else 2**10), 1)
    secs = 0.0
    if os.path.exists(out):
        import soundfile as sf
        info = sf.info(out); secs = info.duration; res["out"] = {"seconds": round(secs, 2), "rate": info.samplerate, "channels": info.channels}
    res["rtf_wall_incl_load"] = round(wall / secs, 3) if secs else None
    res["log_lines"] = len(lines)
    res["log_head"] = [f"{t:7.2f} {l}"[:200] for t, l in lines[:40]]
    res["log_tail"] = [f"{t:7.2f} {l}"[:200] for t, l in lines[-25:]]
    # lines that mention audio blocks / events / first audio / rtf (the exact words are read off the log)
    ev = [(t, l) for t, l in lines if re.search(r"audio|block|chunk|stream|first|ttfa|rtf|load|prepar|warm|elapsed|real", l, re.I)]
    res["log_interesting"] = [f"{t:7.2f} {l}"[:200] for t, l in ev[:30]]
    res["log_interesting_n"] = len(ev)
    # the framework's own timing keys, all of them
    dec = [float(re.search(r"decode_ms ([0-9.]+)", l).group(1)) for t, l in lines if "codec.decode_ms" in l]
    stamps = [t for t, l in lines if "codec.decode_ms" in l]
    def kv(key):
        for t, l in lines:
            m = re.search(re.escape(key) + r" ([0-9.]+)", l)
            if m:
                return float(m.group(1))
    res["timing"] = {"ttfa_ms": kv("session.ttfa_ms"), "ar_total_ms": kv("ar.total_ms"), "codec_total_ms": kv("codec.total_ms"), "session_wall_ms": kv("session.wall_ms"), "audio_duration_s": kv("audio.duration_sec"),
                     "blocks": len(dec), "block_decode_ms": {"first": dec[0] if dec else None, "median_after_first": round(median(dec[1:]), 1) if len(dec) > 1 else None, "p95": round(pct(dec, 0.95), 1) if dec else None, "max": max(dec) if dec else None},
                     "block_interval_s": {"median": round(median([b - a for a, b in zip(stamps, stamps[1:])]), 3), "p95": round(pct([b - a for a, b in zip(stamps, stamps[1:])], 0.95), 3)} if len(stamps) > 2 else None,
                     "audio_per_block_s": 0.16}
    if res["timing"]["session_wall_ms"] and res["timing"]["audio_duration_s"]:
        res["rtf_session"] = round(res["timing"]["session_wall_ms"] / 1000 / res["timing"]["audio_duration_s"], 3)
        res["rtf_ar"] = round(res["timing"]["ar_total_ms"] / 1000 / res["timing"]["audio_duration_s"], 3) if res["timing"]["ar_total_ms"] else None
        res["rtf_codec"] = round(res["timing"]["codec_total_ms"] / 1000 / res["timing"]["audio_duration_s"], 3) if res["timing"]["codec_total_ms"] else None
    save(f"mrt2-{variant}-{mode}-t{threads}.json", res)


if __name__ == "__main__":
    a = sys.argv
    g = lambda k, d: a[a.index(k) + 1] if k in a else d
    run(g("--variant", "small-f16"), int(g("--threads", "1")), g("--mode", "streaming"), float(g("--dur", "10")))
