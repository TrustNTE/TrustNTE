"""分析 PVP.pcapng：统计 prefix / 端口 / 字段号分布，找请求(101)/结算(146)。"""
import struct, sys, collections

PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"
src = open(r"D:/TrustNTE/UDP/probe_xy.py", encoding="utf-8").read()
exec(src[:src.index("def main():")])  # 复用 BitReader / Transport / read_pcapng

pkts = read_pcapng(PCAP)
print("总包数", len(pkts))

flows = collections.Counter()   # (srcIp:sp -> dstIp:dp, prefix)
prefixes = collections.Counter()
udp_count = 0
samples = []

def ipstr(x): return ".".join(str(b) for b in x)

for b, ts in pkts:
    if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800: continue
    ihl = (b[14] & 15) * 4
    proto = b[14+9]
    if proto != 17 or len(b) < 14+ihl+8: continue
    srcip = ipstr(b[14+12:14+16]); dstip = ipstr(b[14+16:14+20])
    u = 14+ihl
    sp = (b[u]<<8)|b[u+1]; dp = (b[u+2]<<8)|b[u+3]
    ulen = (b[u+4]<<8)|b[u+5]
    pay = b[u+8:u+ulen]
    if not pay: continue
    udp_count += 1
    pfx = pay[0] & 0x3F
    prefixes[pfx] += 1
    flows[(f"{srcip}:{sp}", f"{dstip}:{dp}", pfx)] += 1
    if len(samples) < 8:
        samples.append((f"{srcip}:{sp}->{dstip}:{dp}", pfx, len(pay), pay[:16].hex()))

print("UDP包", udp_count)
print("\n=== prefix 分布 ===")
for p,c in prefixes.most_common(): print(f"  prefix={p:2d}  {c}")
print("\n=== top 流 (src->dst, prefix, 包数) ===")
for (s,d,p),c in flows.most_common(25): print(f"  {s:24s} -> {d:24s} p{p:2d}  {c}")
print("\n=== payload 样本 ===")
for s,p,l,h in samples: print(f"  {s} p{p} len={l} {h}")

# 对每个出现过的 prefix，用两种方向分别解字段，统计 field index
print("\n=== 字段号解析（按 prefix，假设 inbound=服务器->客户端）===")
def is_inbound(s):
    # 服务器端口通常 >1024 且固定；这里用 dst 端口小/常见客户端端口判断不准，先两边都试
    return None

# 找最可能的游戏流：包数最多的前几个 prefix
for pfx, cnt in prefixes.most_common(8):
    fieldc = collections.Counter()
    ok = 0
    for b, ts in pkts:
        if len(b) < 14 or ((b[12]<<8)|b[13]) != 0x0800: continue
        ihl = (b[14]&15)*4
        if b[14+9] != 17: continue
        u = 14+ihl
        ulen = (b[u+4]<<8)|b[u+5]
        pay = b[u+8:u+ulen]
        if not pay or (pay[0]&0x3F) != pfx: continue
        # 用 srcport==服务器 判 inbound：先按每个流试，简化为两种都跑
        sp = (b[u]<<8)|b[u+1]; dp=(b[u+2]<<8)|b[u+3]
        # 猜测：目的端口是客户端(大随机)，源端口是服务器；inbound=src port固定
        for inbound in (True, False):
            tr = Transport(pfx)
            before = len(tr.fields)
            try: tr.datagram(pay, inbound, ts)
            except Exception: pass
            if len(tr.fields) > before:
                ok += 1
                for f in tr.fields[before:]:
                    if isinstance(f[2], int): fieldc[f[2]] += 1
    top = fieldc.most_common(15)
    print(f"  prefix={pfx:2d} 解析出字段的包={ok}  字段号top: {top}")
