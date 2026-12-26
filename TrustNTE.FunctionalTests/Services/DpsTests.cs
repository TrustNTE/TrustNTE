using System.IO;
using System.Text;
using TrustNTE.Services.Dps;
using TrustNTE.Services.Dps.Local;
using TrustNTE.Services.Dps.LocalV2;
using TrustNTE.Services.Net;
using Xunit;

namespace TrustNTE.FunctionalTests.Services;

/// <summary>DPS 本地解析链路：位流读取器、线上基础类型、wire 布局/协议 schema、校准账本聚合与编解码器守卫。</summary>
public class DpsTests
{
    /// <summary>测试用 LSB-first 位流写入器（与 DpsBitReader 对称）。</summary>
    private sealed class BitWriter
    {
        private readonly List<bool> _bits = new();
        public int BitLength => _bits.Count;

        public BitWriter Write(ulong value, int n)
        {
            for (int i = 0; i < n; i++) _bits.Add(((value >> i) & 1) != 0);
            return this;
        }

        public BitWriter WriteSigned(long value, int n) => Write(unchecked((ulong)value), n);

        public BitWriter Bytes(params byte[] data)
        {
            foreach (var b in data) Write(b, 8);
            return this;
        }

        public BitWriter Ascii(string s)
        {
            foreach (var ch in s) Write(ch, 8);
            return this;
        }

        public byte[] ToArray()
        {
            var bytes = new byte[(_bits.Count + 7) / 8];
            for (int i = 0; i < _bits.Count; i++)
                if (_bits[i]) bytes[i >> 3] |= (byte)(1 << (i & 7));
            return bytes;
        }

        public DpsBitReader Reader(bool soft = false) => new(ToArray(), BitLength, soft);
    }

