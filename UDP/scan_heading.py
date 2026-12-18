# -*- coding: utf-8 -*-
"""在 north/East/South/West 四份包里找"朝向字段"：
判据 = 包内取值稳定(mode 占比高) 且 四份包取值两两不同。
用户已标定每份包的方向，命中即可直接标定 yaw。
只读 pcap，不改项目源码。
"""
import os, sys, collections
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from probe_xy import read_pcapng, Transport

PKGS = [("北", "north.pcapng"), ("东", "East.pcapng"),
        ("南", "South.pcapng"), ("西", "West.pcapng")]

def udp_of(path):
    out = []
    for b, ts in read_pcapng(path):
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        ul = (b[u + 4] << 8) | b[u + 5]
        pay = b[u + 8:u + ul]
        if not pay:
            continue
        out.append((pay, (b[u] << 8) | b[u + 1], (b[u + 2] << 8) | b[u + 3], ts))
    return out

def parse(path, prefix=0):
    udp = udp_of(path)
    port = collections.Counter(dp for _, _, dp, _ in udp if 10000 < dp < 40000).most_common(1)[0][0]
    tr = Transport(prefix)
    for pay, sp, dp, ts in udp:
        if (pay[0] & 0x3f) != prefix:
            continue
        try:
            tr.datagram(pay, sp == port, ts)
        except Exception:
            pass
    g = collections.defaultdict(list)
    for ts, inb, idx, raw, nb in tr.fields:
        if isinstance(idx, str):
            continue
        g[(inb, idx)].append(raw)
    return g, port

allg = {}
for name, fn in PKGS:
    g, port = parse(fn)
    allg[name] = g
    f87 = len(g.get((False, 87), []))
    print(f"{name}: port={port} 字段={sorted(set(k[1] for k in g))} field87帧={f87}")

common = set.intersection(*[set(g.keys()) for g in allg.values()])
common = [k for k in common if isinstance(k[1], int)]
print("四包共有的数字字段:", sorted(k[1] for k in common))

def byte_profile(raws, pos):
    present = [r[pos] for r in raws if pos < len(r)]
    if len(present) < 0.8 * len(raws) or not present:
        return None
    v, c = collections.Counter(present).most_common(1)[0]
    return (v, c / len(present))

cands = []
for key in common:
    perpkg = {}
    for name, _ in PKGS:
        raws = allg[name][key]
        maxlen = max((len(r) for r in raws), default=0)
        perpkg[name] = [byte_profile(raws, p) for p in range(maxlen)]
    maxlen = max((len(v) for v in perpkg.values()), default=0)
    for pos in range(maxlen):
        infos = [perpkg[n][pos] if pos < len(perpkg[n]) else None for n, _ in PKGS]
        if any(i is None for i in infos):
            continue
        modes = [i[0] for i in infos]
        ratios = [i[1] for i in infos]
        if min(ratios) > 0.85 and len(set(modes)) == 4:
            cands.append((key, pos, modes, ratios))

print(f"\n=== 候选：包内稳定>0.85 且 四包值两两不同  共 {len(cands)} 个 ===")
for key, pos, modes, ratios in sorted(cands, key=lambda x: -min(x[3]))[:50]:
    print(f"  {'OUT' if not key[0] else 'IN '} f{key[1]:<4} byte[{pos:2d}] 值(北/东/南/西)={[hex(m) for m in modes]} 稳定={[round(r,2) for r in ratios]}")

print("\n=== field87 逐字节众数值（四包对比，看保留位里有没有朝向）===")
for pos in range(0, 14):
    infos = [byte_profile(allg[n].get((False, 87), []), pos) for n, _ in PKGS]
    modes = [i[0] if i else None for i in infos]
    ratios = [round(i[1], 2) if i else None for i in infos]
    print(f"  byte[{pos:2d}] 值={[hex(m) if m is not None else '-' for m in modes]} 稳定={ratios}")
