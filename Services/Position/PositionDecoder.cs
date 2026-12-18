using TrustNTE.Services.Net;

namespace TrustNTE.Services.Position
{
    /// <summary>
    /// 抓包坐标解码：公共 UE 传输层（Services/Net/UeNetTransport）拆帧 → 坐标字段 →
    /// 动态位宽三轴 (X,Y,Z) 厘米。
    /// 位布局（2026-12-08 全图 + 跳跃包验证）：
    ///   固定开销 41 位，w = (usedBits - 41) / 3，三轴各读 w 位有符号 @ bit 8 / 8+w / 8+2w。
    ///   实测 w=16/17/18/19/20。prefix 与端口随重连变化，字段号/字段上限由共享 schema 提供。
    /// 本文件只保留坐标语义；网络拆帧逻辑已合并到 Services/Net/UeNetTransport。
    /// </summary>
    internal static class PositionDecoder
    {
        /// <summary>默认坐标字段号（兼容旧回放工具；运行时以 schema profile 中的值为准）。</summary>
        public const int CoordinateFieldIndex = 87;

        /// <summary>默认世界组字段号（兼容旧回放工具；运行时以 schema profile 中的值为准）。</summary>
        public const int MapGroupFieldIndex = 18;

        /// <summary>一条候选定位配置：prefix / channel / 字段上限 / 服务端端口 / 字段号。</summary>
        internal sealed record WireProfile(
            byte Prefix,
            uint Channel,
            uint FieldUpper,
            ushort ServerPort,
            int CoordinateFieldIndex = 87,
            int MapGroupFieldIndex = 18)
        {
            public bool IsValid => Prefix < 64 && Channel < 64 && FieldUpper >= 2 && FieldUpper <= 65536;
        }

        internal readonly record struct WorldPoint(int X, int Y, int Z, int UsedBits, int Width);

        /// <summary>
        /// 公共 UE 传输层的定位侧薄封装：网络拆帧全部委托给 UeNetTransport，
        /// 字段语义（坐标 87 / 世界组 18）由调用方按 profile 判断。
        /// </summary>
        internal sealed class Transport
        {
            private readonly UeNetTransport _core = new();

            public void Clear() => _core.Clear();

            public void ParseFields(
                ReadOnlySpan<byte> data, WireProfile profile, bool inbound,
                Action<int, byte[], int, bool> onField)
            {
                if (!profile.IsValid) return;
                _core.ParseFields(data,
                    new UeNetProfile(profile.Prefix, profile.Channel, profile.FieldUpper),
                    inbound, onField);
            }
        }

        /// <summary>读一个字段的 w 位有符号整数（LSB-first）。</summary>
        private static int ReadAxis(ReadOnlySpan<byte> raw, int bitStart, int w)
        {
            uint v = 0;
            for (var i = 0; i < w; i++)
                v |= (uint)((raw[(bitStart + i) >> 3] >> ((bitStart + i) & 7)) & 1) << i;
            if (w < 32 && (v & (1u << (w - 1))) != 0) v -= 1u << w;
            return unchecked((int)v);
        }

        /// <summary>坐标字段 → (X,Y,Z)。usedBits 必须来自字段的真实位数。</summary>
        internal static bool TryDecodeCoordinate(ReadOnlySpan<byte> raw, int usedBits, out WorldPoint point)
        {
            point = default;
            var d = usedBits - 41;
            if (d < 0 || d % 3 != 0) return false;
            var w = d / 3;
            if (w < 8 || w > 24) return false;
            var needBits = 8 + 3 * w;
            if (usedBits < needBits || raw.Length * 8 < needBits) return false;
            var x = ReadAxis(raw, 8, w);
            var y = ReadAxis(raw, 8 + w, w);
            var z = ReadAxis(raw, 8 + 2 * w, w);
            point = new WorldPoint(x, y, z, usedBits, w);
            return true;
        }
    }
}