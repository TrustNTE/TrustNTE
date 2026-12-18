"""精确定位坐标分量：扫描所有 32-bit 起点，找数值合理且平滑变化的窗口。
UE FVector_NetQuantize100: 世界坐标 * 100 -> int32。
判据：|值| 在 50..2,000,000，相邻帧有变化但步长 << 值本身，覆盖率>50%。
"""
import statistics
from analyze_xy import collect, bits_of, i32

def smooth_score(vals):
    if len(vals) < 5:
        return None
    nz = [v for v in vals if v != 0]
    if len(nz) < len(vals) * 0.5:
        return None
    avg = statistics.median([abs(v) for v in nz])
    if avg < 50 or avg > 2_000_000:
        return None
    diffs = [abs(vals[i+1]-vals[i]) for i in range(len(vals)-1)]
    changed = sum(1 for d in diffs if d != 0) / len(diffs)
    if changed < 0.5:
        return None
    medstep = statistics.median(diffs)
    if medstep > avg * 0.5:
        return None
    return changed, avg, medstep

def main():
    fields = collect()
    groups = {}
    for ts, inb, idx, raw, nb in fields:
        if isinstance(idx, str):
            continue
        groups.setdefault((inb, idx), []).append((ts, raw, nb))
    for k in groups:
        groups[k].sort()

    for key in [(True, 18), (False, 88)]:
        rows = groups.get(key, [])
        if not rows:
            continue
        print(f"\n==== {'IN' if key[0] else 'OUT'} field {key[1]} ====")
        bitseqs = [bits_of(raw, nb) for ts, raw, nb in rows]
        nbits = len(bitseqs[0])
        hits = []
        for s in range(0, nbits - 32 + 1):
            vals = [i32(b, s) for b in bitseqs]
            r = smooth_score(vals)
            if r:
                changed, avg, medstep = r
                hits.append((s, changed, avg, medstep, vals))
        # 去重：相邻起点(相差<=3)只保留覆盖率*幅度最大的
        hits.sort()
        clustered = []
        for h in hits:
            if clustered and h[0] - clustered[-1][0] <= 3:
                if h[1]*h[2] > clustered[-1][1]*clustered[-1][2]:
                    clustered[-1] = h
            else:
                clustered.append(h)
        print(f"  smooth windows: {[(h[0], round(h[2]), h[3]) for h in clustered]}")
        for s, changed, avg, medstep, vals in clustered[:12]:
            print(f"  bit@{s:3d} median|v|={avg:10.1f} changed={changed:.2f} medstep={medstep:6.1f}")
            print(f"     v   : {vals[:14]}")
            print(f"     /100: {[round(v/100,2) for v in vals[:14]]}")

if __name__ == "__main__":
    main()
