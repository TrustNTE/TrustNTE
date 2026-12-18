using System.Numerics;

namespace TrustNTE.Services.Net
{
    /// <summary>
    /// 公共 UE 传输层配置：prefix（每条连接动态取）、bunch channel、字段号上限。
    /// 定位与 DPS 共用同一份实现，不再各写一套拆帧代码。
    /// </summary>
    internal readonly record struct UeNetProfile(byte Prefix, uint Channel, uint FieldUpperExclusive)
    {
        public bool IsValid => Prefix < 64 && Channel < 64 && FieldUpperExclusive >= 2 && FieldUpperExclusive <= 65536;
    }

    /// <summary>
    /// 公共 UE 网络层：UDP datagram → prefix 校验 → 内层 word/history → Bunch 拆帧 →
    /// 分片重组 → 内容块按 field index 输出原始 (index, raw, usedBits, inbound)。
    ///
    /// 约定：
    /// - 全程静默容错，不抛异常（无关 UDP 流量必然解析失败，抛异常会拖慢抓包线程）；
    /// - 有状态：每个实例持有自己跨 datagram 的分片重组槽位，因此「每条连接/每个候选配置」各持一个实例；
    /// - 只做网络层拆帧，不懂业务字段语义：字段号怎么解释由调用方（定位 / DPS codec）决定。
    /// </summary>
    internal sealed class UeNetTransport
    {
        private const int MaxDatagramBytes = 65535;
        private const int MaxContentBits = 8 * 1024 * 1024;
        private const int MaxReliableWindow = 256;
        private const int SequenceModulusReliable = 1024;
        private const int SequenceModulusUnreliable = 16384;
        private const int MaxStringChars = 4096;
        private const int MaxArrayItems = 1024;

        private readonly UeNetProfile? _fixedProfile;
        private readonly Pending?[] _pending = new Pending?[2];
        private readonly List<Bunch>[] _reliableSeen = { new(), new() };

        /// <summary>固定配置构造：每条 lane 一个实例，调用 <see cref="Datagram"/>。</summary>
        public UeNetTransport(UeNetProfile profile)
        {
            if (!profile.IsValid) throw new ArgumentException("UeNetProfile 非法。", nameof(profile));
            _fixedProfile = profile;
        }

        /// <summary>动态配置构造：调用 <see cref="ParseFields"/> 按次传入 profile（定位探测用）。</summary>
        public UeNetTransport() { }

        /// <summary>每个原始字段的回调：(fieldIndex, payload, usedBits, inbound)。</summary>
        public Action<int, byte[], int, bool>? RawFieldObserver { get; set; }

        /// <summary>本 datagram 是否包含目标 channel 的 bunch。</summary>
        public bool SawChannel { get; private set; }

        public bool HasIncompleteFragments => _pending[0] is not null || _pending[1] is not null;

        public void DiscardIncompleteFragments() => _pending[0] = _pending[1] = null;

        public void Clear()
        {
            _pending[0] = _pending[1] = null;
            _reliableSeen[0].Clear();
            _reliableSeen[1].Clear();
        }

        /// <summary>固定 profile 入口（DPS lane 用）：解析并回调 <see cref="RawFieldObserver"/>。</summary>
        public bool Datagram(ReadOnlySpan<byte> data, bool inbound)
        {
            if (_fixedProfile is null)
                throw new InvalidOperationException("未绑定 UeNetProfile，请使用 ParseFields(data, profile, ...)。");
            var observer = RawFieldObserver;
            if (observer is null) return false;
            return ParseFields(data, _fixedProfile.Value, inbound, observer);
        }

