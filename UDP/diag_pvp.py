"""诊断 PVP.pcapng prefix=5 传输层解码失败在哪一步。"""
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

pkts = read_pcapng(PCAP)
def ipstr(x): return ".".join(str(b) for b in x)

stage = collections.Counter()
hist = collections.Counter()
chan = collections.Counter()
sizes = collections.Counter()
samples_fail = []

for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17 or len(b) < 14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); d=ipstr(b[14+16:14+20]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound = not s.startswith(("192.168.","10.","172."))
    sizes[(inbound, len(pay)//50*50)] += 1
    try:
        outer_len = termination(pay)
    except Exception as e:
        stage["outer_fail"] += 1; continue
    try:
        o = BitReader(pay, outer_len)
        prefix = o.take(6)
        if prefix != 5:
            stage["prefix_mismatch"] += 1; continue
        inter = o.blob(outer_len - 6)
        inner_len = termination(inter)
        r = BitReader(inter, inner_len)
        word = r.take(32)
        history = (word & 15) + 1
        hist[history] += 1
        if history > 8:
            stage["history>8"] += 1
            if len(samples_fail)<5: samples_fail.append(("h>8",pay[:20].hex(),history,word))
            continue
        for _ in range(history): r.take(32)
        if r.take(1) != 0:
            r.bounded(1024)
            if r.take(1) != 0 and inbound:
                r.take(8)
        nb=0
        while r.p < r.n:
            control = r.take(1) != 0
            op = control and r.take(1) != 0
            cl = control and r.take(1) != 0
            if cl: r.bounded(15)
            r.take(1)
            reliable = r.take(1) != 0
            channel = r.packed()
            chan[channel] += 1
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
            nb += 1
        stage["ok"] += 1
    except Exception as e:
        stage["exc:"+type(e).__name__+":"+str(e)[:30]] += 1
        if len(samples_fail)<5: samples_fail.append(("exc",pay[:20].hex(),str(e)[:50],""))

print("总 prefix5 UDP 包")
print("\n=== 解码阶段 ===")
for k,v in stage.most_common(): print(f"  {k:40s} {v}")
print("\n=== history 分布 ===")
for k,v in sorted(hist.items()): print(f"  history={k}  {v}")
print("\n=== channel 分布 ===")
for k,v in chan.most_common(20): print(f"  ch={k}  {v}")
print("\n=== 包大小(入站=True) ===")
for k,v in sorted(sizes.items()): print(f"  {k}  {v}")
print("\n=== 失败样本 ===")
for s in samples_fail: print(" ",s)
