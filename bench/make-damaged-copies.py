#!/usr/bin/env python3
"""Seeded damaged copies of clean PDFs for bench/run-damaged-recovery-bench.sh (#2194).

usage: make-damaged-copies.py OUT_DIR SEED N_FILES SRC_DIR [SRC_DIR ...]
Picks N_FILES clean PDFs (qpdf --check passes, 10-300 KB) with random.Random(SEED), writes
<stem>.clean.pdf plus one copy per fault. Same seed + same corpus = byte-identical output.
"""
import os, random, re, subprocess, sys, zlib

out, seed, n, srcs = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4:]
os.makedirs(out, exist_ok=True)
rng = random.Random(seed)

def clean(p):
    try:
        return subprocess.run(["qpdf", "--check", p], capture_output=True, timeout=20).returncode == 0
    except Exception:
        return False

cands = sorted(os.path.join(d, f) for d in srcs for f in os.listdir(d)
               if f.lower().endswith(".pdf") and 10_000 <= os.path.getsize(os.path.join(d, f)) <= 300_000)
rng.shuffle(cands)
picked = []
for p in cands:
    if len(picked) == n: break
    if clean(p): picked.append(p)

def trunc(b, frac): return b[: int(len(b) * (1 - frac))]
def break_startxref(b):
    return re.sub(rb"startxref\s+\d+", b"startxref\n99999999", b, count=0) if b"startxref" in b else b
def delete_xref(b):
    # Remove every classic table and the trailer-side pointer; xref streams get their /Type renamed.
    b = re.sub(rb"\nxref\r?\n.*?(?=trailer)", b"\n", b, flags=re.S)
    b = b.replace(b"/Type/XRef", b"/Type/Xxx").replace(b"/Type /XRef", b"/Type /Xxx")
    return re.sub(rb"startxref\s+\d+", b"startxref\n0", b)
def corrupt_length(b):
    ms = list(re.finditer(rb"/Length (\d+)(?! \d+ R)", b))
    if not ms: return b
    m = rng.choice(ms)
    return b[: m.start(1)] + str(int(m.group(1)) * 7 + 13).encode() + b[m.end(1):]
def flip_flate(b):
    ms = list(re.finditer(rb"stream\r?\n", b))
    ms = [m for m in ms if b[m.end(): m.end() + 1] == b"x"]  # zlib header 0x78
    if not ms: return b
    m = rng.choice(ms)
    end = b.find(b"endstream", m.end())
    if end - m.end() < 30: return b
    ba = bytearray(b)
    for _ in range(4):
        ba[rng.randrange(m.end() + 4, end - 2)] ^= 0xFF
    return bytes(ba)
def drop_endobj(b): return b.replace(b"endobj", b"", len(b))
def drop_endstream(b): return b.replace(b"endstream", b"")
def break_page(b):
    ms = list(re.finditer(rb"/Type\s*/Page(?![s\w])", b))
    if not ms: return b
    m = rng.choice(ms)
    return b[: m.start()] + b"/Type /Pxge" + b[m.end():]

faults = {"trunc1": lambda b: trunc(b, .01), "trunc10": lambda b: trunc(b, .10),
          "startxref": break_startxref, "noxref": delete_xref, "length": corrupt_length,
          "flate": flip_flate, "noendobj": drop_endobj, "noendstream": drop_endstream, "pagetype": break_page}

for p in picked:
    stem = os.path.splitext(os.path.basename(p))[0]
    b = open(p, "rb").read()
    open(os.path.join(out, f"{stem}.clean.pdf"), "wb").write(b)
    for name, fn in faults.items():
        d = fn(b)
        if d != b:  # a fault that cannot apply to this file produces no copy
            open(os.path.join(out, f"{stem}.{name}.pdf"), "wb").write(d)
print(f"picked {len(picked)} clean files", file=sys.stderr)
