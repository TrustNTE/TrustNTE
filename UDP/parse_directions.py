# -*- coding: utf-8 -*-
"""解析 north/East/South/West 四份方向包，定出坐标系符号（南↔北、西↔东为何反）。
复用 probe_xy.py 已验证的 Transport/BitReader；自动探测每份包的 prefix 和 server port。
只读 pcap，不改项目源码。
"""
import os, sys, collections, statistics as st
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from probe_xy import read_pcapng, Transport

FILES = [
    ("北 north", "north.pcapng"),
    ("东 East", "East.pcapng"),
    ("南 South", "South.pcapng"),
    ("西 West", "West.pcapng"),
]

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

def dec(raw, nb):
    d = nb - 41
    if d < 0 or d % 3:
        return None
    w = d // 3
    if not (8 <= w <= 24):
        return None
    need = 8 + 3 * w
    if nb < need or len(raw) * 8 < need:
        return None
    def ax(s):
        v = 0
        for i in range(w):
            b = s + i
            v |= ((raw[b >> 3] >> (b & 7)) & 1) << i
        return v - (1 << w) if (v & (1 << (w - 1))) else v
    return ax(8), ax(8 + w), ax(8 + 2 * w), w

def parse(name, path):
    udp = udp_of(path)
    # 探测 prefix
    pref = collections.Counter(p[0] & 0x3f for p, _, _, _ in udp).most_common(1)[0][0]
    # 探测 server port：目标端口在 10000~40000 的众数（服务器监听端口）
    dport = collections.Counter(dp for _, _, dp, _ in udp if 10000 < dp < 40000).most_common(1)[0][0]
    tr = Transport(pref)
    for pay, sp, dp, ts in udp:
        if (pay[0] & 0x3f) != pref:
            continue
        try:
            tr.datagram(pay, sp == dport, ts)
        except Exception:
            pass
    rows = [(ts, *dec(raw, nb)) for ts, inb, idx, raw, nb in tr.fields
            if idx == 87 and not inb and dec(raw, nb)]
    rows.sort()
    return pref, dport, rows

print("=" * 78)
print("四方向坐标解析（field87, OUT 包）—— 定坐标系符号")
print("=" * 78)
summary = {}
for name, path in FILES:
    full = os.path.join(HERE, path)
    if not os.path.exists(full):
        print(f"\n[跳过] {name}: {path} 不存在")
        continue
    pref, port, rows = parse(name, full)
    if not rows:
        print(f"\n{name}: prefix={pref} port={port} 但无 field87 坐标帧")
        continue
    xs = [r[1] for r in rows]; ys = [r[2] for r in rows]; zs = [r[3] for r in rows]
    dx = xs[-1] - xs[0]; dy = ys[-1] - ys[0]; dz = zs[-1] - zs[0]
    # 逐帧差分，只看有位移的帧（排除静止抖动）
    steps = []
    for i in range(1, len(rows)):
        ddx = rows[i][1] - rows[i-1][1]
        ddy = rows[i][2] - rows[i-1][2]
        steps.append((ddx, ddy))
    moving = [s for s in steps if abs(s[0]) + abs(s[1]) > 20]
    avg_dx = st.mean([s[0] for s in moving]) if moving else 0
    avg_dy = st.mean([s[1] for s in moving]) if moving else 0
    summary[name] = (dx, dy, avg_dx, avg_dy, len(rows))
    print(f"\n【{name}】prefix={pref} port={port} 帧数={len(rows)}")
    print(f"  起点 ({xs[0]}, {ys[0]}) → 终点 ({xs[-1]}, {ys[-1]})")
    print(f"  净位移 ΔX={dx:+d} ΔY={dy:+d} ΔZ={dz:+d} cm")
    print(f"  X范围 [{min(xs)}, {max(xs)}] 跨度 {max(xs)-min(xs)}")
    print(f"  Y范围 [{min(ys)}, {max(ys)}] 跨度 {max(ys)-min(ys)}")
    print(f"  移动帧 {len(moving)}/{len(steps)}  平均步进 ΔX={avg_dx:+.1f} ΔY={avg_dy:+.1f} cm/帧")

print("\n" + "=" * 78)
print("方向 → 坐标增量 汇总（用于定符号）")
print("=" * 78)
for name, (dx, dy, ax, ay, n) in summary.items():
    # 用净位移的符号判断主方向
    sx = "X+" if dx > 0 else ("X-" if dx < 0 else "X0")
    sy = "Y+" if dy > 0 else ("Y-" if dy < 0 else "Y0")
    print(f"  {name:10s}: 净ΔX={dx:+8d} 净ΔY={dy:+8d}  →  {sx} {sy}  (主增量={ 'X' if abs(dx)>abs(dy) else 'Y'})")
