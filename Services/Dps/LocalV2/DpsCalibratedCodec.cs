using System.Buffers.Binary;
using TrustNTE.Services.Dps.Local;

namespace TrustNTE.Services.Dps.LocalV2
{
    /// <summary>一条已解码的伤害命中。字段全部来自真实抓包的位流解析。</summary>
    internal sealed record DpsHit(
        long Message,
        uint SourceId,
        uint TargetId,
        double Damage,
        float HpAfter,
        uint? EffectIndex,
        DateTimeOffset Time);

    /// <summary>
    /// 位流 RPC 解码器（v6–v8 语法，对照 nte-dps-toolkit settlement/wire.rs）：
    ///   请求 payload（出站）：present + 4 个 header wrapper（message=header[1].u64(tag 7)）
    ///     + present + target 数组；每个 target 为 netfight：version(8) → 两层 wrapper → 回显 message
    ///     → source actor → target actor → compact（flags 4bit，bit2 位表示携带 32bit effect_index）。
    ///   结算 payload（入站）：present + message(64) + source actor + target 数组；
    ///     每个 target：actor + HP/死亡/护盾/锁定 4×u32；v7+ 先有标记(32)==1，然后伤害三元组
    ///     wrapper（tag6 = -伤害 int32，tag31 = 显示类型，tag31 = 颜色）；v6 为二元组且无标记；
    ///     最后 extra/recovery 数组 + 收尾（v8 收尾 4 bit，旧版 3 bit）。
    /// </summary>
    internal sealed class DpsCalibratedCodec
    {
        private const uint V7DamageWrappersMarker = 1;
        private const int MaxWrapperBytes = 1024 * 1024;
        private const int MaxTrackedRequests = 4096;
        private readonly DpsWireLayout _layout;
        private readonly Dictionary<long, DpsRequestTarget> _requests = new();

        private sealed record DpsRequestTarget(DpsActorRef Source, DpsActorRef Target, uint? EffectIndex);

        public DpsCalibratedCodec(DpsWireLayout layout)
        {
            if (!layout.IsValid)
                throw new DpsWireException("INVALID_VALUE", "wire layout 非法。");
            _layout = layout;
        }

        public void Reset() => _requests.Clear();

        /// <summary>某条结算是否与已缓存请求完整配对：message 相同，且每个 target 都能找到对应 effect。</summary>
        public bool MatchesRequest(long message, DpsActorRef source, IReadOnlyList<DpsActorRef> targets)
        {
            if (!_requests.TryGetValue(message, out var req)) return false;
            if (!Equals(req.Source, source)) return false;
            return targets.Count > 0 && targets.All(t => Equals(req.Target, t) && req.EffectIndex.HasValue);
        }

        /// <summary>解请求字段（出站）：提取 message、source/target、effect_index，缓存供结算配对。</summary>
        public void DecodeRequest(ReadOnlySpan<byte> payload, int bits)
        {
            var r = new DpsBitReader(payload, bits);
            r.Present();
            var header = ReadWrappers(ref r);
            if (header.Count != 4) return;
            var message = WrapperI64(header[1], _layout.NetfightTag);

            r.Present();
            var count = r.Count(16, 8);
            for (var i = 0; i < count; i++)
            {
                var version = (int)r.Take(8);
                if (version is < 6 or > 8) return;
                SkipWrappers(ref r); // 计算相关 wrapper（不参与归因）
                SkipWrappers(ref r); // 诊断 wrapper
                if ((long)r.Take(64) != message) return;
                var source = r.Actor();
                var target = r.Actor();
                var effect = ReadCompact(ref r);

                // 以下为 netfight 尾部：辅助数组、嵌套 map、分支与标志位，仅校验跳过。
                var auxCount = r.Count(32, 64);
                for (var a = 0; a < auxCount; a++) r.Take(64);
                SkipNestedMap(ref r);

                var compactCount = r.Count(32, 4);
                for (var c = 0; c < compactCount; c++) ReadCompact(ref r);
                SkipNestedMap(ref r);

                var branch = (int)r.Take(4);
                if (branch == 1)
                {
                    for (var b = 0; b < 12; b++) r.Take(32);
                }
                else if (branch == 2)
                {
                    for (var b = 0; b < 4; b++) r.Take(32);
                }

                r.Take(version >= 7 ? 7 : 5);
                if (r.Boolean()) r.String();
                for (var b = 0; b < 6; b++) r.Boolean();
                r.Take(version == 8 ? 35 : 3);

                // 完整解完一个 target 才入缓存，避免半截请求污染配对。
                if (effect is uint e)
                {
                    _requests[message] = new DpsRequestTarget(source, target,
                        EffectIndexForSource(ActorId(source), e));
                    if (_requests.Count > MaxTrackedRequests) _requests.Clear();
                }
            }
            r.Finish();
        }