        /// <summary>通用入口（定位 / DPS 均可直接用）。返回本包是否见到目标 channel。</summary>
        public bool ParseFields(
            ReadOnlySpan<byte> data, UeNetProfile profile, bool inbound,
            Action<int, byte[], int, bool> onField)
        {
            SawChannel = false;
            if (!profile.IsValid || data.Length == 0 || data.Length > MaxDatagramBytes) return false;

            var outerLength = Termination(data);
            if (outerLength < 6) return false;
            var outer = new BitReader(data, outerLength);
            var prefix = (byte)outer.Take(6);
            if (outer.Failed) return false;

            // 登录期的控制分支（prefix | 32），不是数据流。
            if (prefix == (profile.Prefix | 32) && (profile.Prefix & 32) == 0) return false;
            if (prefix != profile.Prefix) return false;

            // 原实现把 outer 剩余位重打包成 byte[]；这里直接在原始 span 上按位偏移 6 读取，
            // 无关 UDP 不再产生大块 intermediate 拷贝（整张网卡流量下显著降低抓包线程 GC 压力）。
            var innerLength = ShiftedTermination(data, 6, outerLength - 6);
            if (innerLength < 32) return false;

            var r = new BitReader(data, innerLength, 6);
            var word = (uint)r.Take(32);
            if (r.Failed) return false;
            var history = (word & 15) + 1;
            if (history > 8) return false;
            for (var i = 0; i < history; i++) r.Take(32);
            if (r.Failed) return false;

            if (r.Take(1) != 0)
            {
                r.Bounded(1024);
                if (r.Take(1) != 0 && inbound) r.Take(8);
            }
            if (r.Failed) return false;

            List<Bunch>? bunches = null;
            while (r.Position < r.Length)
            {
                var control = r.Take(1) != 0;
                var open = control && r.Take(1) != 0;
                var close = control && r.Take(1) != 0;
                if (close) r.Bounded(15);
                r.Take(1);
                var reliable = r.Take(1) != 0;
                var channel = r.Packed();
                var exports = r.Take(1) != 0;
                var mustMap = r.Take(1) != 0;
                var partial = r.Take(1) != 0;
                var sequence = reliable ? r.Bounded(1024) : word >> 18;
                var initial = partial && r.Take(1) != 0;
                var aux = partial && r.Take(1) != 0;
                var finalPart = partial && r.Take(1) != 0;
                if (r.Failed) return false;

                if (open || reliable)
                {
                    var name = r.Name();
                    if (r.Failed) return false;
                    if (name.Hardcoded is uint id && id >= 0x2BF) return false;
                }

                var bits = (int)r.Bounded(8192);
                if (r.Failed) return false;
                if (channel == profile.Channel)
                {
                    var payload = r.Blob(bits);
                    if (r.Failed) return false;
                    (bunches ??= new List<Bunch>()).Add(new Bunch(payload, bits, sequence, reliable, exports,
                        mustMap, open, partial, initial, finalPart, aux));
                }
                else
                {
                    r.Skip(bits);
                    if (r.Failed) return false;
                }
            }

            if (bunches is null)
            {
                SawChannel = false;
                return false;
            }
            SawChannel = true;
            foreach (var bunch in bunches)
            {
                if (IsReliableDuplicate(bunch, inbound)) continue;

                if (!bunch.Partial)
                {
                    if (!bunch.Exports && bunch.Bits > 0)
                        DispatchMessage(bunch.Data, bunch.Bits, bunch.MustMap, bunch.Open,
                            inbound, profile, onField);
                    continue;
                }

                var slot = inbound ? 1 : 0;
                if (bunch.Initial)
                {
                    // 上一组未等到 Final 直接覆盖（UDP 丢包属正常）。
                    _pending[slot] = new Pending
                    {
                        Data = Array.Empty<byte>(),
                        Bits = 0,
                        Sequence = bunch.Sequence,
                        Reliable = bunch.Reliable,
                        Open = bunch.Open
                    };
                }

                var pending = _pending[slot];
                if (pending is null) continue;
                if (!bunch.Initial)
                {
                    var modulus = bunch.Reliable ? SequenceModulusReliable : SequenceModulusUnreliable;
                    var delta = (bunch.Sequence + modulus - pending.Sequence) % modulus;
                    if (pending.Reliable != bunch.Reliable
                        || (delta != 1 && (bunch.Reliable || delta != 0)))
                    {
                        _pending[slot] = null;
                        continue;
                    }
                }

                if (!bunch.Exports)
                {
                    if (!bunch.FinalPart && !bunch.Aux && bunch.Bits % 8 != 0)
                    {
                        _pending[slot] = null;
                        continue;
                    }
                    if (!Append(ref pending.Data, pending.Bits, bunch.Data, bunch.Bits))
                    {
                        _pending[slot] = null;
                        continue;
                    }
                    pending.Bits += bunch.Bits;
                }
                pending.Sequence = bunch.Sequence;

                if (bunch.FinalPart)
                {
                    _pending[slot] = null;
                    if (pending.Bits > 0)
                        DispatchMessage(pending.Data, pending.Bits, bunch.MustMap, pending.Open,
                            inbound, profile, onField);
                }
                else
                {
                    _pending[slot] = pending;
                }
            }
            return SawChannel;
        }

