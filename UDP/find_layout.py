"""确定坐标真实位宽和维度：扫描 field 18 全部 bit 起点，
找所有"独立且平滑"的窗口（彼此不呈 16 倍错位关系）。
"""
import statistics
from analyze_xy import collect, bits_of, i32

def main():
    fields = collect()
    rows = sorted([(ts, raw, nb) for ts, inb, idx, raw, nb in fields
                   if inb and idx == 18])
    bitseqs = [bits_of(raw, nb) for ts, raw, nb in rows]
    nbits = len(bitseqs[0])
    print(f"field 18: {len(rows)} frames, {nbits} bits")
    # 每帧在 480..700 的原始 bit 串，打印成 0/1
    for si, bits in enumerate(bitseqs[:6]):
        seg = "".join(str(b) for b in bits[470:700])
        print(f"f{si} bits[470:700]: {seg}")
    # 找所有起点，值平滑变化的（用 20-bit / 24-bit / 32-bit 三种宽度）
    print("\n=== smooth windows by width ===")
    for width in (16, 20, 24, 28, 32):
        found = []
        for s in range(0, nbits - width + 1):
            vals = []
            for b in bitseqs:
                v = sum(b[s+i] << i for i in range(width))
                if v & (1 << (width-1)):
                    v -= 1 << width
                vals.append(v)
            nz = [abs(v) for v in vals if v != 0]
            if len(nz) < len(vals) * 0.6:
                continue
            med = statistics.median(nz)
            if med < 100 or med > 5_000_000:
                continue
            diffs = [abs(vals[i+1]-vals[i]) for i in range(len(vals)-1)]
            changed = sum(1 for d in diffs if d != 0)/len(diffs)
            if changed < 0.7:
                continue
            mstep = statistics.median(diffs)
            if mstep > med*0.6:
                continue
            found.append((s, med, mstep, vals))
        # 聚簇
        found.sort()
        cl = []
        for h in found:
            if cl and h[0]-cl[-1][0] <= 2:
                if h[1] > cl[-1][1]: cl[-1] = h
            else: cl.append(h)
        print(f" width={width}: starts={[h[0] for h in cl]}")
        for s, med, mstep, vals in cl[:4]:
            print(f"    @{s}: med={med:.0f} step={mstep:.0f} v={vals[:8]}")

if __name__ == "__main__":
    main()
