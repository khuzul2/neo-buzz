#!/usr/bin/env python3
"""Builds a Neo machine's factory presets (docs/specs/machines.md §3) from readable values.

    python3 tools/gen-machine-presets.py Machines/NeoDrive [...]
    python3 tools/gen-machine-presets.py --all
    python3 tools/gen-machine-presets.py --all --check    (CI: writes nothing; fails if a .prs.xml is out of date)

Reads Params.def and Presets.txt in the machine folder and writes "<Display Name>.prs.xml", the
file ReBuzz loads presets from (next to the machine DLL). Presets.txt:

  machine "Neo Drive"            the machine's display name (the DLL name without .NET)

  preset "Tape — Warm Bus"       "Group — Name" files the preset in a group in the editor
  Mode = Tape                    enum and switch values by name (On/Off)
  Drive = 9                      physical units: dB, seconds, Hz, %, ratio, semitones…
  Mix = 60                       percentages are 0–100; bipolar −100…100
  Cutoff = raw:512               or a raw parameter value

  comment "What it is"           (after the preset line, optional) the preset's comment: preset_list shows it and searches it

  state DyeEssenceState          (once, before the presets) the class of the machine's MachineState, for:
  state Lfo1Shape = 0,1 0.5,-1   a preset's machine state as text: the property and its value. A preset
                                 with state lines carries its data (ReBuzz applies it with the parameters),
                                 the properties it doesn't name empty; one without keeps the machine's

Parameters a preset doesn't name take their defaults when it loads. A value outside its parameter's range, a switch word that
is not on/off (or one of its two names) and a number that is not finite are errors, never clamped; both minus signs (- and U+2212)
and both infinity spellings (inf and U+221E) are accepted.
"""
import base64
import importlib.util
import math
import os
import shlex
import struct
import sys
from xml.sax.saxutils import escape, quoteattr

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location('genparams', os.path.join(HERE, 'gen-machine-params.py'))
genparams = importlib.util.module_from_spec(spec)
spec.loader.exec_module(genparams)


def norm(text):
    """One spelling for what a person types: U+2212 is a minus sign, U+221E is "inf", case does not matter."""
    return text.strip().replace('\u2212', '-').replace('\u221e', 'inf').lower()


ON_WORDS = ('on', '1', 'true', 'yes')
OFF_WORDS = ('off', '0', 'false', 'no')


def to_raw(p, text):
    lo, hi = p['min'], p['max']
    kind, a = p['kind'], p['args']
    text = text.strip()
    if text.startswith('raw:'):
        v = int(norm(text[4:]))
        if not lo <= v <= hi:
            raise ValueError(f"{p['id']}: raw {v} outside {lo}..{hi}")
        return v

    def from_t(t):
        # A value outside the parameter's range is an error, not a clamp (a typo like Mix = 150 must not become 100).
        if not math.isfinite(t) or t < -1e-9 or t > 1 + 1e-9:
            raise ValueError(f"{p['id']}: '{text}' is outside the range")
        t = min(1.0, max(0.0, t))
        return int(round(lo + t * (hi - lo)))

    text = norm(text)
    if kind == 'enum':
        names = [n.replace('_', ' ') for n in a]
        keys = [norm(n) for n in names]
        if text not in keys:
            raise ValueError(f"{p['id']}: '{text}' not one of {names}")
        return lo + keys.index(text)
    if kind == 'switch':
        names = [norm(n) for n in a] if len(a) == 2 else []
        if text in ON_WORDS or (names and text == names[1]):
            return lo + 1
        if text in OFF_WORDS or (names and text == names[0]):
            return lo
        raise ValueError(f"{p['id']}: '{text}' is not on or off" + (f" or one of {list(a)}" if names else ''))
    if kind == 'ratio' and text == 'inf':
        return hi
    if kind == 'db' and text == '-inf':
        return lo
    v = float(text)
    if not math.isfinite(v):
        raise ValueError(f"{p['id']}: '{text}' is not a finite number")
    if kind in ('lin', 'db'):
        A, B = float(a[0]), float(a[1])
        return from_t((v - A) / (B - A))
    if kind in ('exp', 'time', 'freq', 'ratio'):
        A, B = float(a[0]), float(a[1])
        return from_t(math.log(v / A) / math.log(B / A))
    if kind == 'pow':
        A, B, E = float(a[0]), float(a[1]), float(a[2])
        return from_t(((v - A) / (B - A)) ** (1 / E) if v > A else (v - A) / (B - A))
    if kind == 'pct':
        return from_t(v / 100)
    if kind == 'bip':
        return from_t((v / 100 + 1) / 2)
    if kind == 'int':
        off = float(a[0]) if a else 0
        r = int(round(v - off))
        if not lo <= r <= hi:
            raise ValueError(f"{p['id']}: {v} outside the range")
        return r
    raise ValueError(f'unknown kind {kind}')


