# -*- coding: utf-8 -*-
"""位级扫描：field87/field88 每个 bit 窗口，找包内稳定且四方向包取值有区分的模式。
若找不到 -> 包里没有绝对朝向(yaw)字段，朝向只能靠坐标差分推算。
"""
import os, sys, collections
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from probe_xy import read_pcapng, Transport

PKGS = [("北", "north.pcapng"), ("东", "East.pcapng"),
        ("南", "South.pcapng"), ("西", "West.pcapng")]

def getf(path):
    udp = []
    for b, ts in read_pcapng(path):
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        ul = (b[u + 4] << 8) | b[u + 5]
        pay = b[u + 8:u + ul]
        if pay:
            udp.append((pay, (b[u] << 8) | b[u + 1], (b[u + 2] << 8) | b[u + 3], ts))
    port = collections.Counter(dp for _, _, dp, _ in udp if 10000 < dp < 40000).most_common(1)[0][0]
    tr = Transport(0)
    for pay, sp, dp, ts in udp:
        try:
            tr.datagram(pay, sp == port, ts)
        except Exception:
            pass
    g = collections.defaultdict(list)
    for ts, inb, idx, raw, nb in tr.fields:
        if isinstance(idx, int):
            g[idx].append(raw)
    return g

G = {n: getf(p) for n, p in PKGS}
for fid in [87, 88]:
    bitsets = {}
    ok = True
    for n, _ in PKGS:
        raws = G[n].get(fid, [])
        if not raws:
            ok = False
            break
        L = max(len(r) for r in raws) * 8
        bits = []
        for b in range(L):
            vals = [(r[b >> 3] >> (b & 7)) & 1 for r in raws if (b >> 3) < len(r)]
            if len(vals) < 0.8 * len(raws):
                bits.append(None)
                continue
            ones = sum(vals) / len(vals)
            bits.append(1 if ones > 0.85 else (0 if ones < 0.15 else None))
        bitsets[n] = bits
    if not ok:
        print(f"field{fid}: 某方向包缺失，跳过")
        continue
    L = min(len(v) for v in bitsets.values())
    pats = []
    for s in range(L - 7):
        segs = [tuple(bitsets[n][s:s + 8]) for n, _ in PKGS]
        if all(all(x is not None for x in seg) for seg in segs):
            if len(set(segs)) >= 3:
                pats.append((s, segs))
    print(f"field{fid}: 8bit窗口内 >=3种方向模式 的位置数 = {len(pats)}")
    for s, segs in pats[:10]:
        vals = [f"{n}={int(''.join(map(str, seg)), 2):02x}" for (n, _), seg in zip(PKGS, segs)]
        print(f"  bit{s}: " + " ".join(vals))
print("扫描完成：若全部为0，说明包内没有绝对朝向字段")