        /// <summary>
        /// 解结算字段（入站）。每个 target、每个伤害组件各产出一条命中。
        /// completePairing 输出该条结算是否与缓存请求完整配对，用于多版本自动选定配置。
        /// </summary>
        public IReadOnlyList<DpsHit> DecodeSettlement(ReadOnlySpan<byte> payload, int bits, out bool completePairing)
        {
            var format = _layout.SettlementFormat;
            var triples = format != DpsSettlementFormat.V6;
            var result = new List<DpsHit>();
            var targets = new List<DpsActorRef>();
            var r = new DpsBitReader(payload, bits);
            r.Present();
            var message = (long)r.Take(64);
            var source = r.Actor();
            var sourceId = ActorId(source);
            var targetCount = r.Count(16, 3);
            var now = DateTimeOffset.UtcNow;

            for (var t = 0; t < targetCount; t++)
            {
                var target = r.Actor();
                targets.Add(target);
                var targetId = ActorId(target);

                var hpBits = (uint)r.Take(32);
                var hp = BitConverter.UInt32BitsToSingle(hpBits);
                r.Take(32); // dead_state
                var shieldBits = (uint)r.Take(32);
                var shield = BitConverter.UInt32BitsToSingle(shieldBits);
                r.Take(32); // lock_target
                if (!float.IsFinite(hp) || !float.IsFinite(shield))
                    throw new DpsWireException("INVALID_VALUE", "结算 HP/护盾值非法。");

                if (triples && (uint)r.Take(32) != V7DamageWrappersMarker)
                    throw new DpsWireException("UNSUPPORTED", "结算伤害 wrapper 标记不是 1。");

                var raw = ReadWrappers(ref r);
                var stride = triples ? 3 : 2;
                if (raw.Count % stride != 0)
                    throw new DpsWireException("UNSUPPORTED", "结算伤害组件数量不是整数倍。");

                for (var i = 0; i < raw.Count; i += stride)
                {
                    var delta = (int)WrapperU32(raw[i], 6);
                    if (delta >= 0)
                        throw new DpsWireException("INVALID_VALUE", "结算伤害不是负值。");
                    var damage = -(long)delta;
                    if (damage > 100_000_000) continue;

                    WrapperU32(raw[i + 1], 31); // display_type（伤害分类）
                    if (triples) WrapperU32(raw[i + 2], 31); // 文本颜色枚举，独立于分类
                    result.Add(new DpsHit(message, sourceId, targetId, damage, hp, null, now));
                }
            }

            // 额外伤害数组（FClientReplicatedTargetDataContainer）：语法保留但未标定，非 0 则整条拒收。
            if (r.Count(16, 1) != 0)
                throw new DpsWireException("UNSUPPORTED_SETTLEMENT_EXTRAS", "结算含未支持的额外伤害记录。");

            var recoveries = r.Count(16, 36);
            for (var i = 0; i < recoveries; i++)
            {
                r.Actor();
                var hp = BitConverter.UInt32BitsToSingle((uint)r.Take(32));
                if (!float.IsFinite(hp) || hp < 0)
                    throw new DpsWireException("INVALID_VALUE", "恢复 HP 非法。");
            }

            r.Take(64); // timestamp bits（仅相关位，不作为时钟）
            r.Take(format == DpsSettlementFormat.V8 ? 4 : 3);
            r.Name();
            r.Finish();

            // 配对与 effect 回填放在整条 payload 完整解完之后，避免半成品进入账本。
            completePairing = MatchesRequest(message, source, targets);
            var effect = _requests.TryGetValue(message, out var req) ? req.EffectIndex : null;
            if (effect.HasValue)
            {
                for (var i = 0; i < result.Count; i++)
                    result[i] = result[i] with { EffectIndex = effect };
            }
            return result;
        }

