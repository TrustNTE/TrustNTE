"""Deep dive PVP 入站大包(len>500)：dump字段结构 + 暴力搜伤害字节模式。"""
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
        off += l
    return pkts

def termination(data):
    last = data[-1]
    if last == 0: raise ValueError
    lz = 32 - last.bit_length() - 24
    return (len(data) - 1) * 8 + 7 - lz

def parse_bunches(pay, inbound):
    """返回所有 bunch 的 (channel,bits,payload) 不论 channel。"""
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
            out.append((channel,bits,payload,mustmap,partial,op,reliable))
    except Exception as e:
        return [("ERR",str(e)[:40],b"",0,0,0,0)]
    return out

d = open(PCAP, "rb").read(); off = 0; pkts = []
while off + 12 <= len(d):
    bt, bl = struct.unpack_from("<II", d, off)
    if bl < 12 or off + bl > len(d): break
    if bt == 6:
        iface, th, tl, cap, orig = struct.unpack_from("<IIIII", d, off + 8)
        ts = (th << 32) | tl
        pkts.append((d[off + 28:off + 28 + cap], ts))
    off += bl

def ipstr(x): return ".".join(str(b) for b in x)

bigs=[]
for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17 or len(b) < 14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound = not s.startswith(("192.168.","10.","172."))
    if inbound and len(pay)>500: bigs.append((pay,inbound,ts))

print("入站大包(>500)数:",len(bigs))
if bigs:
    pay,inb,ts=bigs[0]
    print("\n=== 第一个大包 len=",len(pay)," ===")
    print("hex前96:",pay[:96].hex())
    bunches=parse_bunches(pay,inb)
    print("bunch数:",len(bunches))
    for i,(ch,bits,payload,mm,partial,op,rel) in enumerate(bunches[:20]):
        if ch=="ERR": print("  ERR",bits); continue
        print(f"  bunch{i}: ch={ch} bits={bits} bytes={len(payload)} mm={mm} partial={partial} op={op} rel={rel} hex={payload[:24].hex()}")

# 暴力扫所有入站大包原始 payload：找 @任意偏移 int32负值(1~1e6) 且 附近8~40字节有 float HP
print("\n=== 暴力搜大包 payload 里的伤害模式 ===")
pat=collections.Counter()
examples={}
for pay,inb,ts in bigs:
    for off2 in range(0, len(pay)-8):
        v=struct.unpack_from("<i",pay,off2)[0]
        if v<=-1 and -v<=1_000_000:
            # 附近找 float HP
            for doff in (-29,-25,-20,-16,-12,-8,8,12,16,20,29):
                p=off2+doff
                if 0<=p<=len(pay)-4:
                    hp=struct.unpack_from("<f",pay,p)[0]
                    if 0<=hp<1e6 or hp==0:
                        pat[(off2,doff)]+=1
                        if (off2,doff) not in examples:
                            examples[(off2,doff)]=(-v,hp,off2,p)
                        break
for k,v in pat.most_common(20):
    print(f"  dmgOff={k[0]:4d} hpDelta={k[1]:4d}  次数={v}  样本={examples[k]}")
if not pat: print("  大包 payload 里没有发现 负int32+floatHP 组合")
