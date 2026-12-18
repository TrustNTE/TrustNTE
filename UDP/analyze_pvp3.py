"""分析真正的 PVP.pcapng（不复用会覆盖 PCAP 常量的旧脚本）。"""
import struct, collections
PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"

# 内联最小 BitReader / Transport，避免旧脚本覆盖常量
src = open(r"D:/TrustNTE/UDP/probe_xy.py", encoding="utf-8").read()
code = src[:src.index("def main():")]
code = code.replace('PCAP = r"D:/TrustNTE/UDP/xy.pcapng"', 'PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"')
ns = {}
exec(code, ns)
BitReader = ns["BitReader"]; Transport = ns["Transport"]; read_pcapng = ns["read_pcapng"]

pkts = read_pcapng(PCAP)
print("总包数", len(pkts))
def ipstr(x): return ".".join(str(b) for b in x)

flows = collections.Counter(); prefixes = collections.Counter(); samples=[]
parsed=[]
for b, ts in pkts:
    if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
    ihl = (b[14]&15)*4
    if b[14+9] != 17 or len(b) < 14+ihl+8: continue
    srcip=ipstr(b[14+12:14+16]); dstip=ipstr(b[14+16:14+20])
    u=14+ihl; sp=(b[u]<<8)|b[u+1]; dp=(b[u+2]<<8)|b[u+3]
    ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay: continue
    prefixes[pay[0]&0x3F]+=1
    flows[(f"{srcip}:{sp}", f"{dstip}:{dp}", pay[0]&0x3F)]+=1
    if len(samples)<10: samples.append((f"{srcip}:{sp}->{dstip}:{dp}", pay[0]&0x3F, len(pay), pay[:16].hex()))
    parsed.append((pay, ts, srcip, sp, dstip, dp))

print("UDP包", len(parsed))
print("\n=== prefix 分布 ===")
for p,c in prefixes.most_common(): print(f"  prefix={p:2d}  {c}")
print("\n=== top 流 ===")
for (s,d,p),c in flows.most_common(20): print(f"  {s:24s} -> {d:24s} p{p:2d}  {c}")
print("\n=== payload 样本 ===")
for s,p,l,h in samples: print(f"  {s} p{p} len={l} {h}")

# 识别游戏服务器：包数最多的公网 IP（排除局域网/广播）
pub = collections.Counter()
for (s,d,p),c in flows.items():
    for endpoint in (s,d):
        ip = endpoint.split(":")[0]
        if ip.startswith(("192.168.","10.","172.","255.","0.")): continue
        pub[ip]+=c
print("\n=== 公网服务器 IP ===")
for ip,c in pub.most_common(10): print(f"  {ip}  包数={c}")

# 对每个 prefix，按方向解字段
print("\n=== 字段解析（每 prefix，配置 channel3/upper219）===")
for pfx, cnt in prefixes.most_common(8):
    dirs = {True:collections.Counter(), False:collections.Counter()}
    okc = {True:0, False:0}
    for pay, ts, sip, sp, dip, dp in parsed:
        if (pay[0]&0x3F)!=pfx: continue
        inbound = not sip.startswith(("192.168.","10.","172."))
        tr=Transport(pfx); before=len(tr.fields)
        try: tr.datagram(pay, inbound, ts)
        except Exception: pass
        nf=tr.fields[before:]
        if nf: okc[inbound]+=1
        for f in nf:
            if isinstance(f[2],int): dirs[inbound][f[2]]+=1
    print(f"  prefix={pfx:2d}: in字段={dirs[True].most_common(12)} out字段={dirs[False].most_common(12)} (解出包 in={okc[True]} out={okc[False]})")

# 全参数扫 101/146
print("\n=== 全 prefix×upper×channel 扫 field 101/146 ===")
found=False
for pfx in [p for p,c in prefixes.most_common(6)]:
    for upper in (219,256,128,1024,512,64):
        for channel in (1,2,3,4,5):
            hits=collections.Counter()
            for pay,ts,sip,sp,dip,dp in parsed:
                if (pay[0]&0x3F)!=pfx: continue
                inbound = not sip.startswith(("192.168.","10.","172."))
                tr=Transport(pfx,channel=channel,field_upper=upper); before=len(tr.fields)
                try: tr.datagram(pay,inbound,ts)
                except Exception: continue
                for f in tr.fields[before:]:
                    if isinstance(f[2],int): hits[f[2]]+=1
            if 101 in hits or 146 in hits:
                found=True
                print(f"  p{pfx} upper={upper} ch={channel}: 101={hits.get(101,0)} 146={hits.get(146,0)} top={hits.most_common(8)}")
if not found: print("  无任何组合解出 101/146")
