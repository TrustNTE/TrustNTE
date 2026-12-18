"""只读解析 警察和NPC.pcapng：还原 NPC/警察对玩家 1042 的几次命中。

复用 UDP/probe_xy.py 的 UE 位流/Transport（不碰项目源码），
并按 Services/Dps/LocalV2/DpsCalibratedCodec.cs 的已标定布局解 101 请求 + 146 结算：
  - 请求 101：source actor / target actor / effect_index(技能ID)
  - 结算 146：source actor / HP@52(float32) / damage@81(int32 负值取反)
  - 用 message id 把两者配对，验证 source 一致。

用法：
  python analyze_police_npc.py
  python analyze_police_npc.py --json 警察和NPC_解析结果.json
"""
import argparse
import collections
import json
import struct
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import probe_xy as px  # noqa: E402

PCAP = HERE / "警察和NPC.pcapng"
SKILLS = HERE.parent / "Assets" / "Nte_Dps" / "skill_effects.json"
CHANNEL = 3
REQUEST_FIELD = 101
SETTLEMENT_FIELD = 146
HP_OFFSET = 52
DAMAGE_OFFSET = 81

# 技能 ID → (身份, 解包工程里的资源路径)。身份依据 .uasset 所在目录标定。
SKILL_ROLE = {
    3653: ("NPC近战", "Blueprints/Character/Npc/NPC_Mass/NPC_Mass_mm/Buff_npc_atk_percentdamage"),
    4054: ("警察射击", "Blueprints/Character/Npc/NPC_Mass/NPC_TirggerShoot/ShootSkill/Buff_npc_shoot_02_percentdamage"),
}


class WireFail(Exception):
    pass