        /// <summary>
        /// 零分配快速预检：该 datagram 按协议结构解析后是否包含目标 channel 的 bunch。
        /// 判定条件与 <see cref="ParseFields"/> 完全一致，用于在创建流/解码器之前丢弃无关 UDP，
        /// 避免整张网卡的 DNS/QUIC 等流量反复建流与解析。不会修改任何状态。
        /// </summary>
        internal static bool QuickHasChannel(ReadOnlySpan<byte> data, uint channel, bool inbound)
        {
            if (data.Length == 0 || data.Length > MaxDatagramBytes) return false;
            var outerLength = Termination(data);
            if (outerLength < 6) return false;
            var innerLength = ShiftedTermination(data, 6, outerLength - 6);
            if (innerLength < 32) return false;

            var r = new BitReader(data, innerLength, 6);
            var word = (uint)r.Take(32);
            if (r.Failed) return false;
            var history = (word & 15) + 1;
            if (history > 8) return false;
            for (var i = 0; i < history; i++) r.Take(32);
            if (r.Failed) return false;

            if (r.Take(1) != 0)
            {
                r.Bounded(1024);
                if (r.Take(1) != 0 && inbound) r.Take(8);
            }
            if (r.Failed) return false;

            while (r.Position < r.Length)
            {
                var control = r.Take(1) != 0;
                var open = control && r.Take(1) != 0;
                var close = control && r.Take(1) != 0;
                if (close) r.Bounded(15);
                r.Take(1);
                var reliable = r.Take(1) != 0;
                var ch = r.Packed();
                r.Take(1); // exports
                r.Take(1); // mustMap
                var partial = r.Take(1) != 0;
                if (reliable) r.Bounded(1024);
                if (partial)
                {
                    r.Take(1); // initial
                    r.Take(1); // aux
                    r.Take(1); // final
                }
                if (r.Failed) return false;

                if (open || reliable)
                {
                    var name = r.Name();
                    if (r.Failed) return false;
                    if (name.Hardcoded is uint id && id >= 0x2BF) return false;
                }

                var bits = (int)r.Bounded(8192);
                if (r.Failed) return false;
                if (ch == channel) return true;
                r.Skip(bits);
                if (r.Failed) return false;
            }
            return false;
        }

        private bool IsReliableDuplicate(Bunch bunch, bool inbound)
        {
            if (!bunch.Reliable) return false;
            var seen = _reliableSeen[inbound ? 1 : 0];
            foreach (var b in seen)
                if (b.Sequence == bunch.Sequence) return true;
            if (seen.Count >= MaxReliableWindow) seen.RemoveAt(0);
            seen.Add(bunch);
            return false;
        }

