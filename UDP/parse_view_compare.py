# -*- coding: utf-8 -*-
"""解析 第一人称 / 第三人称 / 原地切换 三份 pcapng，输出 field87 坐标时间序列。
复用 probe_xy.py 已验证的 Transport/BitReader。只读 pcap，不改项目源码。
判定：坐标包是 OUT（src=本机端口, dst=服务器端口），inbound = (srcPort == serverPort)。
"""
import os, sys, struct, collections
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from probe_xy import read_pcapng, Transport

SCALE = 30.501754
OX = -398230.9
OY = -318230.9

FILES = [
    ("第三人称", "第三人称.pcapng"),
    ("第一人称", "第一人称.pcapng"),
    ("原地切换", "原地第三→第一→第三→第一.pcapng"),
]

def dec(raw, nb):
    """field87 动态位宽解码：w=(usedBits-41)/3, 三轴有符号 @ 8/8+w/8+2w。"""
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

def pick_indices(n, cap=70):
    if n <= cap:
        return list(range(n))
    idx = sorted(set([0, 1, 2] + [int(i * (n - 1) / (cap - 1)) for i in range(cap)] + [n - 2, n - 1]))
    return idx

def analyze(label, path):
    print("\n" + "=" * 78)
    print(f"### {label}  ({path})")
    udp = udp_of(path)
    print(f"UDP 包数: {len(udp)}")
    low = collections.Counter(dp for _, sp, dp, _ in udp if 10000 < dp < 40000)
    print("服务器端口候选(dest 低端口众数):", low.most_common(5))
    server = low.most_common(1)[0][0] if low else None
    prefixes = collections.Counter(pay[0] & 0x3f for pay, _, _, _ in udp)
    print("prefix 分布:", prefixes.most_common(6))

    best = None
    for prefix in [p for p, _ in prefixes.most_common(12)]:
        tr = Transport(prefix)
        for pay, sp, dp, ts in udp:
            if (pay[0] & 0x3f) != prefix:
                continue
            try:
                tr.datagram(pay, sp == server, ts)
            except Exception:
                pass
        rows = [f for f in tr.fields if f[2] == 87 and not f[1] and dec(f[3], f[4])]
        print(f"   prefix={prefix}: field87(OUT) 有效帧={len(rows)}")
        if best is None or len(rows) > len(best[1]):
            best = (prefix, rows)

    prefix, rows = best
    if not rows:
        print("  !! 没有解出坐标帧")
        return
    rows.sort(key=lambda f: f[0])
    t0 = rows[0][0]
    wdist = collections.Counter(dec(f[3], f[4])[3] for f in rows)
    print(f"锁定 prefix={prefix} server={server} 帧数={len(rows)} w分布={dict(wdist)}")
    print(f"时间跨度={(rows[-1][0]-t0)/1e6:.2f}s")

    # 全量跳变检测（相邻帧位移 > 8m）
    jumps = []
    prev = None
    for f in rows:
        x, y, z, w = dec(f[3], f[4])
        if prev and (abs(x - prev[0]) > 800 or abs(y - prev[1]) > 800 or abs(z - prev[2]) > 800):
            jumps.append(((f[0] - t0) / 1e6, prev, (x, y, z)))
        prev = (x, y, z)
    print(f"跳变点(相邻帧 |dx/dy/dz|>800cm): {len(jumps)} 处")
    for t, p, c in jumps[:20]:
        print(f"    t={t:6.2f}s  ({p[0]},{p[1]},{p[2]}) -> ({c[0]},{c[1]},{c[2]})  d=({c[0]-p[0]},{c[1]-p[1]},{c[2]-p[2]})")

    pick = pick_indices(len(rows))
    print("   t(s)      X        Y        Z      w     px      py")
    for i in pick:
        ts, inb, idx, raw, nb = rows[i]
        x, y, z, w = dec(raw, nb)
        px = (x - OX) / SCALE
        py = (y - OY) / SCALE
        print(f"  {(ts-t0)/1e6:6.2f} {x:8d} {y:8d} {z:8d} {w:3d} {px:7.0f} {py:7.0f}")

for label, name in FILES:
    path = os.path.join(HERE, name)
    if os.path.exists(path):
        analyze(label, path)
    else:
        print(f"### {label}: 文件不存在 {path}")