def read_pcapng(path):
    """返回 [(payload, ts_ns)] 与时间戳除数（pcapng if_tsresol）。"""
    d = Path(path).read_bytes()
    off = 0
    pkts = []
    div = 1e9  # if_tsresol=9 (ns)；老抓包若缺省按 µs 处理
    while off + 12 <= len(d):
        bt, bl = struct.unpack_from("<II", d, off)
        if bl < 12 or off + bl > len(d):
            break
        if bt == 1:  # Interface Description Block
            p = off + 16  # 8 字节头 + linktype(2)+reserved(2)+snaplen(4)
            while p + 4 <= off + bl:
                code, ln = struct.unpack_from("<HH", d, p)
                if code == 9 and ln >= 1:
                    v = d[p + 4]
                    div = 10 ** v if v < 128 else 2 ** (v & 0x7F)
                if code == 0:
                    break
                p += 4 + ((ln + 3) // 4) * 4
        elif bt == 6:  # Enhanced Packet Block
            iface, th, tl, cap, orig = struct.unpack_from("<IIIII", d, off + 8)
            pkts.append((d[off + 28:off + 28 + cap], (th << 32) | tl))
        off += bl
    return pkts, div


def udp_packets(pkts):
    """提取 IPv4/UDP payload，附带 (src_ip, src_port, dst_ip, dst_port)。"""
    out = []
    for b, ts in pkts:
        if len(b) < 14 or ((b[12] << 8) | b[13]) != 0x0800:
            continue
        ihl = (b[14] & 15) * 4
        if b[14 + 9] != 17 or len(b) < 14 + ihl + 8:
            continue
        u = 14 + ihl
        ul = (b[u + 4] << 8) | b[u + 5]
        pay = b[u + 8:u + ul]
        if not pay:
            continue
        sip = ".".join(str(x) for x in b[14 + 12:14 + 16])
        dip = ".".join(str(x) for x in b[14 + 16:14 + 20])
        sp = (b[u] << 8) | b[u + 1]
        dp = (b[u + 2] << 8) | b[u + 3]
        out.append((pay, ts, sip, sp, dip, dp))
    return out


def detect_flow(udp):
    """返回 (dominant_prefix, server_port, inbound 判定函数)。"""
    pref = collections.Counter(pay[0] & 0x3F for pay, *_ in udp)
    server_port = collections.Counter()
    for pay, ts, sip, sp, dip, dp in udp:
        if sip.startswith(("192.168.", "10.", "172.", "127.")):
            server_port[dp] += 1
    return pref.most_common(1)[0][0], server_port.most_common(1)[0][0]


# ---- 位流辅助（对应 DpsBitReader 的 Present/Count/Name/Actor） ----
def present(r):
    if r.take(1) == 0:
        raise WireFail("present=0")


def count(r, bits, min_bits):
    v = r.take(bits)
    if v > 1024 or v * min_bits > r.n - r.p:
        raise WireFail("count 越界")
    return v


def name(r):
    if r.take(1) == 1:
        return {"hardcoded": r.packed(), "text": None, "number": 0}
    s = r.string()
    return {"hardcoded": None, "text": s, "number": r.take(32)}


def actor(r):
    flags = r.take(3)
    nm = None
    fields = []
    if flags & 1:
        nm = name(r)
    else:
        for o in (0, 4, 8, 12, 20, 24, 16):
            fields.append((o, r.take(32)))
    if flags & 2:
        fields.append((36, r.take(32)))
    fields.sort()
    guid = b""
    if not nm:
        vals = {o: v for o, v in fields}
        guid = struct.pack("<IIII", *(vals.get(o, 0) for o in (0, 4, 8, 12)))
    return {"flags": flags, "name": nm, "fields": fields,
            "guid": guid.hex(), "id": actor_id(nm)}


def actor_id(nm):
    if not nm:
        return 0
    if nm["text"] and nm["text"].isdigit():
        return int(nm["text"])
    if nm["number"]:
        return nm["number"]
    if nm["hardcoded"] is not None:
        return nm["hardcoded"]
    return 0


def wrappers(r):
    n = count(r, 32, 40)
    out = []
    for _ in range(n):
        tag = r.take(8)
        if tag in (36, 37, 38):
            name(r)
        if tag in (35, 37):
            raise WireFail("wrapper tag 不支持")
        ln = r.take(32)
        if ln < 0 or ln > 1024 * 1024:
            raise WireFail("wrapper 长度越界")
        out.append((tag, r.blob(ln * 8)))
    return out


def decode_request(raw, bits):
    """出站 101：返回 (message, source, target, effect_index)。"""
    r = px.BitReader(raw, bits)
    present(r)
    hdr = wrappers(r)
    if len(hdr) != 4 or len(hdr[1][1]) < 8:
        raise WireFail("请求 header 不是 4 个 wrapper")
    message = struct.unpack_from("<q", hdr[1][1], 0)[0]
    present(r)
    n = count(r, 16, 8)
    for _ in range(n):
        tag = r.take(8)
        if tag not in (7, 6):
            raise WireFail("netfight tag 异常")
        wrappers(r)  # values
        wrappers(r)  # diagnostics
        if (r.take(64) & 0xFFFFFFFFFFFFFFFF) != (message & 0xFFFFFFFFFFFFFFFF):
            raise WireFail("message 不匹配")
        source = actor(r)
        target = actor(r)
        flags = r.take(4)
        if flags & 2:
            r.take(16)
        effect = r.take(32) if flags & 4 else None
        if flags & 8:
            r.take(16)
        return message, source, target, effect
    raise WireFail("请求无命中记录")


def decode_settlement(raw, bits):
    """入站 146：返回 (message, source, hp_after, damage)。"""
    if len(raw) < max(HP_OFFSET, DAMAGE_OFFSET) + 4:
        raise WireFail("结算 payload 过短")
    r = px.BitReader(raw, bits)
    present(r)
    message = r.take(64)
    source = actor(r)
    hp = struct.unpack_from("<f", raw, HP_OFFSET)[0]
    raw_damage = struct.unpack_from("<i", raw, DAMAGE_OFFSET)[0]
    damage = -raw_damage
    if raw_damage >= 0 or damage > 100_000_000 or hp != hp or hp < 0:
        raise WireFail("结算数值异常")
    return message, source, hp, damage


def load_skills():
    try:
        effects = json.loads(SKILLS.read_text(encoding="utf-8"))["effects"]
        return {int(k): (v.get("key") or v.get("name") or "?") for k, v in effects.items()}
    except Exception:
        return {}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pcap", type=Path, default=PCAP)
    ap.add_argument("--json", type=Path, default=None, help="另存 JSON 结果")
    args = ap.parse_args()

    pkts, div = read_pcapng(args.pcap)
    udp = udp_packets(pkts)
    prefix, server_port = detect_flow(udp)
    game = [(pay, ts, sp == server_port) for pay, ts, sip, sp, dip, dp in udp
            if (pay[0] & 0x3F) == prefix]
    t0 = min(ts for _, ts, _ in game)

    tr = px.Transport(prefix, channel=CHANNEL)
    fields = []
    for pay, ts, inbound in game:
        before = len(tr.fields)
        try:
            tr.datagram(pay, inbound, ts)
        except Exception:
            pass
        fields.extend(tr.fields[before:])
    fields.sort(key=lambda f: f[0])

    skills = load_skills()
    requests = {}
    for ts, inbound, idx, raw, nb in fields:
        if not inbound and idx == REQUEST_FIELD:
            try:
                msg, src, tgt, eff = decode_request(raw, nb)
                requests[msg] = {"time": (ts - t0) / div, "src": src,
                                 "target": tgt, "effect": eff}
            except WireFail:
                pass

    hits = []
    for ts, inbound, idx, raw, nb in fields:
        if not inbound or idx != SETTLEMENT_FIELD:
            continue
        try:
            msg, src, hp, dmg = decode_settlement(raw, nb)
        except WireFail:
            continue
        req = requests.get(msg)
        effect = req["effect"] if req else None
        role, asset = SKILL_ROLE.get(effect, (None, None))
        hits.append({
            "time_s": round((ts - t0) / div, 3),
            "message": msg,
            "attacker_guid": src["guid"],
            "attacker_name": src["name"]["text"] if src["name"] else None,
            "target": (req["target"]["name"]["text"] if req and req["target"]["name"] else None),
            "skill_id": effect,
            "skill_key": skills.get(effect) if effect is not None else None,
            "role": role,
            "skill_asset": asset,
            "damage": dmg,
            "hp_after": round(hp, 3),
            "source_matches_request": bool(req and req["src"]["guid"] == src["guid"]),
        })

    print(f"pcap: {args.pcap.name}  UDP={len(udp)}  游戏流(p{prefix}, 端口{server_port})={len(game)}")
    print(f"字段: 101请求={sum(1 for f in fields if f[2] == REQUEST_FIELD)}  "
          f"146结算={sum(1 for f in fields if f[2] == SETTLEMENT_FIELD)}  配对命中={len(hits)}")
    print(f"{'时间(s)':>9} {'msg':>4} {'身份':<8} {'攻击者GUID':>34} {'技能ID':>7} {'技能':<42} {'伤害':>7} {'HPafter':>10}")
    prev = None
    for h in hits:
        hp_before = h["hp_after"] + h["damage"] if prev is None else prev
        print(f"{h['time_s']:9.3f} {h['message']:4d} {str(h['role']):<8} {h['attacker_guid']:>34} "
              f"{str(h['skill_id']):>7} {str(h['skill_key']):<42} {h['damage']:7d} "
              f"{h['hp_after']:10.3f}  (HP前≈{hp_before:.3f})")
        prev = h["hp_after"]
    if hits:
        print(f"合计伤害 = {sum(h['damage'] for h in hits)}, "
              f"HP {hits[0]['hp_after'] + hits[0]['damage']:.3f} -> {hits[-1]['hp_after']:.3f}, "
              f"校验差 = {(hits[0]['hp_after'] + hits[0]['damage']) - sum(h['damage'] for h in hits) - hits[-1]['hp_after']:.6f}")
    if args.json:
        args.json.write_text(json.dumps({
            "pcap": str(args.pcap), "prefix": prefix, "server_port": server_port,
            "channel": CHANNEL, "hits": hits,
        }, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"JSON 已写入 {args.json}")


if __name__ == "__main__":
    main()