        /// <summary>解一条消息，把每个字段通过 onField 回调。（名字沿用原 Position/DPS 语义）</summary>
        private static void DispatchMessage(
            ReadOnlySpan<byte> data, int bits, bool mustMap, bool open, bool inbound,
            UeNetProfile profile, Action<int, byte[], int, bool> onField)
        {
            var r = new BitReader(data, bits);
            if (r.Failed) return;
            if (mustMap)
            {
                if (!inbound) return;
                var n = (int)r.Take(16);
                if (r.Failed || n > MaxArrayItems) return;
                for (var i = 0; i < n && !r.Failed; i++) r.Packed64();
                if (r.Failed) return;
            }

            if (open)
            {
                var guid = r.NetObject();
                if (r.Failed) return;
                if (guid != 0 && (guid & 1) == 0)
                {
                    r.NetObject();
                    r.NetObject();
                    r.SpawnVector();
                    if (r.Take(1) != 0)
                        for (var i = 0; i < 3; i++) if (r.Take(1) != 0) r.Take(16);
                    r.SpawnVector();
                    r.SpawnVector();
                    if (r.Failed) return;
                }
            }

            while (r.Position < r.Length)
            {
                var layout = r.Take(1) != 0;
                var actor = r.Take(1) != 0;
                var deleted = false;
                if (!actor)
                {
                    r.NetObject();
                    if (inbound && r.Take(1) == 0)
                    {
                        deleted = r.Take(1) != 0;
                        if (deleted) r.Take(8);
                        else
                        {
                            deleted = r.NetObject() == 0;
                            if (!deleted && r.Take(1) == 0) r.NetObject();
                        }
                    }
                }
                if (r.Failed) return;

                var count = deleted ? 0 : (int)r.Packed();
                var payload = r.Blob(count);
                if (r.Failed) return;
                if (!actor || layout || deleted) continue;

                var f = new BitReader(payload, count);
                while (f.Position < f.Length)
                {
                    var index = (int)f.Bounded(profile.FieldUpperExclusive);
                    var rawBits = (int)f.Packed();
                    if (f.Failed) break;
                    var raw = f.Blob(rawBits);
                    if (f.Failed) break;
                    onField(index, raw, rawBits, inbound);
                }
            }
        }

        private static bool Append(ref byte[] dst, int offset, ReadOnlySpan<byte> src, int bits)
        {
            if (offset + bits > MaxContentBits) return false;
            Array.Resize(ref dst, (offset + bits + 7) / 8);
            for (var i = 0; i < bits; i++)
                dst[(offset + i) >> 3] |= (byte)(((src[i >> 3] >> (i & 7)) & 1) << ((offset + i) & 7));
            return true;
        }

        /// <summary>datagram 末字节最高 1 位的位置决定有效位数；非法返回 -1。</summary>
        private static int Termination(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) return -1;
            var last = data[^1];
            if (last == 0) return -1;
            var leadingZeros = BitOperations.LeadingZeroCount((uint)last) - 24;
            return (data.Length - 1) * 8 + 7 - leadingZeros;
        }

        /// <summary>
        /// 等价于把 data 的 [bitOffset, bitOffset+bitLength) 位重打包后调用 Termination：
        /// 返回该位段内最高 1 位的相对下标；全 0 返回 -1。不产生中间 byte[]。
        /// </summary>
        private static int ShiftedTermination(ReadOnlySpan<byte> data, int bitOffset, int bitLength)
        {
            for (var k = bitLength - 1; k >= 0; k--)
            {
                var b = bitOffset + k;
                if (((data[b >> 3] >> (b & 7)) & 1) != 0) return k;
            }
            return -1;
        }

        private sealed class Bunch
        {
            public byte[] Data { get; }
            public int Bits { get; }
            public uint Sequence { get; }
            public bool Reliable { get; }
            public bool Exports { get; }
            public bool MustMap { get; }
            public bool Open { get; }
            public bool Partial { get; }
            public bool Initial { get; }
            public bool FinalPart { get; }
            public bool Aux { get; }

            public Bunch(byte[] data, int bits, uint sequence, bool reliable, bool exports,
                bool mustMap, bool open, bool partial, bool initial, bool finalPart, bool aux)
            {
                Data = data; Bits = bits; Sequence = sequence; Reliable = reliable;
                Exports = exports; MustMap = mustMap; Open = open; Partial = partial;
                Initial = initial; FinalPart = finalPart; Aux = aux;
            }
        }

        private sealed class Pending
        {
            public byte[] Data = Array.Empty<byte>();
            public int Bits;
            public uint Sequence;
            public bool Reliable;
            public bool Open;
        }

