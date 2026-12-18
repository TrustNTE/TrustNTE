"""位级差分：找出 xy.pcapng 里随移动连续变化的 bit 窗口（坐标候选）。
UE 位置用 FVector_NetQuantize 编码：分量量化成整数、按位打包，非字节对齐 float。
方法：把每个 field 的 bits 对齐，滑动 32-bit 窗口，按 i32 解码，
按"变化覆盖率 + 平滑度 + 非匀速"评分，打印 top 候选的解码序列。
"""
import struct, statistics
from probe_xy import read_pcapng, Transport

PCAP = r"D:/TrustNTE/UDP/xy.pcapng"
PREFIX = 8
LOCAL_PORT = 64143

def collect():
    tr = Transport(PREFIX)
    for b, ts in read_pcapng(PCAP):
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        ulen = (b[u + 4] << 8) | b[u + 5]
        pay = b[u + 8:u + ulen]
        if not pay or (pay[0] & 0x3f) != PREFIX:
            continue
        sp = (b[u] << 8) | b[u + 1]
        dp = (b[u + 2] << 8) | b[u + 3]
        inbound = dp == LOCAL_PORT
        try:
            tr.datagram(pay, inbound, ts)
        except Exception:
            pass
    return tr.fields

def bits_of(raw, nbits):
    return [(raw[i >> 3] >> (i & 7)) & 1 for i in range(nbits)]

def i32(bits, s):
    v = sum(bits[s + i] << i for i in range(32))
    return v - (1 << 32) if v & (1 << 31) else v

def score_seq(vals):
    diffs = [abs(vals[i + 1] - vals[i]) for i in range(len(vals) - 1)]
    if not diffs:
        return 0, 0, 0
    changed = sum(1 for d in diffs if d != 0) / len(diffs)
    med = statistics.median(diffs)
    spread = statistics.pstdev(diffs) if len(diffs) > 1 else 0
    return changed, med, spread

def main():
    fields = collect()
    print(f"total fields={len(fields)}")
    # 按 (方向, index) 分组，每组按时间排序
    groups = {}
    for ts, inb, idx, raw, nb in fields:
        if isinstance(idx, str):
            continue
        groups.setdefault((inb, idx), []).append((ts, raw, nb))
    for k in groups:
        groups[k].sort()

    for (inb, idx), rows in sorted(groups.items(), key=lambda kv: -len(kv[1])):
        if len(rows) < 4:
            continue
        print(f"\n## {'IN ' if inb else 'OUT'} field {idx}: {len(rows)} rows, bits={rows[0][2]}")
        nbits = rows[0][2]
        bitseqs = [bits_of(raw, nb) for ts, raw, nb in rows if nb == nbits]
        tsseq = [ts for ts, raw, nb in rows if nb == nbits]
        if len(bitseqs) < 4:
            continue
        # 先逐 bit 变化率
        change = [sum(b[i] for b in bitseqs) / len(bitseqs) for i in range(nbits)]
        hot = [i for i, c in enumerate(change) if 0.02 < c < 0.98]
        print(f"   hot bits (2%~98%): {len(hot)} -> {hot[:60]}")
        # 滑动 32-bit 窗口，评分
        cands = []
        for s in range(0, nbits - 32 + 1):
            vals = [i32(bits, s) for bits in bitseqs]
            changed, med, spread = score_seq(vals)
            if changed < 0.5 or med == 0:
                continue
            # 坐标：变化覆盖高、步长中等、步长有波动（非纯匀速时间戳）
            sc = changed * (1.0 / (1 + med / 50.0)) * (1 + min(spread / (med + 1), 3))
            cands.append((sc, s, changed, med, spread, vals))
        cands.sort(reverse=True)
        for sc, s, changed, med, spread, vals in cands[:5]:
            print(f"   cand bit@{s:3d} score={sc:.3f} changed={changed:.2f} medstep={med:.1f} spread={spread:.1f}")
            print(f"      i32 : {vals[:12]}")
            print(f"      /100: {[round(v/100,2) for v in vals[:12]]}")

if __name__ == "__main__":
    main()
