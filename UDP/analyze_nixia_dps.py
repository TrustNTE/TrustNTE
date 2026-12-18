"""离线解析 NIXIA.pcapng 的 DPS 数据（复刻 LocalV2 传输层 + 标定 codec）。
只读 pcap，不改项目数据；结果打印到 stdout。
"""
import struct, sys, collections

PCAP = r"D:/TrustNTE/UDP/NIXIA.pcapng"


def read_pcapng(path):
    d = open(path, "rb").read()
    off = 0
    pkts = []
    while off + 12 <= len(d):
        bt, bl = struct.unpack_from("<II", d, off)
        if bl < 12 or off + bl > len(d):
            break
        if bt == 6:
            cap = struct.unpack_from("<I", d, off + 20)[0]
            th, tl = struct.unpack_from("<II", d, off + 12)
            pkts.append((d[off + 28:off + 28 + cap], (th << 32) | tl))
        off += bl
    return pkts


class BitReader:
    def __init__(self, data, nbits):
        self.d = data
        self.p = 0
        self.n = nbits
        self.failed = nbits < 0 or nbits > len(data) * 8

    def take(self, k):
        if k < 0 or k > 64 or self.p + k > self.n:
            self.failed = True
            return 0
        v = 0
        for i in range(k):
            b = self.p + i
            v |= ((self.d[b >> 3] >> (b & 7)) & 1) << i
        self.p += k
        return v

    def bytes(self, k):
        if k < 0 or k > (self.n - self.p) // 8:
            self.failed = True
            return b""
        out = bytearray(k)
        for i in range(k):
            out[i] = self.take(8)
        return bytes(out)

    def blob(self, k):
        if k < 0 or self.p + k > self.n:
            self.failed = True
            return b""
        out = bytearray((k + 7) // 8)
        for i in range(len(out)):
            out[i] = self.take(min(k - i * 8, 8))
        return bytes(out)

    def count(self, bits, minbits):
        c = self.take(bits)
        if self.failed:
            return 0
        if c > 1024 or c * minbits > self.n - self.p:
            self.failed = True
            return 0
        return c

    def present(self):
        if self.take(1) == 0:
            self.failed = True

    def string(self):
        n = self.take(32)
        if n & 0x80000000:
            n -= 1 << 32
        if self.failed:
            return ""
        c = abs(n)
        if c == 0:
            return ""
        if c > 4096:
            self.failed = True
            return ""
        if n < 0:
            chars = [chr(self.take(16)) for _ in range(c)]
            return "".join(chars[:-1])
        bs = self.bytes(c)
        if not bs:
            return ""
        return bs[:-1].decode("ascii", "replace")

    def packed(self):
        v = 0
        for i in range(5):
            b = self.take(8)
            if self.failed:
                return 0
            v |= (b >> 1) << (7 * i)
            if (b & 1) == 0:
                return v
        self.failed = True
        return 0

    def packed64(self):
        v = 0
        for i in range(10):
            b = self.take(8)
            if self.failed:
                return 0
            v |= (b >> 1) << (7 * i)
            if (b & 1) == 0:
                return v
        self.failed = True
        return 0

    def bounded(self, mx):
        v = 0
        mask = 1
        while v + mask < mx:
            if self.failed:
                return 0
            if self.take(1):
                v |= mask
            mask <<= 1
        return v

    def name(self):
        if self.take(1) == 1:
            return ("h", self.packed(), 0)
        s = self.string()
        num = self.take(32)
        return ("t", s, num)

    def actor(self):
        flags = self.take(3)
        if self.failed:
            return None
        if flags & 1:
            nm = self.name()
            return {"flags": flags, "name": nm, "fields": []}
        fields = []
        for off in (0, 4, 8, 12, 20, 24, 16):
            fields.append((off, self.take(32)))
        if flags & 2:
            fields.append((36, self.take(32)))
        return {"flags": flags, "name": None, "fields": sorted(fields)}


def read_wrappers(r):
    n = r.count(32, 40)
    if r.failed:
        return None
    out = []
    for _ in range(n):
        tag = r.take(8)
        if 36 <= tag <= 38:
            r.name()
        if tag in (35, 37):
            r.failed = True
            return None
        ln = r.take(32)
        if r.failed or ln > 1 << 20:
            r.failed = True
            return None
        out.append((tag, r.bytes(ln)))
    return out


def read_compact(r):
    flags = r.take(4)
    if flags & 2:
        r.take(16)
    eff = r.take(32) if (flags & 4) else None
    if flags & 8:
        r.take(16)
    return eff


def actor_id(a):
    if a is None:
        return 0
    nm = a["name"]
    if nm:
        kind, v, num = nm
        if kind == "t":
            try:
                return int(v)
            except ValueError:
                return num
        return num or (v or 0)
    return 0


def decode_request(payload, bits, effects):
    r = BitReader(payload, bits)
    r.present()
    header = read_wrappers(r)
    if r.failed or header is None or len(header) != 4:
        return
    if header[1][0] != 7 or len(header[1][1]) < 8:
        return
    message = int.from_bytes(header[1][1][:8], "little", signed=True)
    r.present()
    cnt = r.count(16, 8)
    if r.failed:
        return
    for _ in range(cnt):
        tag = r.take(8)
        if tag not in (7, 6):
            return
        read_wrappers(r)
        read_wrappers(r)
        if r.failed:
            return
        if r.take(64) != (message & 0xFFFFFFFFFFFFFFFF):
            return
        r.actor()
        r.actor()
        eff = read_compact(r)
        if r.failed:
            return
        if eff:
            effects[message] = eff


def decode_settlement(payload, bits, effects, ts):
    if len(payload) < 85:
        return None
    r = BitReader(payload, bits)
    r.present()
    message = r.take(64)
    src = r.actor()
    if r.failed:
        return None
    sid = actor_id(src)
    hp = struct.unpack_from("<f", payload, 52)[0]
    raw = struct.unpack_from("<i", payload, 81)[0]
    dmg = -raw
    if raw >= 0 or dmg > 100_000_000 or not (hp == hp) or hp in (float("inf"), float("-inf")) or hp < 0:
        return None
    msg_signed = message & 0xFFFFFFFFFFFFFFFF
    if msg_signed >= 1 << 63:
        msg_signed -= 1 << 64
    eff = effects.get(msg_signed, effects.get(message))
    return (ts, sid, dmg, hp, eff, msg_signed, src)


class Transport:
    def __init__(self, prefix, channel=3, field_upper=219):
        self.prefix = prefix
        self.channel = channel
        self.field_upper = field_upper
        self.pending = [None, None]
        self.seen = [dict(), dict()]
        self.fields = []

    def datagram(self, data, inbound, ts):
        if not data or data[-1] == 0:
            return
        last = data[-1]
        lz = 32 - last.bit_length() - 24
        outer_len = (len(data) - 1) * 8 + 7 - lz
        o = BitReader(data, outer_len)
        prefix = o.take(6)
        if o.failed or prefix != self.prefix:
            return
        inter = o.blob(outer_len - 6)
        if o.failed or not inter or inter[-1] == 0:
            return
        il = inter[-1]
        lz = 32 - il.bit_length() - 24
        inner_len = (len(inter) - 1) * 8 + 7 - lz
        if inner_len < 32:
            return
        r = BitReader(inter, inner_len)
        word = r.take(32)
        history = (word & 15) + 1
        if history > 8:
            return
        for _ in range(history):
            r.take(32)
        if r.failed:
            return
        if r.take(1) != 0:
            r.bounded(1024)
            if r.take(1) != 0 and inbound:
                r.take(8)
        if r.failed:
            return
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
            if r.failed:
                return
            if op or reliable:
                r.name()
                if r.failed:
                    return
            bits = r.bounded(8192)
            payload = r.blob(bits)
            if r.failed:
                return
            if channel == self.channel:
                bunches.append(dict(data=payload, bits=bits, seq=seq, rel=reliable,
                                    exp=exports, mmap=mustmap, open=op, partial=partial,
                                    init=initial, final=final, aux=aux))
        slot = 1 if inbound else 0
        for b in bunches:
            if b["rel"]:
                if b["seq"] in self.seen[slot]:
                    continue
                self.seen[slot][b["seq"]] = 1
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
                mod = 1024 if b["rel"] else 16384
                delta = (b["seq"] + mod - pend["seq"]) % mod
                if pend["rel"] != b["rel"] or (delta != 1 and (b["rel"] or delta != 0)):
                    self.pending[slot] = None
                    continue
            if not b["exp"]:
                if not b["final"] and not b["aux"] and b["bits"] % 8 != 0:
                    self.pending[slot] = None
                    continue
                # bit-level append
                old = pend["data"]
                newbits = pend["bits"] + b["bits"]
                dst = bytearray((newbits + 7) // 8)
                for i in range(pend["bits"]):
                    if (old[i >> 3] >> (i & 7)) & 1:
                        dst[i >> 3] |= 1 << (i & 7)
                for i in range(b["bits"]):
                    if (b["data"][i >> 3] >> (i & 7)) & 1:
                        j = pend["bits"] + i
                        dst[j >> 3] |= 1 << (j & 7)
                pend["data"] = bytes(dst)
                pend["bits"] = newbits
            pend["seq"] = b["seq"]
            if b["final"]:
                self.pending[slot] = None
                if pend["bits"] > 0:
                    self.message(pend["data"], pend["bits"], b["mmap"], pend["open"], inbound, ts)
            else:
                self.pending[slot] = pend

    def message(self, data, bits, mustmap, open_, inbound, ts):
        r = BitReader(data, bits)
        if r.failed:
            return
        if mustmap:
            if not inbound:
                return
            n = r.take(16)
            if r.failed or n > 1024:
                return
            for _ in range(n):
                r.packed64()
        if open_:
            guid = r.packed64()
            if r.failed:
                return
            if guid != 0 and (guid & 1) == 0:
                r.packed64(); r.packed64()
                if r.take(1):
                    r.take(1)
                    for _ in range(3):
                        r.take(64)
                else:
                    if r.take(1):
                        h = r.bounded(128)
                        w = h & 63 or (64 if h & 64 else 32)
                        for _ in range(3):
                            r.take(w)
                    else:
                        for _ in range(6):
                            r.take(64)
                if r.take(1):
                    r.take(1)
                    for _ in range(3):
                        r.take(64)
                else:
                    if r.take(1):
                        h = r.bounded(128)
                        w = h & 63 or (64 if h & 64 else 32)
                        for _ in range(3):
                            r.take(w)
                    else:
                        for _ in range(6):
                            r.take(64)
                for _ in range(3):
                    if r.take(1):
                        r.take(16)
                if r.failed:
                    return
        while r.p < r.n:
            layout = r.take(1) != 0
            actor = r.take(1) != 0
            deleted = False
            if not actor:
                r.packed64()
                if inbound and r.take(1) == 0:
                    deleted = r.take(1) != 0
                    if deleted:
                        r.take(8)
                    else:
                        deleted = r.packed64() == 0
                        if not deleted and r.take(1) == 0:
                            r.packed64()
            if r.failed:
                return
            count = 0 if deleted else r.packed()
            payload = r.blob(count)
            if r.failed:
                return
            if not actor or layout or deleted:
                continue
            f = BitReader(payload, count)
            while f.p < f.n:
                index = f.bounded(self.field_upper)
                rawbits = f.packed()
                raw = f.blob(rawbits)
                if f.failed:
                    return
                self.fields.append((ts, inbound, index, raw, rawbits))


def main():
    pkts = read_pcapng(PCAP)
    # find flow prefix from game port
    prefix = 9
    # v8：字段号上限 230（101 需 8 位有界编码，旧 219 会让字段流错位 1 bit）；结算 146→150。
    tr = Transport(prefix, field_upper=230)
    for b, ts in pkts:
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        sp, dp = struct.unpack_from(">HH", b, u)
        ulen = struct.unpack_from(">H", b, u + 4)[0]
        pay = b[u + 8:u + ulen]
        if not pay:
            continue
        if sp != 51450 and dp != 51450:
            continue
        inbound = sp == 30526  # from server
        try:
            tr.datagram(pay, inbound, ts)
        except Exception:
            pass

    print("fields:", len(tr.fields))
    c = collections.Counter((inb, idx) for ts, inb, idx, raw, nb in tr.fields if isinstance(idx, int))
    print("top fields:", c.most_common(15))

    effects = {}
    hits = []
    for ts, inb, idx, raw, nb in tr.fields:
        if not isinstance(idx, int):
            continue
        if idx == 101 and not inb:
            try:
                decode_request(raw, nb, effects)
            except Exception:
                pass
        elif idx in (146, 150) and inb:  # 旧版结算 146，新版结算 150
            try:
                h = decode_settlement(raw, nb, effects, ts)
                if h:
                    hits.append(h)
            except Exception:
                pass

    print("effects cached:", len(effects))
    print("hits:", len(hits))
    if hits:
        t0 = min(h[0] for h in hits); t1 = max(h[0] for h in hits)
        print("duration us:", t1 - t0)
        bychar = collections.defaultdict(lambda: [0, 0.0])
        for ts, sid, dmg, hp, eff, msg, src in hits:
            bychar[sid][0] += 1; bychar[sid][1] += dmg
        print("by char:")
        for sid, (n, d) in sorted(bychar.items(), key=lambda kv: -kv[1][1]):
            print(f"  char {sid}: hits={n} dmg={d:.0f}")
        byeff = collections.defaultdict(lambda: [0, 0.0, collections.Counter()])
        for ts, sid, dmg, hp, eff, msg, src in hits:
            e = byeff[eff]
            e[0] += 1; e[1] += dmg; e[2][sid] += 1
        print("by effect:")
        for eff, (n, d, chars) in sorted(byeff.items(), key=lambda kv: -kv[1][1]):
            print(f"  effect {eff}: hits={n} dmg={d:.0f} chars={dict(chars)}")
        print("sample hits:", hits[:5])
        # unknown sources info
        for h in hits[:200]:
            if h[1] == 0:
                print("zero-src sample:", h)
                break


if __name__ == "__main__":
    main()