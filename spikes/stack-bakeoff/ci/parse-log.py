#!/usr/bin/env python3
"""Extract bench JSON from a GitHub Actions job log (artifacts are blocked here).
usage: parse-log.py <log.txt> <out-dir>"""
import json, os, re, sys
src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
L = [re.sub(r'^\S+Z ', '', l.rstrip('\n')) for l in open(src, encoding='utf-8', errors='replace')]
i = 0
while i < len(L):
    m = re.match(r'==== JSON \S*/(bench-[\w-]+\.json)', L[i])
    if not m:
        i += 1; continue
    j = i + 1; buf = []
    while j < len(L) and not L[j].startswith('===='):
        buf.append(L[j]); j += 1
    try:
        d = json.loads('\n'.join(buf).strip())
        json.dump(d, open(os.path.join(out, m.group(1)), 'w'), indent=1)
        lat = d.get('latencyMs', {})
        p50 = {k: (v.get('p50') if isinstance(v, dict) else v) for k, v in lat.items()}
        print(m.group(1), 'rel', d.get('reliability', {}).get('passed'), 'relaunch', d.get('relaunch', {}).get('ok'),
              'bg', {k: d.get('background', {}).get(k) for k in ('stolen', 'moved', 'actions')}, p50)
    except Exception as e:
        print(m.group(1), 'parse fail', e)
    i = j
