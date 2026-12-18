"""看PVP抓包时间线上包大小/字段 activity，判断是否有战斗爆发段。"""
import struct, collections
PCAP = r"D:/TrustNTE/UDP/PVP.pcapng"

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

def ipstr(x): return ".".join(str(b) for b in x)

pkts=read_pcapng(PCAP)
if not pkts: 
    print("空"); raise SystemExit
t0=pkts[0][1]
# 每秒统计 prefix5 包数/入站大包数
per=collections.defaultdict(lambda:[0,0,0,0])
for b,ts in pkts:
    sec=(ts-t0)//1_000_000
    if sec<0: sec=0
    if len(b)<14 or ((b[12]<<8)|b[13])!=0x0800: continue
    ihl=(b[14]&15)*4
    if b[14+9]!=17 or len(b)<14+ihl+8: continue
    s=ipstr(b[14+12:14+16]); u=14+ihl
    sp=(b[u]<<8)|b[u+1]; ul=(b[u+4]<<8)|b[u+5]; pay=b[u+8:u+ul]
    if not pay or (pay[0]&0x3F)!=5: continue
    inbound=not s.startswith(("192.168.","10.","172."))
    per[sec][0]+=1
    if inbound and len(pay)>200: per[sec][1]+=1
    if inbound and len(pay)>500: per[sec][2]+=1
    per[sec][3]=max(per[sec][3],len(pay))

print("抓包时长秒:",max(per.keys()))
print("=== 每秒: 总包/入站>200/入站>500/最大len (每秒一行, 取活跃段) ===")
secs=sorted(per.keys())
# 压缩输出：只显示 per[sec][0]>5 的
shown=0
for sec in secs:
    t=per[sec]
    if t[0]>20:
        print(f"  t+{sec:3d}s  total={t[0]:4d}  in>200={t[1]:3d}  in>500={t[2]:3d}  maxlen={t[3]}")
        shown+=1
        if shown>60: 
            print("  ...(省略)"); break
