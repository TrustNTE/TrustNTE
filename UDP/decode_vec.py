"""把 field 18/88 的 480~742 bit 段按 32-bit 有符号整数逐格解码，
寻找成组的 X/Y/Z（UE FVector_NetQuantize：float*100 取整）。
"""
import struct
from analyze_xy import collect, bits_of, i32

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
        print(f"\n==== {'IN' if key[0] else 'OUT'} field {key[1]}: {len(rows)} rows ====")
        bitseqs = [bits_of(raw, nb) for ts, raw, nb in rows]
        nbits = len(bitseqs[0])
        # 打印每帧在 640..742 区间，按 32bit 网格解（每 32 bit 一个整数）
        print("grid 32-bit @ start=646 (label: v0 v1 v2 ...)")
        for si, bits in enumerate(bitseqs[:15]):
            vals = [i32(bits, s) for s in range(646, min(646 + 32 * 4, nbits - 32 + 1), 32)]
            print(f"  f{si:02d}: {vals}")
        print("grid 32-bit @ start=654")
        for si, bits in enumerate(bitseqs[:15]):
            vals = [i32(bits, s) for s in range(654, min(654 + 32 * 3, nbits - 32 + 1), 32)]
            print(f"  f{si:02d}: {vals}")
        # 直接看 bit 660..720 每帧的原始 32-bit 窗口（每 2bit 起点）
        print("windows start 660..700 step1 (first 6 frames)")
        for si, bits in enumerate(bitseqs[:6]):
            parts = []
            for s in range(660, 701, 4):
                parts.append(f"{s}:{i32(bits,s)}")
            print(f"  f{si}: " + " ".join(parts))

if __name__ == "__main__":
    main()
