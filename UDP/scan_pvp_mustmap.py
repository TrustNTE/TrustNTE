"""正确解析 mustmap bunch（跳过GUID表后读fields），在PVP里找伤害字段。"""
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
    """完整复刻 Transport.message：处理 mustmap，返回 (channel,index,raw)。"""
    out=[]
    try:
        outer_len = termination(pay)
        o = BitReader(pay, outer_len)
        prefix = o.take(6)
        inter = o.blob(outer_len - 6)
        inner_len = termination(inter)
        r = BitReader(inter, inner_len)
        word = r.take(32)
        history = (word & 15) + 1
        if history>8: return out
        for _ in range(history): r.take(32)
        if r.take(1)!=0:
            r.bounded(1024)
            if r.take(1)!=0 and inbound: r.take(8)
        while r.p<r.n:
            control=r.take(1)!=0
            op=control and r.take(1)!=0
            cl=control and r.take(1)!=0
            if cl: r.bounded(15)
            r.take(1)
            reliable=r.take(1)!=0
            channel=r.packed()
            exports=r.take(1)!=0
            mustmap=r.take(1)!=0
            partial=r.take(1)!=0
            seq=r.bounded(1024) if reliable else (word>>18)
            initial=partial and r.take(1)!=0
            aux=partial and r.take(1)!=0
            final=partial and r.take(1)!=0
            if op or reliable: r.name()
            bits=r.bounded(8192)
            payload=r.blob(bits)
            if not partial and bits>0:
                # 复刻 message()
                m=BitReader(payload,bits)
                if mustmap:
                    if not inbound: continue
                    n=m.take(16)
                    for _ in range(n): m.packed64()
                # 不做 open 处理（先简化）
                while m.p<m.n:
                    layout=m.take(1)!=0
                    actor=m.take(1)!=0
                    deleted=False
                    if not actor:
                        m.netobj()
                        if inbound and m.take(1)==0:
                            deleted=m.take(1)!=0
                            if deleted: m.take(8)
                            else:
                                deleted=m.netobj()==0
                                if not deleted and m.take(1)==0: m.netobj()
                    count=0 if deleted else m.packed()
                    p=m.blob(count)
                    if not actor or layout or deleted: continue
                    f=BitReader(p,count)
                    while f.p<f.n:
                        index=f.bounded(upper)
                        rb=f.packed()
                        raw=f.blob(rb)
                        out.append((channel,index,raw))
    except Exception:
        pass
    return out

pkts=read_pcapng(PCAP)
def ipstr(x): return ".".join(str(b) for b in x)

out_fields=collections.Counter(); in_fields=collections.Counter()
dmg_cand=collections.Counter(); dmg_ex={}
rawlen=collections.Counter()

for b,ts in pkts:
    if len(b)<14 or ((b[12]<<8)|b[13])!=0x0800: continue
    ihl=(b[14]&15)*4
    if b[14+9]!=17 or len(b)<14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound=not s.startswith(("192.168.","10.","172."))
    for ch,idx,raw in parse_fields(pay,inbound):
        (in_fields if inbound else out_fields)[idx]+=1
        rawlen[(idx,len(raw) if isinstance(raw,bytes) else -1)]+=1
        if not isinstance(raw,bytes) or len(raw)<90 or not inbound: continue
        dmg=struct.unpack_from("<i",raw,81)[0]
        hp=struct.unpack_from("<f",raw,52)[0]
        if dmg<0 and 0<-dmg<1e8 and (hp==0 or (0<=hp<1e7)):
            dmg_cand[(idx,ch)]+=1
            if (idx,ch) not in dmg_ex: dmg_ex[(idx,ch)]=(-dmg,hp,raw.hex()[:50])

print("=== 出站字段 top30 ===")
for k,v in out_fields.most_common(30): print(f"  field {k:4d}  {v}")
print("\n=== 入站字段 top30 ===")
for k,v in in_fields.most_common(30): print(f"  field {k:4d}  {v}")
print("\n=== 101/146 ===")
print("  101 out=",out_fields.get(101,0)," in=",in_fields.get(101,0),
      " 146 out=",out_fields.get(146,0)," in=",in_fields.get(146,0))
print("\n=== 伤害结构候选 (idx,ch) ===")
for k,v in dmg_cand.most_common(20): print(f"  {k}  次数={v}  样本={dmg_ex[k]}")
if not dmg_cand: print("  无")
print("\n=== 入站字段raw长度 top20 ===")
for k,v in sorted([x for x in rawlen.items() if x[0][0] in in_fields], key=lambda x:-x[1])[:20]: print(f"  idx={k[0]:4d} len={k[1]:4d} {v}")