def machine_data(state_class, state):
    """A managed machine's data as ReBuzz stores it (MachineManager.GetMachineData): a version byte (2), the size
    (little-endian int32), then the MachineState object as the XmlSerializer writes it; base64 for the preset file."""
    xml = '<?xml version="1.0" encoding="utf-8"?>\n<' + state_class + '>' + \
          ''.join(f'<{k}>{escape(v)}</{k}>' for k, v in state.items()) + '</' + state_class + '>'
    body = xml.encode('utf-8')
    return base64.b64encode(bytes([2]) + struct.pack('<i', len(body)) + body).decode('ascii')


def build(folder):
    parsed = genparams.parse(os.path.join(folder, 'Params.def'))
    params = parsed['params']
    tap_params = parsed['tap_params']
    tap_by_name = {}
    for i, p in enumerate(tap_params):
        p['index'] = i
        tap_by_name[p['name'].lower()] = p
        tap_by_name[p['id'].lower()] = p
    by_name = {}
    for i, p in enumerate(params):
        p['index'] = i
        by_name[p['name'].lower()] = p
    for p in params:   # an id wins over a name (Neo Tune: the id Amount is shown as "Correction", the id FxAmount as "Amount")
        by_name[p['id'].lower()] = p
    machine = None
    state_class = None
    presets = []
    cur = None
    tap = None
    with open(os.path.join(folder, 'Presets.txt'), encoding='utf-8') as f:
        for lineno, line in enumerate(f, 1):
            s = line.strip()
            if not s or s.startswith('#'):
                continue
            if s.startswith('machine '):
                machine = shlex.split(s)[1]
                continue
            if s.startswith('preset '):
                cur = {'name': shlex.split(s)[1], 'values': {}, 'state': {}, 'comment': '', 'taps': []}
                tap = None
                presets.append(cur)
                continue
            if s.startswith('tap ') and cur is not None:
                if not tap_params:
                    sys.exit(f'{folder}/Presets.txt:{lineno}: this machine has no tap parameters')
                n = s.split()[1]
                if not n.isdigit() or int(n) != len(cur['taps']) + 1:
                    sys.exit(f'{folder}/Presets.txt:{lineno}: taps are numbered 1, 2, 3 ... in order (this is tap {len(cur["taps"]) + 1})')
                tap = {}
                cur['taps'].append(tap)
                continue
            if s.startswith('comment ') and cur is not None:
                cur['comment'] = shlex.split(s)[1]
                continue
            if s.startswith('state '):
                rest = s[len('state '):].strip()
                if cur is None:
                    if '=' in rest or not rest.isidentifier():
                        sys.exit(f'{folder}/Presets.txt:{lineno}: before the presets, "state <MachineState class>"')
                    state_class = rest
                    continue
                if state_class is None:
                    sys.exit(f'{folder}/Presets.txt:{lineno}: a state line needs "state <MachineState class>" before the presets')
                k, sep, v = (x.strip() for x in rest.partition('='))
                if not sep or not k.isidentifier():
                    sys.exit(f'{folder}/Presets.txt:{lineno}: expected "state Property = text"')
                cur['state'][k] = v
                continue
            if '=' not in s or cur is None:
                sys.exit(f'{folder}/Presets.txt:{lineno}: expected "Param = value"')
            k, v = (x.strip() for x in s.split('=', 1))
            p = (tap_by_name if tap is not None else by_name).get(k.lower())
            if p is None:
                sys.exit(f'{folder}/Presets.txt:{lineno}: no {"tap " if tap is not None else ""}parameter "{k}"')
            try:
                (tap if tap is not None else cur['values'])[p['index']] = to_raw(p, v)
            except ValueError as e:
                sys.exit(f'{folder}/Presets.txt:{lineno}: {e}')
    if not machine:
        sys.exit(f'{folder}/Presets.txt: machine "<Display Name>" is required')
    names = [p['name'] for p in presets]
    dup = {n for n in names if names.count(n) > 1}
    if dup:
        sys.exit(f'{folder}/Presets.txt: duplicate presets {sorted(dup)}')

    out = ['<?xml version="1.0" encoding="utf-8"?>', '<PresetDictionary>']
    for pr in presets:
        out.append(f'  <Item Key={quoteattr(pr["name"])}>')
        # A machine with taps keeps its track count in its presets (BuzzGUI.Common's Preset.Apply sets it): the Tracks attribute, 0 for a preset with none.
        out.append(f'    <Preset Machine={quoteattr(machine)}' + (f' Tracks="{len(pr["taps"])}"' if tap_params else '') + '>')
        out.append('      <Parameters>')
        for i, p in enumerate(params):
            raw = pr['values'].get(i, p['def'])
            out.append(f'        <Parameter Name={quoteattr(p["name"])} Group="1" Index="{i}" Track="0" Value="{raw}" />')
        for t, values in enumerate(pr['taps']):
            for i, p in enumerate(tap_params):
                raw = values.get(i, p['def'])
                out.append(f'        <Parameter Name={quoteattr(p["name"])} Group="2" Index="{i}" Track="{t}" Value="{raw}" />')
        out.append('      </Parameters>')
        out.append('      <Attributes />')
        out.append(f'      <Comment>{escape(pr["comment"])}</Comment>' if pr['comment'] else '      <Comment></Comment>')
        if pr['state']:
            out.append(f'      <Data>{machine_data(state_class, pr["state"])}</Data>')
        out.append('    </Preset>')
        out.append('  </Item>')
    out.append('</PresetDictionary>')
    path = os.path.join(folder, f'{machine}.prs.xml')
    text = '\n'.join(out) + '\n'
    if CHECK:
        try:
            with open(path, 'rb') as f:
                same = f.read() == ('\ufeff' + text.replace('\n', '\r\n')).encode('utf-8')
        except FileNotFoundError:
            same = False
        if not same:
            STALE.append(path)
        return
    with open(path, 'w', encoding='utf-8-sig', newline='\r\n') as f:
        f.write(text)
    print(f'wrote {path} ({len(presets)} presets)')


CHECK = False          # --check: compare instead of writing
STALE = []             # files --check found out of date


def main(argv):
    global CHECK
    root = os.path.join(HERE, '..')
    CHECK = '--check' in argv
    folders = [a for a in argv if a != '--check']
    if not folders or folders == ['--all']:
        mroot = os.path.join(root, 'Machines')
        folders = [os.path.join(mroot, d) for d in sorted(os.listdir(mroot))
                   if os.path.exists(os.path.join(mroot, d, 'Presets.txt'))]
    for folder in folders:
        build(folder)
    if CHECK:
        if STALE:
            print('out of date (run python3 tools/gen-machine-presets.py on its folder and commit the result):')
            for path in STALE:
                print('  ' + os.path.relpath(path, root).replace('\\', '/'))
            sys.exit(1)
        print(f'{len(folders)} machines: every .prs.xml is up to date')


if __name__ == '__main__':
    main(sys.argv[1:])
