"""在 PVP 入站字段里反查符合伤害结构的字段号：@81 int32负值 + @52 float HP。"""
import struct, collections
PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"

src = open(r"D:/TrustNTE/UDP/probe_xy.py", encoding="utf-8").read()
code = src[:src.index("def main():")]
ns = {}
exec(code, ns)
BitReader = ns["BitReader"]

def read_pcapng(path):
    d = open(path, "rb").read(); off = 0; pkts = []
    while off + 12 <= len(d):
        bt, bl = struct.unpack_from("<II", d, off)
        if bl < 12 or off + bl > len(d): break
        if bt == 6:
            iface, th, tl, cap, orig = struct.unpack_from("<IIIII", d, off + 8)
            ts = (th << 32) | tl
            pkts.append((d[off + 28:off + 28 + cap], ts))
        off += bl
    return pkts

def termination(data):
    last = data[-1]
    if last == 0: raise ValueError
    lz = 32 - last.bit_length() - 24
    return (len(data) - 1) * 8 + 7 - lz

def parse_fields(pay, inbound, upper=219):
    out = []
    try:
        outer_len = termination(pay)
        o = BitReader(pay, outer_len)
        prefix = o.take(6)
        inter = o.blob(outer_len - 6)
        inner_len = termination(inter)
        r = BitReader(inter, inner_len)
        word = r.take(32)
        history = (word & 15) + 1
        if history > 8: return out
        for _ in range(history): r.take(32)
        if r.take(1) != 0:
            r.bounded(1024)
            if r.take(1) != 0 and inbound: r.take(8)
        while r.p < r.n:
            control = r.take(1) != 0
            op = control and r.take(1) != 0
            cl = control and r.take(1) != 0
            if cl: r.bounded(15)
            r.take(1)
            reliable = r.take(1) != 0
            channel = r.packed()
            exports = r.take(1) != 0
            mustmap = r.take(1) != 0
            partial = r.take(1) != 0
            seq = r.bounded(1024) if reliable else (word >> 18)
            initial = partial and r.take(1) != 0
            aux = partial and r.take(1) != 0
            final = partial and r.take(1) != 0
            if op or reliable: r.name()
            bits = r.bounded(8192)
            payload = r.blob(bits)
            if not mustmap and bits > 0 and not partial:
                f = BitReader(payload, bits)
                while f.p < f.n:
                    index = f.bounded(upper)
                    rb = f.packed()
                    raw = f.blob(rb)
                    out.append((channel, index, raw))
    except Exception:
        pass
    return out

pkts = read_pcapng(PCAP)
def ipstr(x): return ".".join(str(b) for b in x)

# 入站字段里找 @81 负 int32 伤害候选，扫多个偏移组合
cand = collections.Counter()
cand_detail = collections.defaultdict(list)
rawlen = collections.Counter()

for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17 or len(b) < 14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound = not s.startswith(("192.168.","10.","172."))
    if not inbound: continue
    for ch, idx, raw in parse_fields(pay, inbound):
        rawlen[(idx, len(raw))] += 1
        if len(raw) < 90: continue
        dmg = struct.unpack_from("<i", raw, 81)[0]
        hp = struct.unpack_from("<f", raw, 52)[0]
        if dmg < 0 and 0 < -dmg < 100_000_000 and (hp == 0 or (hp >= 0 and hp < 1e7)):
            cand[(idx,ch)] += 1
            if len(cand_detail[(idx,ch)])<3:
                cand_detail[(idx,ch)].append((-dmg, hp, raw.hex()[:40]))

print("=== 符合 @81伤害/@52HP 结构的入站字段 (idx,ch) ===")
for k,v in cand.most_common(30): print(f"  {k}  命中={v}  样本={cand_detail[k][:2]}")
if not cand: print("  无 —— 试试扫描任意偏移的负 int32")

# 放宽：扫所有入站字段 raw 里，任意 4 字节位置出现合理负伤害(-1~-1e6)
print("\n=== 入站字段 raw 长度分布 top30 ===")
for k,v in sorted(rawlen.items(), key=lambda x:-x[1])[:30]: print(f"  idx={k[0]:4d} len={k[1]:4d}  {v}")
