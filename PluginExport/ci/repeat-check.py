#!/usr/bin/env python3
"""Repeats neohost's check on the plug-ins that prepare sound on a background thread while audio runs (a fault there shows only now and then):
python3 repeat-check.py <assets folder> <neohost> [times]. Each plug-in runs as it is and with a very small first GC generation (collections all the time)."""
import json, os, subprocess, sys

here = os.path.dirname(os.path.abspath(__file__))
assets, host, times = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2]), int(sys.argv[3]) if len(sys.argv) > 3 else 20
NAMES = ["Neo Amp", "Neo Space", "Dye Essence"]
ids = {p["name"]: p["id"] for p in json.load(open(os.path.join(here, "..", "plugins.json")))}
bad = 0
for name in NAMES:
    mod = os.path.join(assets, name + ".clap")
    if os.path.isdir(mod): mod = os.path.join(mod, "Contents", "MacOS", name)
    if not os.path.isfile(mod):
        found = [os.path.join(r, name + ".clap") for r, _, f in os.walk(assets) if name + ".clap" in f]
        if not found: print(f"FAIL no module for {name}"); bad += 1; continue
        mod = found[0]
    for label, extra in (("as it is", {}), ("small first generation", {"DOTNET_GCgen0size": "0x10000"})):
        fails, first = 0, ""
        for _ in range(times):
            r = subprocess.run([host, "--module", mod, "--mode", "check", "--id", ids[name]], capture_output=True, text=True, env={**os.environ, **extra})
            if r.returncode != 0:
                fails += 1
                if not first: first = "\n".join((r.stdout + r.stderr).splitlines()[-24:])
        print(f"{'ok  ' if not fails else 'FAIL'} {name}, {label}: {fails} of {times} failed", flush=True)
        if fails: print(first, flush=True); bad += 1
sys.exit(1 if bad else 0)