        /// <summary>角色 1078（妮夏）的旧索引别名：12 月表更新前两个索引被挪作敌人，旧抓包仍读作原效果。</summary>
        private static uint EffectIndexForSource(uint sourceId, uint index) => (sourceId, index) switch
        {
            (1078, 7276) => 7371,
            (1078, 7277) => 7372,
            _ => index
        };

        private static uint ActorId(DpsActorRef actor)
        {
            if (actor.Name?.Text is string t && uint.TryParse(t, out var id)) return id;
            if (actor.Name is not null)
            {
                // hardcoded 名或带数字的文本：优先数字后缀。
                if (actor.Name.Number != 0) return actor.Name.Number;
                if (actor.Name.Hardcoded is uint h) return h;
            }
            return 0; // 0 = 未知来源（敌方 actor 走固定字段分支，没有 text 名）
        }

        private static uint? ReadCompact(ref DpsBitReader r)
        {
            var flags = r.Take(4);
            if ((flags & 2) != 0) r.Take(16);
            uint? effect = (flags & 4) != 0 ? (uint)r.Take(32) : null;
            if ((flags & 8) != 0) r.Take(16);
            return effect;
        }

        private static void SkipNestedMap(ref DpsBitReader r)
        {
            var n = r.Count(32, 32);
            for (var i = 0; i < n; i++) r.Take(32);
            for (var i = 0; i < n; i++)
            {
                r.Take(32);
                var children = r.Count(32, 8);
                r.Bytes(children);
                for (var c = 0; c < children; c++)
                {
                    var leaves = r.Count(32, 40);
                    r.Bytes(leaves);
                    for (var l = 0; l < leaves; l++) r.Take(32);
                }
            }
        }

        private static long WrapperI64((byte Tag, byte[] Data) w, byte tag)
        {
            if (w.Tag != tag || w.Data.Length < 8)
                throw new DpsWireException("INVALID_VALUE", "header tag 不匹配。");
            return BinaryPrimitives.ReadInt64LittleEndian(w.Data.AsSpan(0, 8));
        }

        private static uint WrapperU32((byte Tag, byte[] Data) w, byte tag)
        {
            if (w.Tag != tag || w.Data.Length != 4)
                throw new DpsWireException("INVALID_VALUE", $"wrapper tag 不匹配（{w.Tag} != {tag}）。");
            return BinaryPrimitives.ReadUInt32LittleEndian(w.Data);
        }

        private static List<(byte Tag, byte[] Data)> ReadWrappers(ref DpsBitReader r)
        {
            var n = r.Count(32, 40);
            var list = new List<(byte, byte[])>(n);
            for (var i = 0; i < n; i++)
            {
                var tag = (byte)r.Take(8);
                if (tag is >= 36 and <= 38) r.Name();
                if (tag is 35 or 37) throw new DpsWireException("UNSUPPORTED", "wrapper tag 不支持。");
                var len = (int)r.Take(32);
                if (len < 0 || len > MaxWrapperBytes) throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 长度越界。");
                list.Add((tag, r.Bytes(len)));
            }
            return list;
        }

        private static void SkipWrappers(ref DpsBitReader r)
        {
            var n = r.Count(32, 40);
            for (var i = 0; i < n; i++)
            {
                var tag = (byte)r.Take(8);
                if (tag is >= 36 and <= 38) r.Name();
                if (tag is 35 or 37) throw new DpsWireException("UNSUPPORTED", "wrapper tag 不支持。");
                var len = (int)r.Take(32);
                if (len < 0 || len > MaxWrapperBytes) throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 长度越界。");
                r.Bytes(len);
            }
        }
    }
}