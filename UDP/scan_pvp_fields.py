"""用正确 channel 重新解 PVP 字段，找请求/结算字段号。"""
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
    if last == 0: raise ValueError("term 0")
    lz = 32 - last.bit_length() - 24
    return (len(data) - 1) * 8 + 7 - lz

def parse_datagram(pay, inbound, target_channels, upper=219):
    """返回 [(channel, index, rawbits, rawbytes)]"""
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
            if channel not in target_channels: continue
            if not mustmap and bits > 0 and not partial:
                f = BitReader(payload, bits)
                while f.p < f.n:
                    index = f.bounded(upper)
                    rb = f.packed()
                    raw = f.blob(rb)
                    out.append((channel, index, rb, raw))
    except Exception:
        pass
    return out

pkts = read_pcapng(PCAP)
def ipstr(x): return ".".join(str(b) for b in x)

# 全 channel 扫字段号（按方向分开）
out_fields = collections.Counter()
in_fields = collections.Counter()
ch_out = collections.Counter()
ch_in = collections.Counter()
all_fields = []

for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17 or len(b) < 14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound = not s.startswith(("192.168.","10.","172."))
    fs = parse_datagram(pay, inbound, range(0,64))
    for ch, idx, rb, raw in fs:
        (in_fields if inbound else out_fields)[idx] += 1
        (ch_in if inbound else ch_out)[ch] += 1
        all_fields.append((inbound, ch, idx, rb, raw, ts))

print("=== 出站字段号 top40 ===")
for k,v in out_fields.most_common(40): print(f"  field {k:4d}  {v}")
print("\n=== 入站字段号 top40 ===")
for k,v in in_fields.most_common(40): print(f"  field {k:4d}  {v}")
print("\n=== 出站 channel 字段数 ===")
for k,v in ch_out.most_common(): print(f"  ch={k:3d}  {v}")
print("\n=== 入站 channel 字段数 ===")
for k,v in ch_in.most_common(): print(f"  ch={k:3d}  {v}")
print("\n=== 特定字段 101/146 ===")
print("  101 out=",out_fields.get(101,0)," in=",in_fields.get(101,0))
print("  146 out=",out_fields.get(146,0)," in=",in_fields.get(146,0))
print("\n总字段",len(all_fields)," 出站",sum(out_fields.values())," 入站",sum(in_fields.values()))