    // DpsBitReader 是 ref struct，不能进 lambda —— 统一用 try/catch 取 DomainCode
    private static string? DomainOfTake(DpsBitReader r, int n)
    {
        try { r.Take(n); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    // ───────────────────────── DpsBitReader ─────────────────────────

    [Fact]
    public void BitReader_Take_LsbFirstAcrossByteBoundary()
    {
        var w = new BitWriter().Write(0b101, 3).Write(0b1101, 4).Write(0xAB, 8);
        var r = w.Reader();

        Assert.Equal(0b101UL, r.Take(3));
        Assert.Equal(0b1101UL, r.Take(4));
        Assert.Equal(0xABUL, r.Take(8));
        Assert.Equal(15, r.Position);
        r.Finish();
    }

    [Fact]
    public void BitReader_Take_InvalidCount_ThrowsTruncated()
    {
        Assert.Equal("TRUNCATED", DomainOfTake(new BitWriter().Write(0, 16).Reader(), -1));
        Assert.Equal("TRUNCATED", DomainOfTake(new BitWriter().Write(0, 16).Reader(), 65));
    }

    [Fact]
    public void BitReader_Take_BeyondLength_ThrowsTruncated_AndSoftModeOnlyFlags()
    {
        var hard = new BitWriter().Write(0, 8).Reader();
        Assert.Equal("TRUNCATED", DomainOfTake(hard, 9));

        var soft = new BitWriter().Write(0, 8).Reader(soft: true);
        Assert.Equal(0UL, soft.Take(9));
        Assert.True(soft.Failed);
        Assert.Equal(0, soft.Position); // 失败不前进
    }

    [Fact]
    public void BitReader_Constructor_ValidatesBitBudgetAndCapacity()
    {
        var data = new byte[] { 0, 0 };
        var tooLong = new BitWriter().Write(0, 32).Reader();
        Assert.NotNull(tooLong);

        // 用一个足够长的缓冲区测试预算上限
        var big = new byte[(8 * 1024 * 1024) / 8 + 1];

        var softBudget = new DpsBitReader(big, 8 * 1024 * 1024 + 1, soft: true);
        Assert.True(softBudget.Failed);
        var softNeg = new DpsBitReader(data, -1, soft: true);
        Assert.True(softNeg.Failed);
        var softTrunc = new DpsBitReader(data, 17, soft: true);
        Assert.True(softTrunc.Failed);
        Assert.Equal(17, softTrunc.Length);

        // 非静默模式：三者都抛异常（ref struct 不能进 lambda，逐个 try/catch）
        string? c1 = null, c2 = null, c3 = null;
        try { _ = new DpsBitReader(data, -1); } catch (DpsWireException ex) { c1 = ex.DomainCode; }
        try { _ = new DpsBitReader(big, 8 * 1024 * 1024 + 1); } catch (DpsWireException ex) { c2 = ex.DomainCode; }
        try { _ = new DpsBitReader(data, 17); } catch (DpsWireException ex) { c3 = ex.DomainCode; }
        Assert.Equal("BUDGET_EXCEEDED", c1);
        Assert.Equal("BUDGET_EXCEEDED", c2);
        Assert.Equal("TRUNCATED", c3);
    }

    [Fact]
    public void BitReader_Bytes_AlignedAndUnaligned()
    {
        var r1 = new BitWriter().Bytes(0x41, 0x42, 0x43).Reader();
        Assert.Equal(new byte[] { 0x41, 0x42 }, r1.Bytes(2));

        // 先读 3 bit，再按字节读 2 字节（跨字节边界逐位组装）
        var w = new BitWriter().Write(0b111, 3).Write(0x1234, 16);
        var r2 = w.Reader();
        Assert.Equal(0b111UL, r2.Take(3));
        Assert.Equal(new byte[] { 0x34, 0x12 }, r2.Bytes(2));

        var shortReader = new BitWriter().Write(0, 8).Reader();
        Assert.Null(BytesOrNull(ref shortReader, 2));
        Assert.Equal("TRUNCATED", LastDomainError);
        var shortReader2 = new BitWriter().Write(0, 8).Reader();
        Assert.Null(BytesOrNull(ref shortReader2, -1));
    }

    private static string? LastDomainError;
    private static byte[]? BytesOrNull(ref DpsBitReader r, int n)
    {
        try { LastDomainError = null; return r.Bytes(n); }
        catch (DpsWireException ex) { LastDomainError = ex.DomainCode; return null; }
    }

    [Fact]
    public void BitReader_Boolean_RequiresExactlyZeroOrOne()
    {
        Assert.False(new BitWriter().Write(0, 32).Reader().Boolean());
        Assert.True(new BitWriter().Write(1, 32).Reader().Boolean());

        var bad = new BitWriter().Write(2, 32).Reader();
        string? code = null;
        try { bad.Boolean(); } catch (DpsWireException ex) { code = ex.DomainCode; }
        Assert.Equal("INVALID_VALUE", code);

        var soft = new BitWriter().Write(2, 32).Reader(soft: true);
        Assert.False(soft.Boolean());
        Assert.True(soft.Failed);
    }

    [Fact]
    public void BitReader_Present_MustBeOne()
    {
        var ok = new BitWriter().Write(1, 1).Write(0, 3).Reader();
        ok.Present();
        Assert.Equal(1, ok.Position);

        var bad = new BitWriter().Write(0, 8).Reader();
        string? code = null;
        try { bad.Present(); } catch (DpsWireException ex) { code = ex.DomainCode; }
        Assert.Equal("UNSUPPORTED", code);
    }

    [Fact]
    public void BitReader_String_EmptyAsciiAndUtf16()
    {
        // 空串：长度 0
        var empty = new BitWriter().Write(0, 32).Reader();
        Assert.Equal("", empty.String());

        // ASCII："ABC\0" → n=4
        var ascii = new BitWriter().Write(4, 32).Ascii("ABC\0").Reader();
        Assert.Equal("ABC", ascii.String());

        // UTF16：n=-3 → 3 个 char：'你','好','\0'
        var utf16 = new BitWriter().WriteSigned(-3, 32).Write(0x4F60, 16).Write(0x597D, 16).Write(0, 16).Reader();
        Assert.Equal("你好", utf16.String());
    }

    private static string? StringDomain(BitWriter w)
    {
        var r = w.Reader();
        try { r.String(); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    [Fact]
    public void BitReader_String_RejectsMalformed()
    {
        // ASCII 缺少终止 0
        Assert.Equal("UNSUPPORTED", StringDomain(new BitWriter().Write(3, 32).Ascii("ABC")));

        // 非 ASCII 字节
        Assert.Equal("UNSUPPORTED", StringDomain(new BitWriter().Write(2, 32).Bytes(0x80, 0x00)));

        // UTF16 缺少终止符
        Assert.Equal("INVALID_VALUE", StringDomain(new BitWriter().WriteSigned(-2, 32).Write('A', 16).Write('B', 16)));

        // 超长
        Assert.Equal("BUDGET_EXCEEDED", StringDomain(new BitWriter().Write(4097, 32)));
        Assert.Equal("BUDGET_EXCEEDED", StringDomain(new BitWriter().WriteSigned(-4097, 32)));
    }

    private static string? CountDomain(BitWriter w, int bits, int minBitsPerItem)
    {
        var r = w.Reader();
        try { r.Count(bits, minBitsPerItem); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    [Fact]
    public void BitReader_Count_EnforcesUpperBoundAndBitBudget()
    {
        var ok = new BitWriter().Write(3, 10).Write(0, 40).Reader();
        Assert.Equal(3, ok.Count(10, 8));

        var zero = new BitWriter().Write(0, 10).Reader();
        Assert.Equal(0, zero.Count(10, 8));

        Assert.Equal("BUDGET_EXCEEDED", CountDomain(new BitWriter().Write(1025, 16), 16, 1));
        Assert.Equal("TRUNCATED", CountDomain(new BitWriter().Write(3, 10).Write(0, 8), 10, 8));
    }

    [Fact]
    public void BitReader_Packed_Varint7BitGroups()
    {
        // 300 = 0b10_0101_100 → 低 7 位 0x2C 带续位 → (0x2C<<1)|1 = 0x59，高位 2 → 0x04
        var r = new BitWriter().Bytes(0x59, 0x04).Reader();
        Assert.Equal(300u, r.Packed());
        Assert.Equal(16, r.Position);

        var zero = new BitWriter().Bytes(0x00).Reader();
        Assert.Equal(0u, zero.Packed());

        Assert.Equal("INVALID_VALUE", PackedDomain(new BitWriter().Bytes(0x01, 0x01, 0x01, 0x01, 0x01)));
    }

    private static string? PackedDomain(BitWriter w)
    {
        var r = w.Reader();
        try { r.Packed(); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    private static string? Packed64Domain(BitWriter w)
    {
        var r = w.Reader();
        try { r.Packed64(); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    [Fact]
    public void BitReader_Packed64_UsesTenBytes()
    {
        var r = new BitWriter().Bytes(0x59, 0x04).Reader();
        Assert.Equal(300UL, r.Packed64());

        Assert.Equal("INVALID_VALUE", Packed64Domain(new BitWriter().Bytes(0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01)));

        // 第 10 字节 (b>>1) 只能 ≤1：0x04 → 2 → 越界
        Assert.Equal("INVALID_VALUE", Packed64Domain(new BitWriter().Bytes(0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x04)));
    }

    [Fact]
    public void BitReader_Name_HardcodedAndTextBranches()
    {
        // hardcoded: 1 bit 标志 =1，然后 packed id 42 → 0x54
        var hard = new BitWriter().Write(1, 1).Bytes(0x54).Reader();
        var n1 = hard.Name();
        Assert.Equal(42u, n1.Hardcoded);
        Assert.Null(n1.Text);
        Assert.Equal(0u, n1.Number);

        // text: 标志=0，String "Hero"，随后 32 位编号 7
        var text = new BitWriter().Write(0, 1).Write(5, 32).Ascii("Hero\0").Write(7, 32).Reader();
        var n2 = text.Name();
        Assert.Null(n2.Hardcoded);
        Assert.Equal("Hero", n2.Text);
        Assert.Equal(7u, n2.Number);
    }

    [Fact]
    public void BitReader_Actor_FlagsSelectNameOrFields_AndFieldsAreSortedByOffset()
    {
        // flags = 0b011：带 Name，且带可选的偏移 36 字段
        var w = new BitWriter().Write(0b011, 3).Write(0, 1).Write(5, 32).Ascii("Hero\0").Write(7, 32).Write(99, 32);
        var actor = w.Reader().Actor();
        Assert.Equal(0b011, actor.Flags);
        Assert.Equal("Hero", actor.Name!.Text);
        Assert.Single(actor.Fields);
        Assert.Equal((36, 99u), actor.Fields[0]);

        // flags = 0b010：无 Name，读 7 个固定字段（按 0,4,8,12,20,24,16 顺序写入 1..7）+ 偏移 36 的 8
        var w2 = new BitWriter().Write(0b010, 3);
        for (uint v = 1; v <= 8; v++) w2.Write(v, 32);
        var actor2 = w2.Reader().Actor();

        Assert.Null(actor2.Name);
        Assert.Equal(8, actor2.Fields.Length);
        Assert.All(actor2.Fields.Take(7), f => Assert.Equal(0, f.Offset % 4));
        // 排序后偏移升序，且偏移 16 的字段拿到了第 7 个值 (v=7)，偏移 20 拿到 v=5
        Assert.Equal(16, actor2.Fields[4].Offset);
        Assert.Equal(7u, actor2.Fields[4].Value);
        Assert.Equal(20, actor2.Fields[5].Offset);
        Assert.Equal(5u, actor2.Fields[5].Value);
        Assert.Equal((36, 8u), actor2.Fields[7]);
    }

    [Fact]
    public void BitReader_Bounded_StopsWhenValuePlusMaskReachesMax()
    {
        // max=10，全 0 位：value+mask<10 读 4 次 (mask 1,2,4,8) 后 0+16>=10 停
        var zero = new BitWriter().Write(0, 16).Reader();
        Assert.Equal(0u, zero.Bounded(10));
        Assert.Equal(4, zero.Position);

        // 位序 1,0,0,1 → value = 1+8 = 9
        var nine = new BitWriter().Write(1, 1).Write(0, 1).Write(0, 1).Write(1, 1).Write(0, 8).Reader();
        Assert.Equal(9u, nine.Bounded(10));
        Assert.Equal(4, nine.Position);

        // max=1：不读任何位
        var one = new BitWriter().Write(0, 8).Reader();
        Assert.Equal(0u, one.Bounded(1));
        Assert.Equal(0, one.Position);
    }

    private static string? BlobDomain(BitWriter w, int n)
    {
        var r = w.Reader();
        try { r.Blob(n); return null; } catch (DpsWireException ex) { return ex.DomainCode; }
    }

    [Fact]
    public void BitReader_Blob_PacksBitsAndPadsTailWithZero()
    {
        // 10 位：bit0=1, bit1..9=0 → 第 2 字节只有低 2 位（全 0）
        var r = new BitWriter().Write(1, 1).Write(0, 9).Reader();
        var blob = r.Blob(10);
        Assert.Equal(new byte[] { 0x01, 0x00 }, blob);
        Assert.Equal(10, r.Position);

        Assert.Equal("TRUNCATED", BlobDomain(new BitWriter().Write(0, 8), 9));
        Assert.Equal("TRUNCATED", BlobDomain(new BitWriter().Write(0, 8), -1));
    }

    [Fact]
    public void BitReader_Finish_RejectsTrailingBits_AndMarkFailedSetsFlag()
    {
        var r = new BitWriter().Write(0, 8).Reader();
        r.Take(3);
        string? code = null;
        try { r.Finish(); } catch (DpsWireException ex) { code = ex.DomainCode; }
        Assert.Equal("TRAILING_BITS", code);

        var soft = new BitWriter().Write(0, 8).Reader(soft: true);
        soft.Take(3);
        soft.Finish();
        Assert.True(soft.Failed);

        var marked = new BitWriter().Write(0, 8).Reader(soft: true);
        marked.MarkFailed();
        Assert.True(marked.Failed);
    }

    // ───────────────────────── DpsName / DpsActorRef ─────────────────────────

    [Fact]
    public void DpsName_ValueEqualityAndHash()
    {
        var a = DpsName.FromHardcoded(5);
        var b = DpsName.FromHardcoded(5);
        var c = DpsName.FromText("5", 0);
        var d = DpsName.FromText("Hero", 3);

        Assert.True(a.Equals(b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(c));
        Assert.False(a.Equals(null));
        Assert.True(d.Equals((object)DpsName.FromText("Hero", 3)));
        Assert.False(d.Equals(DpsName.FromText("Hero", 4)));
    }

    [Fact]
    public void DpsActorRef_Key_AndEquality()
    {
        var named = new DpsActorRef(1, DpsName.FromHardcoded(5), Array.Empty<(int, uint)>());
        Assert.Equal("N:5:0", named.Key);

        var text = new DpsActorRef(1, DpsName.FromText("Hero", 7), Array.Empty<(int, uint)>());
        Assert.Equal("N:Hero:7", text.Key);

        var f1 = new DpsActorRef(0, null, new[] { (0, 1u), (4, 0xABu) });
        var f2 = new DpsActorRef(0, null, new[] { (0, 1u), (4, 0xABu) });
        var f3 = new DpsActorRef(2, null, new[] { (0, 1u), (4, 0xABu) });

        Assert.Equal("F:0=00000001,4=000000AB", f1.Key);
        Assert.True(f1.Equals(f2));
        Assert.Equal(f1.GetHashCode(), f2.GetHashCode());
        Assert.False(f1.Equals(f3)); // flags 不同
        Assert.False(f1.Equals(named));
    }

    // ───────────────────────── DpsWireLayout / ProtocolSchema ─────────────────────────

    [Fact]
    public void DpsWireLayout_Current_IsV8Profile()
    {
        var c = DpsWireLayout.Current;

        Assert.Equal(13, c.ComponentPrefix);
        Assert.Equal(3u, c.Channel);
        Assert.Equal(230u, c.FieldUpperExclusive);
        Assert.Equal(101u, c.RequestIndex);
        Assert.Equal(150u, c.SettlementIndex);
        Assert.Equal(7, c.NetfightTag);
        Assert.Equal(DpsSettlementFormat.V8, c.SettlementFormat);
        Assert.True(c.IsValid);
        Assert.Equal("u230/r101/s150/V8", c.Name);
    }

    [Fact]
    public void DpsWireLayout_IsValid_RejectsBoundaryViolations()
    {
        Assert.False(new DpsWireLayout(64, 3, 230, 101, 150, 7, DpsSettlementFormat.V8).IsValid);
        Assert.False(new DpsWireLayout(13, 3, 1, 0, 0, 7, DpsSettlementFormat.V8).IsValid);
        Assert.False(new DpsWireLayout(13, 3, 65537, 101, 150, 7, DpsSettlementFormat.V8).IsValid);
        Assert.False(new DpsWireLayout(13, 3, 230, 230, 150, 7, DpsSettlementFormat.V8).IsValid);
        Assert.False(new DpsWireLayout(13, 3, 230, 150, 150, 7, DpsSettlementFormat.V8).IsValid);
        Assert.False(new DpsWireLayout(13, 3, 230, 101, 231, 7, DpsSettlementFormat.V8).IsValid);
        Assert.True(new DpsWireLayout(63, 0, 2, 0, 1, 0, DpsSettlementFormat.V6).IsValid);
        Assert.True(new DpsWireLayout(0, 3, 65536, 101, 150, 7, DpsSettlementFormat.V7).IsValid);
    }

    [Fact]
    public void ProtocolSchema_LoadsFourProfilesFromAssets()
    {
        Assert.True(File.Exists(ProtocolSchema.Source), $"schema 未从 Assets 加载: {ProtocolSchema.Source}");
        Assert.Null(ProtocolSchema.LoadError);
        Assert.Equal(new[] { "v6-a", "v6-b", "v7", "v8" }, ProtocolSchema.Profiles.Select(p => p.Name));
        Assert.All(ProtocolSchema.Profiles, p => Assert.True(p.IsValid));
        Assert.All(ProtocolSchema.Profiles, p =>
        {
            Assert.Equal(13, p.ComponentPrefix);
            Assert.Equal(3u, p.Channel);
            Assert.Equal(7, p.NetfightTag);
            Assert.Equal(87, p.CoordinateFieldIndex);
            Assert.Equal(18, p.MapGroupFieldIndex);
        });

        var v8 = ProtocolSchema.Profiles.Single(p => p.Name == "v8");
        Assert.Equal(230u, v8.FieldUpperExclusive);
        Assert.Equal(101u, v8.RequestIndex);
        Assert.Equal(150u, v8.SettlementIndex);
        Assert.Equal("V8", v8.SettlementFormat);
    }

    [Fact]
    public void DpsWireLayout_KnownProfiles_AdaptedFromProtocolSchemaInOrder()
    {
        Assert.Null(DpsProtocolSchema.LoadError);
        Assert.Equal(4, DpsWireLayout.KnownProfiles.Count);
        Assert.Equal(
            new[] { "u219/r100/s142/V6", "u213/r100/s139/V6", "u219/r101/s146/V7", "u230/r101/s150/V8" },
            DpsWireLayout.KnownProfiles.Select(p => p.Name));
        Assert.Contains(DpsWireLayout.Current, DpsWireLayout.KnownProfiles);
    }

    [Fact]
    public void DpsCalibratedCodec_Guards()
    {
        var invalid = new DpsWireLayout(13, 3, 10, 20, 30, 7, DpsSettlementFormat.V8);
        Assert.Equal("INVALID_VALUE", Assert.Throws<DpsWireException>(() => new DpsCalibratedCodec(invalid)).DomainCode);

        var codec = new DpsCalibratedCodec(DpsWireLayout.Current);
        Assert.False(codec.MatchesRequest(1, DpsNameActor(1), new[] { DpsNameActor(2) }));
        Assert.False(codec.MatchesRequest(1, DpsNameActor(1), Array.Empty<DpsActorRef>()));

        Assert.Throws<DpsWireException>(() => codec.DecodeSettlement(ReadOnlySpan<byte>.Empty, 0, out _));
        Assert.Throws<DpsWireException>(() => codec.DecodeRequest(ReadOnlySpan<byte>.Empty, 0));
        codec.Reset(); // 空缓存 Reset 安全
    }

    private static DpsActorRef DpsNameActor(uint id) => new(1, DpsName.FromHardcoded(id), Array.Empty<(int, uint)>());

    // ───────────────────────── DpsCalibratedLedger ─────────────────────────

    private static DpsHit Hit(long msg, uint src, uint target, double dmg, uint? effect, DateTimeOffset time)
        => new(msg, src, target, dmg, 0f, effect, time);

    private static DpsCalibratedLedger LedgerWithSample(out DateTimeOffset now)
    {
        now = DateTimeOffset.UtcNow;
        var ledger = new DpsCalibratedLedger();
        ledger.ApplyBatch(new[]
        {
            Hit(1, 1003, 999, 1000, 111, now.AddSeconds(-10)),
            Hit(2, 1003, 999, 500, 111, now.AddSeconds(-9)),
            Hit(3, 1004, 999, 1700, 222, now.AddSeconds(-8)),
            Hit(4, 0, 1003, 300, 111, now.AddSeconds(-7)),   // SourceId=0 → 承受伤害
        });
        return ledger;
    }

    [Fact]
    public void Ledger_Summary_SplitsOutgoingAndIncoming_AndAggregatesByCharAndSkill()
    {
        var ledger = LedgerWithSample(out _);

        var s = ledger.BuildSummary();

        Assert.Equal(4, ledger.HitCount);
        Assert.Equal("active", s.DpsTimeMode);
        Assert.Equal(3200, s.TotalDamage, 6);
        Assert.Equal(300, s.TotalDamageTaken, 6);
        Assert.Equal(1700, s.MaxHpReduction, 6);
        Assert.Equal(3ul, s.TotalHits);
        Assert.InRange(s.DurationSeconds, 9.5, 11.0);
        Assert.Equal(3200 / s.DurationSeconds, s.TotalDps, 6);
        Assert.False(s.Abyss.Detected);

        Assert.Equal(2, s.Characters.Count);
        var top = s.Characters[0];
        Assert.Equal(1004u, top.CharId);
        Assert.Equal(DpsCharacterTable.GetName(1004) ?? "#1004", top.Name);
        Assert.Equal(1700, top.Damage, 6);
        Assert.Equal(1ul, top.Hits);
        Assert.Equal(1700 / s.DurationSeconds, top.Dps, 6);
        Assert.Equal(1700.0 / 3200 * 100, top.DamageSharePercent, 6);
        Assert.Equal(1003u, s.Characters[1].CharId);
        Assert.Equal(1500, s.Characters[1].Damage, 6);
        Assert.Equal(2ul, s.Characters[1].Hits);
        Assert.Equal(1500.0 / 3200 * 100, s.Characters[1].DamageSharePercent, 6);

        Assert.Equal(2, s.Skills.Count);
        Assert.Equal(1004u, s.Skills[0].CharId);
        Assert.Equal(DpsCharacterTable.GetName(1004) ?? "#1004", s.Skills[0].CharName);
        Assert.Equal(1700, s.Skills[0].Damage, 6);
        Assert.Equal(1ul, s.Skills[0].Hits);
        Assert.Equal(DpsSkillTable.GetDisplayName(222), s.Skills[0].Name);
        Assert.Equal(111u, s.Skills[1].CharId);
        Assert.Equal(DpsCharacterTable.GetName(1003) ?? "#1003", s.Skills[1].CharName);
        Assert.Equal(1500, s.Skills[1].Damage, 6);
        Assert.Equal(2ul, s.Skills[1].Hits);
        Assert.Equal(DpsSkillTable.GetDisplayName(111), s.Skills[1].Name);

        Assert.Equal("local-calibrated", s.Quality.Source);
        Assert.Equal(4ul, s.Quality.HitCount);
        Assert.Equal(3ul, s.Quality.OutgoingHits);
        Assert.Equal(3200, s.Quality.OutgoingDamage, 6);
        Assert.Equal(1ul, s.Quality.IncomingHits);
        Assert.Equal(300, s.Quality.IncomingDamage, 6);
        Assert.Equal(0ul, s.Quality.UnknownCharacterCount);
    }

    [Fact]
    public void Ledger_ApplyBatch_DedupsWholeBatchOnSameMessageAndTarget()
    {
        var ledger = LedgerWithSample(out var now);

        // 同一 (Message=1, TargetId=999) 已计 → 整批拒绝（即使批里还夹带了新的命中）
        ledger.ApplyBatch(new[]
        {
            Hit(1, 1003, 999, 999999, 111, now),
            Hit(99, 1003, 999, 50, 111, now),
        });

        Assert.Equal(4, ledger.HitCount);
        Assert.Equal(3200, ledger.BuildSummary().TotalDamage, 6);

        // 同 Message 但不同 TargetId → 不同命中，允许入账
        ledger.ApplyBatch(new[] { Hit(1, 1003, 888, 50, 111, now) });
        Assert.Equal(5, ledger.HitCount);
        Assert.Equal(3250, ledger.BuildSummary().TotalDamage, 6);
    }

    [Fact]
    public void Ledger_Apply_DoesNotDeduplicate()
    {
        var now = DateTimeOffset.UtcNow;
        var ledger = new DpsCalibratedLedger();

        ledger.Apply(Hit(1, 1003, 999, 100, null, now));
        ledger.Apply(Hit(1, 1003, 999, 100, null, now));

        Assert.Equal(2, ledger.HitCount);
        var s = ledger.BuildSummary();
        Assert.Equal(200, s.TotalDamage, 6);
        Assert.Empty(s.Skills); // 无 EffectIndex 不进入技能榜
    }

    [Fact]
    public void Ledger_Timeline_BucketsOutgoingOnly_AndComputesCumulative()
    {
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var ledger = new DpsCalibratedLedger();
        ledger.ApplyBatch(new[]
        {
            Hit(1, 1003, 999, 100, null, baseTime.AddSeconds(0.2)),
            Hit(2, 1003, 999, 200, null, baseTime.AddSeconds(0.8)),
            Hit(3, 1004, 999, 400, null, baseTime.AddSeconds(1.5)),
            Hit(4, 0, 1003, 999, null, baseTime.AddSeconds(1.8)), // 承受伤害不入时间线
        });

        var t = ledger.BuildTimeline();

        Assert.Equal("local-calibrated", t.BattleRecordId);
        Assert.Equal("v2", t.Generation);
        Assert.True(t.Complete);
        Assert.Equal(1.0, t.EffectiveBucketSeconds, 6);
        Assert.Equal(700, t.TotalDamage, 6);
        Assert.Equal(400, t.PeakDps, 6);
        Assert.Equal(2, t.Buckets.Count);
        Assert.Equal(0, t.Buckets[0].StartOffsetSeconds, 6);
        Assert.Equal(1, t.Buckets[0].EndOffsetSeconds, 6);
        Assert.Equal(300, t.Buckets[0].Damage, 6);
        Assert.Equal(300, t.Buckets[0].TeamDps, 6);
        Assert.Equal("2", t.Buckets[0].Hits);
        Assert.Equal(300, t.Buckets[0].CumulativeDamage, 6);
        Assert.Equal(1, t.Buckets[1].StartOffsetSeconds, 6);
        Assert.Equal(400, t.Buckets[1].Damage, 6);
        Assert.Equal(400, t.Buckets[1].TeamDps, 6);
        Assert.Equal("1", t.Buckets[1].Hits);
        Assert.Equal(700, t.Buckets[1].CumulativeDamage, 6);
        Assert.Equal(2.0, t.DurationSeconds, 6);
    }

    [Fact]
    public void Ledger_Timeline_EmptyWhenNoOutgoingHits()
    {
        var ledger = new DpsCalibratedLedger();
        ledger.Apply(Hit(1, 0, 1003, 123, null, DateTimeOffset.UtcNow));

        var t = ledger.BuildTimeline();

        Assert.Empty(t.Buckets);
        Assert.Equal(0, t.PeakDps, 6);
        Assert.Equal(0, t.TotalDamage, 6);
    }

    [Fact]
    public void Ledger_AxisPage_PaginatesWithCursorStrings()
    {
        var ledger = LedgerWithSample(out _);

        var page1 = ledger.BuildAxisPage(null, 2);
        Assert.True(page1.Complete);
        Assert.Equal("4", page1.TotalHits);
        Assert.Equal("2", page1.NextCursor);
        Assert.Equal(2, page1.Rows.Count);
        Assert.Equal("0", page1.Rows[0].Sequence);
        Assert.Equal("outgoing", page1.Rows[0].Direction);
        Assert.Equal(1003u, page1.Rows[0].CharacterId);
        Assert.Equal(DpsCharacterTable.GetName(1003) ?? "#1003", page1.Rows[0].CharacterName);
        Assert.Equal(1000, page1.Rows[0].Damage, 6);
        Assert.Equal(1000, page1.Rows[0].TotalDamage, 6);
        Assert.Equal(0, page1.Rows[0].RelativeTimeSeconds, 6);
        Assert.Equal("1", page1.Rows[1].Sequence);
        Assert.Equal(1.0, page1.Rows[1].RelativeTimeSeconds, 6); // -9s vs -10s

        var page2 = ledger.BuildAxisPage(page1.NextCursor, 2);
        Assert.Null(page2.NextCursor);
        Assert.Equal("4", page2.TotalHits);
        Assert.Equal(2, page2.Rows.Count);
        Assert.Equal("2", page2.Rows[0].Sequence);
        Assert.Equal("outgoing", page2.Rows[0].Direction);
        Assert.Equal(1004u, page2.Rows[0].CharacterId);
        Assert.Equal(1700, page2.Rows[0].Damage, 6);
        Assert.Equal("3", page2.Rows[1].Sequence);
        Assert.Equal("incoming", page2.Rows[1].Direction);
        Assert.Equal(0u, page2.Rows[1].CharacterId);
        Assert.Equal("#0", page2.Rows[1].CharacterName);
        Assert.Equal(300, page2.Rows[1].Damage, 6);

        // 非法游标视为 0；超出范围返回空页
        Assert.Equal(2, ledger.BuildAxisPage("not-a-number", 2).Rows.Count);
        var beyond = ledger.BuildAxisPage("10", 2);
        Assert.Empty(beyond.Rows);
        Assert.Null(beyond.NextCursor);
    }

    [Fact]
    public void Ledger_Reset_ClearsEverything()
    {
        var ledger = LedgerWithSample(out _);
        ledger.Reset();

        Assert.Equal(0, ledger.HitCount);
        var s = ledger.BuildSummary();
        Assert.Equal(0, s.TotalDamage, 6);
        Assert.Equal(0, s.TotalDamageTaken, 6);
        Assert.Empty(s.Characters);
        Assert.Empty(s.Skills);
        Assert.Equal(0ul, s.TotalHits);
        Assert.Equal(0, s.MaxHpReduction, 6);
        Assert.Empty(ledger.BuildTimeline().Buckets);
        Assert.Empty(ledger.BuildAxisPage(null, 10).Rows);
    }

    [Fact]
    public void Ledger_Empty_BuildsZeroSummary()
    {
        var s = new DpsCalibratedLedger().BuildSummary();

        Assert.Equal(0, s.TotalDamage, 6);
        Assert.Equal(0, s.TotalDps, 6);
        Assert.Equal(0, s.MaxHpReduction, 6);
        Assert.Empty(s.Characters);
        Assert.Empty(s.Skills);
        Assert.Equal(0ul, s.Quality.HitCount);
    }
}