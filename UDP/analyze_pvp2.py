"""PVP 深度分析：按方向统计字段号、包长、尝试多种 field_upper/channel 找伤害字段。"""
import struct, collections
PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"
src = open(r"D:/TrustNTE/UDP/probe_xy.py", encoding="utf-8").read()
exec(src[:src.index("def main():")])

pkts = read_pcapng(PCAP)
def ipstr(x): return ".".join(str(b) for b in x)

# 按方向分开解析（inbound = 服务器->客户端）
flows = {}
for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17: continue
    srcip=ipstr(b[14+12:14+16]); dstip=ipstr(b[14+16:14+20])
    u=14+ihl; sp=(b[u]<<8)|b[u+1]; dp=(b[u+2]<<8)|b[u+3]
    ulen=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ulen]
    if not pay or (pay[0]&0x3F)!=8: continue
    if "82.157" in srcip: inbound=True
    elif "82.157" in dstip: inbound=False
    else: continue
    flows.setdefault(inbound, []).append((pay, ts, sp, dp))

print("=== 方向包数 ===")
for k,v in flows.items(): print(" inbound" if k else " outbound", len(v), "包长top", collections.Counter(len(x[0]) for x in v).most_common(10))

# 各方向字段号分布（用当前配置 prefix8/channel3/upper219）
for inbound, items in flows.items():
    fc = collections.Counter(); sizes=collections.Counter()
    for pay, ts, sp, dp in items:
        tr = Transport(8)
        before=len(tr.fields)
        try: tr.datagram(pay, inbound, ts)
        except Exception: pass
        newf = tr.fields[before:]
        for f in newf:
            if isinstance(f[2],int): fc[f[2]]+=1; sizes[f[2]]=max(sizes.get(f[2],0), f[4])
    print(f"\n=== {'inbound(服务器->客户端)' if inbound else 'outbound(客户端->服务器)'} 字段号 ===")
    for idx,c in fc.most_common(30): print(f"  field={idx:4d}  次数={c:4d}  rawbits最大={sizes.get(idx,0)}")

# 尝试不同 field_upper / channel 组合，看能否解出 101/146
print("\n=== 多参数扫描找 field 101/146 ===")
for upper in (219, 256, 128, 1024, 512, 64):
    for channel in (1,2,3,4,5):
        hits = collections.Counter(); err=0
        for inbound, items in flows.items():
            for pay, ts, sp, dp in items:
                tr = Transport(8, channel=channel, field_upper=upper)
                before=len(tr.fields)
                try: tr.datagram(pay, inbound, ts)
                except Exception: err+=1; continue
                for f in tr.fields[before:]:
                    if isinstance(f[2],int): hits[f[2]]+=1
        if 101 in hits or 146 in hits:
            print(f"  upper={upper} ch={channel}: 101={hits.get(101,0)} 146={hits.get(146,0)}  err={err}  top={hits.most_common(8)}")
print("（以上没输出=没有任何参数组合能解出 101/146）")
