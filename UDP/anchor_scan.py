"""用解包地图的世界坐标范围锚定 pcap 里的坐标字段。
世界范围: X[-398231,398231]  Y[-318231,478231]  (单位 cm)
UE 量化猜测: 世界坐标 *10 -> int32 (FVector_NetQuantize10)
判据: 解码值/10 落在世界范围 + 逐帧平滑变化
"""
import statistics
from analyze_xy import collect, bits_of

def rd(b, s, w=32):
    v = sum(b[s + i] << i for i in range(w))
    return v - (1 << w) if v & (1 << (w - 1)) else v

fields = collect()
groups = {}
for ts, inb, idx, raw, nb in fields:
    if isinstance(idx, str):
        continue
    groups.setdefault((inb, idx), []).append((ts, raw, nb))
for k in groups:
    groups[k].sort()

STARTS = [652, 660, 668, 676, 684, 692, 700, 708]
for key in [(True, 18), (False, 88)]:
    rows = groups.get(key, [])
    if not rows:
        continue
    bs = [bits_of(raw, nb) for ts, raw, nb in rows]
    print(f"\n=== {'IN ' if key[0] else 'OUT'} field {key[1]}: {len(bs)} frames ===")
    print("frame | " + " | ".join(f"bit@{s:<4d}" for s in STARTS))
    for k, b in enumerate(bs[:14]):
        print(f"{k:5d} | " + " | ".join(f"{rd(b,s):>11d}" for s in STARTS))

print("\n\n=== 扫描 (val/10 落世界范围 且 平滑) ===")
for (inb, idx), rows in sorted(groups.items(), key=lambda kv: -len(kv[1])):
    if len(rows) < 5:
        continue
    bs = [bits_of(raw, nb) for ts, raw, nb in rows]
    nbits = len(bs[0])
    hits = []
    for s in range(0, nbits - 32 + 1):
        vals = [rd(b, s) / 10 for b in bs]
        if not all(-400000 < v < 500000 for v in vals):
            continue
        diffs = [abs(vals[i + 1] - vals[i]) for i in range(len(vals) - 1)]
        med = statistics.median(diffs)
        ch = sum(1 for d in diffs if d > 0) / len(diffs)
        if ch < 0.4 or med == 0:
            continue
        hits.append((s, med, ch, vals[:10]))
    if hits:
        hits.sort()
        cl = []
        for h in hits:
            if cl and h[0] - cl[-1][0] <= 3:
                if h[1] > cl[-1][1]:
                    cl[-1] = h
            else:
                cl.append(h)
        print(f"\n{'IN ' if inb else 'OUT'} field {idx} ({len(rows)} frames): {len(cl)} clusters")
        for s, med, ch, vals in cl[:8]:
            print(f"  bit@{s:3d} medstep={med:9.1f} ch={ch:.2f} vals={[round(v) for v in vals]}")