        /// <summary>LSB-first 位读取原语（静默失败，不抛异常）。</summary>
        private ref struct BitReader
        {
            private readonly ReadOnlySpan<byte> _data;
            private readonly int _offset;
            public int Position { get; private set; }
            public int Length { get; }
            public bool Failed { get; private set; }

            public BitReader(ReadOnlySpan<byte> data, int bitLength, int bitOffset = 0)
            {
                _data = data;
                _offset = bitOffset;
                Position = 0;
                var totalBits = data.Length * 8;
                if (bitLength < 0 || bitOffset < 0 || bitOffset > totalBits || bitLength > totalBits - bitOffset)
                {
                    Failed = true;
                    Length = 0;
                    return;
                }
                Length = bitLength;
            }

            public ulong Take(int n)
            {
                if (Failed) return 0;
                if (n < 0 || n > 64 || n > Length - Position) { Failed = true; return 0; }
                ulong v = 0;
                for (var i = 0; i < n; i++)
                {
                    var b = _offset + Position + i;
                    v |= (ulong)((_data[b >> 3] >> (b & 7)) & 1) << i;
                }
                Position += n;
                return v;
            }

            public void Skip(int n)
            {
                if (Failed) return;
                if (n < 0 || n > Length - Position) { Failed = true; return; }
                Position += n;
            }

            public uint Bounded(uint max)
            {
                uint v = 0, mask = 1;
                while (!Failed && v + mask < max)
                {
                    v |= (uint)Take(1) * mask;
                    mask <<= 1;
                }
                return v;
            }

            public uint Packed()
            {
                uint v = 0;
                for (var i = 0; i < 5; i++)
                {
                    var b = (byte)Take(8);
                    if (Failed) return 0;
                    if (i == 4 && (b >> 1) > 15) { Failed = true; return 0; }
                    v |= (uint)(b >> 1) << (7 * i);
                    if ((b & 1) == 0) return v;
                }
                Failed = true;
                return 0;
            }

            public ulong Packed64()
            {
                ulong v = 0;
                for (var i = 0; i < 10; i++)
                {
                    var b = Take(8);
                    if (Failed) return 0;
                    if (i == 9 && (b >> 1) > 1) { Failed = true; return 0; }
                    v |= (b >> 1) << (i * 7);
                    if ((b & 1) == 0) return v;
                }
                Failed = true;
                return 0;
            }

            public byte[] Blob(int n)
            {
                if (Failed) return Array.Empty<byte>();
                if (n < 0 || n > Length - Position) { Failed = true; return Array.Empty<byte>(); }
                var data = new byte[(n + 7) / 8];
                for (var i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)Take(Math.Min(n - i * 8, 8));
                    if (Failed) return Array.Empty<byte>();
                }
                return data;
            }

            public string String()
            {
                var n = (int)Take(32);
                if (Failed || n == 0) return string.Empty;
                var count = Math.Abs(n);
                if (count > MaxStringChars) { Failed = true; return string.Empty; }
                if (n < 0)
                {
                    for (var i = 0; i < count && !Failed; i++) Take(16);
                }
                else
                {
                    for (var i = 0; i < count && !Failed; i++) Take(8);
                }
                return Failed ? string.Empty : "x";
            }

            /// <summary>FName：hardcoded 时返回 id，文本时返回 null。</summary>
            public (uint? Hardcoded, string Text) Name()
            {
                if (Take(1) == 1)
                {
                    var id = Packed();
                    return (Failed ? 0 : id, string.Empty);
                }
                var text = String();
                if (Failed) return (null, string.Empty);
                Take(32);
                return (null, text);
            }

            public ulong NetObject(int depth = 0)
            {
                if (Failed) return 0;
                if (depth > 16) { Failed = true; return 0; }
                var guid = Packed64();
                if (Failed) return 0;
                if (guid == 1)
                {
                    var flags = (byte)Take(8);
                    if ((flags & 1) != 0)
                    {
                        NetObject(depth + 1);
                        String();
                        if ((flags & 4) != 0) Take(32);
                    }
                }
                return guid;
            }

            public void SpawnVector()
            {
                if (Failed) return;
                if (Take(1) == 0) return;
                if (Take(1) == 0)
                {
                    Take(64); Take(64); Take(64);
                    return;
                }
                var header = Bounded(128);
                if (Failed) return;
                var width = (int)(header & 63);
                if (width == 0) width = (header & 64) != 0 ? 64 : 32;
                Take(width); Take(width); Take(width);
            }
        }
    }
}