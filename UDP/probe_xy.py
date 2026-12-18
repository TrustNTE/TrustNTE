"""离线探针：从 xy.pcapng 解析 UE 复制包，dump 所有 field 的原始 payload。
目标：在移动样本里找出随位移连续变化的字段（坐标候选）。
只读 pcap，不改游戏、不写项目代码。
"""
import struct, sys, collections

PCAP = r"D:/TrustNTE/UDP/xy.pcapng"

# ---------- pcapng ----------
def read_pcapng(path):
    d = open(path, "rb").read()
    off = 0
    pkts = []
    while off + 12 <= len(d):
        bt, bl = struct.unpack_from("<II", d, off)
        if bl < 12 or off + bl > len(d):
            break
        if bt == 6:  # Enhanced Packet Block
            iface, th, tl, cap, orig = struct.unpack_from("<IIIII", d, off + 8)
            ts = (th << 32) | tl
            pkts.append((d[off + 28:off + 28 + cap], ts))
        off += bl
    return pkts

# ---------- LSB-first bit reader (复刻 DpsBitReader) ----------
class BitReader:
    def __init__(self, data, nbits):
        self.d = data
        self.p = 0
        self.n = nbits
    def take(self, k):
        if k < 0 or k > 64 or self.p + k > self.n:
            raise ValueError(f"take {k} @ {self.p}/{self.n}")
        v = 0
        for i in range(k):
            b = self.p + i
            v |= ((self.d[b >> 3] >> (b & 7)) & 1) << i
        self.p += k
        return v
    def packed(self):
        v = 0
        for i in range(5):
            b = self.take(8)
            v |= (b >> 1) << (7 * i)
            if (b & 1) == 0:
                return v
        raise ValueError("packed unterminated")
    def packed64(self):
        v = 0
        for i in range(10):
            b = self.take(8)
            v |= (b >> 1) << (7 * i)
            if (b & 1) == 0:
                return v
        raise ValueError("packed64 unterminated")
    def bounded(self, mx):
        v = 0; mask = 1
        while v + mask < mx:
            v |= self.take(1) * mask
            mask <<= 1
        return v
    def blob(self, k):
        if k < 0 or self.p + k > self.n:
            raise ValueError(f"blob {k} @ {self.p}/{self.n}")
        out = bytearray((k + 7) // 8)
        for i in range(len(out)):
            out[i] = self.take(min(k - i * 8, 8))
        return bytes(out)
    def name(self):
        if self.take(1) == 1:
            return ("h", self.packed())
        # text: 32-bit len (signed), chars
        n = self.take(32)
        if n & 0x80000000:
            n = n - (1 << 32)
        cnt = abs(n)
        if n < 0:
            chars = [self.take(16) for _ in range(cnt)]
            s = "".join(chr(c) for c in chars[:-1])
        else:
            bs = self.blob(cnt * 8)
            s = bs[:-1].decode("ascii", "replace")
        num = self.take(32)
        return ("t", s, num)
    def string(self):
        n = self.take(32)
        if n & 0x80000000:
            n = n - (1 << 32)
        cnt = abs(n)
        if n < 0:
            chars = [self.take(16) for _ in range(cnt)]
            return "".join(chr(c) for c in chars[:-1])
        return self.blob(cnt * 8)[:-1].decode("ascii", "replace")
    def netobj(self, depth=0):
        if depth > 16:
            raise ValueError("netobj deep")
        guid = self.packed64()
        if guid == 1:
            flags = self.take(8)
            if flags & 1:
                self.netobj(depth + 1)
                self.string()
                if flags & 4:
                    self.take(32)
        return guid
    def spawn_vector(self):
        if self.take(1) == 0:
            return None
        if self.take(1) == 0:
            return [struct.unpack("<d", self.take(64).to_bytes(8, "little"))[0] for _ in range(3)]
        header = self.bounded(128)
        width = header & 63
        if width == 0:
            width = 64 if (header & 64) else 32
        vals = [self.take(width) for _ in range(3)]
        return ("q", width, vals)

# ---------- transport ----------
def termination(data):
    last = data[-1]
    if last == 0:
        raise ValueError("term 0")
    lz = 32 - last.bit_length() - 24
    return (len(data) - 1) * 8 + 7 - lz

class Transport:
    def __init__(self, prefix, channel=3, field_upper=219):
        self.prefix = prefix
        self.channel = channel
        self.field_upper = field_upper
        self.pending = [None, None]
        self.seen = [set(), set()]
        self.fields = []  # (ts, inbound, index, rawbytes, nbits)

    def datagram(self, data, inbound, ts):
        outer_len = termination(data)
        o = BitReader(data, outer_len)
        prefix = o.take(6)
        if prefix != self.prefix:
            return
        inter = o.blob(outer_len - 6)
        inner_len = termination(inter)
        r = BitReader(inter, inner_len)
        word = r.take(32)
        history = (word & 15) + 1
        if history > 8:
            return
        for _ in range(history):
            r.take(32)
        if r.take(1) != 0:
            r.bounded(1024)
            if r.take(1) != 0 and inbound:
                r.take(8)
        bunches = []
        while r.p < r.n:
            control = r.take(1) != 0
            op = control and r.take(1) != 0
            cl = control and r.take(1) != 0
            if cl:
                r.bounded(15)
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
            if op or reliable:
                r.name()
            bits = r.bounded(8192)
            payload = r.blob(bits)
            if channel == self.channel:
                bunches.append(dict(data=payload, bits=bits, seq=seq, rel=reliable,
                                    exp=exports, mmap=mustmap, open=op, partial=partial,
                                    init=initial, final=final, aux=aux))
        slot = 1 if inbound else 0
        for b in bunches:
            if b["rel"]:
                if b["seq"] in self.seen[slot]:
                    continue
                self.seen[slot].add(b["seq"])
            if not b["partial"]:
                if not b["exp"] and b["bits"] > 0:
                    self.message(b["data"], b["bits"], b["mmap"], b["open"], inbound, ts)
                continue
            if b["init"]:
                self.pending[slot] = dict(data=b"", bits=0, seq=b["seq"], rel=b["rel"], open=b["open"])
            pend = self.pending[slot]
            if pend is None:
                continue
            if not b["init"]:
                delta = (b["seq"] + 1024 - pend["seq"]) % 1024
                if pend["rel"] != b["rel"] or (delta != 1 and (b["rel"] or delta != 0)):
                    self.pending[slot] = None
                    continue
            if not b["exp"]:
                pend["data"] += b["data"]
                pend["bits"] += b["bits"]
            pend["seq"] = b["seq"]
            if b["final"]:
                self.pending[slot] = None
                if pend["bits"] > 0:
                    self.message(pend["data"], pend["bits"], b["mmap"], pend["open"], inbound, ts)
            else:
                self.pending[slot] = pend

    def message(self, data, bits, mustmap, open_, inbound, ts):
        r = BitReader(data, bits)
        if mustmap:
            if not inbound:
                return
            n = r.take(16)
            for _ in range(n):
                r.packed64()
        if open_:
            guid = r.netobj()
            if guid != 0 and (guid & 1) == 0:
                r.netobj(); r.netobj()
                sv = r.spawn_vector()
                self.fields.append((ts, inbound, "SPAWN", sv, 0))
                if r.take(1) != 0:
                    for _ in range(3):
                        if r.take(1) != 0:
                            r.take(16)
                r.spawn_vector()
                r.spawn_vector()
        while r.p < r.n:
            layout = r.take(1) != 0
            actor = r.take(1) != 0
            deleted = False
            if not actor:
                r.netobj()
                if inbound and r.take(1) == 0:
                    deleted = r.take(1) != 0
                    if deleted:
                        r.take(8)
                    else:
                        deleted = r.netobj() == 0
                        if not deleted and r.take(1) == 0:
                            r.netobj()
            count = 0 if deleted else r.packed()
            payload = r.blob(count)
            if not actor or layout or deleted:
                continue
            f = BitReader(payload, count)
            while f.p < f.n:
                index = f.bounded(self.field_upper)
                rawbits = f.packed()
                raw = f.blob(rawbits)
                self.fields.append((ts, inbound, index, raw, rawbits))

def main():
    prefix = int(sys.argv[1]) if len(sys.argv) > 1 else 8
    pkts = read_pcapng(PCAP)
    tr = Transport(prefix)
    for b, pkt_ts in pkts:
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        ulen = (b[u + 4] << 8) | b[u + 5]
        pay = b[u + 8:u + ulen]
        if not pay:
            continue
        sp = (b[u] << 8) | b[u + 1]
        dp = (b[u + 2] << 8) | b[u + 3]
        ts = pkt_ts
        if (pay[0] & 0x3f) != prefix:
            continue
        inbound = dp == 64143  # dst is local game port
        try:
            tr.datagram(pay, inbound, ts)
        except Exception:
            pass

    print(f"prefix={prefix} fields={len(tr.fields)}")
    idx = collections.Counter((f[1], f[2] if isinstance(f[2], int) else f[2]) for f in tr.fields)
    print("=== field index x direction ===")
    for (inb, i), c in idx.most_common(40):
        print(f"  {'IN ' if inb else 'OUT'} field {i}: {c}")

    # dump 出站高频字段的字节 + 数值解释，按顺序看差分
    target = [87, 88] if len(sys.argv) < 3 else [int(x) for x in sys.argv[2].split(",")]
    print(f"\n=== OUT fields {target} (first 30 each) ===")
    for tgt in target:
        rows = [f for f in tr.fields if f[2] == tgt and not f[1]]
        print(f"-- field {tgt}: {len(rows)} rows --")
        for ts, inb, idx_, raw, nb in rows[:30]:
            hexs = raw.hex()
            fl = struct.unpack("<f", raw[:4])[0] if len(raw) >= 4 else 0
            i32 = struct.unpack("<i", raw[:4])[0] if len(raw) >= 4 else 0
            print(f"  ts={ts} bits={nb:3d} len={len(raw):2d} f32={fl:12.4f} i32={i32:12d} hex={hexs}")

if __name__ == "__main__":
    main()
