#!/usr/bin/env python3
"""Puts the two NativeAOT libraries (neo_dsp, neo_editor and what the editor needs) where the modules clap-wrapper built look for them
(native/stub_impl.c library_dir): next to single-file modules (Windows, Linux .clap), and once in "NeoBuzz Libraries" beside bundles:
python3 stage.py <assets folder> <dsp publish folder> <editor publish folder>."""
import glob, os, shutil, sys

assets, dsp, ed = (os.path.abspath(p) for p in sys.argv[1:4])
libs = [f for folder in (dsp, ed) for f in glob.glob(os.path.join(folder, "*")) if os.path.splitext(f)[1] in (".so", ".dylib", ".dll")]
print("libraries:", [os.path.basename(l) for l in libs])
targets = set()
for root, dirs, files in os.walk(assets):
    for name in list(dirs):
        if os.path.splitext(name)[1] in (".clap", ".vst3", ".component"):
            targets.add(os.path.join(root, "NeoBuzz Libraries")); dirs.remove(name)      # a bundle: nothing goes inside it
    if any(os.path.splitext(f)[1] in (".clap", ".vst3") for f in files): targets.add(root)
for t in sorted(targets):
    os.makedirs(t, exist_ok=True)
    for l in libs: shutil.copy2(l, t)
    print("staged into", t)
