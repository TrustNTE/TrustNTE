using TrustNTE.Services.Net;

namespace TrustNTE.Services.Dps.LocalV2
{
    /// <summary>
    /// DPS 侧对公共协议 schema（Services/Net/ProtocolSchema）的适配：
    /// 把共享的 ProtocolProfile 转成 DPS 专用的 DpsWireLayout。
    /// </summary>
    internal static class DpsProtocolSchema
    {
        public static string Source => ProtocolSchema.Source;
        public static string? LoadError => ProtocolSchema.LoadError;

        public static IReadOnlyList<DpsWireLayout> LoadProfiles()
        {
            var result = new List<DpsWireLayout>();
            foreach (var p in ProtocolSchema.Profiles)
            {
                if (!Enum.TryParse<DpsSettlementFormat>(p.SettlementFormat, true, out var format))
                    continue;
                var layout = new DpsWireLayout(
                    p.ComponentPrefix, p.Channel, p.FieldUpperExclusive,
                    p.RequestIndex, p.SettlementIndex, p.NetfightTag, format);
                if (layout.IsValid) result.Add(layout);
            }
            if (result.Count > 0) return result;

            // schema 中 DPS 字段全部无法识别时退回 v8 内置，保证 DPS 可启动。
            return new[]
            {
                new DpsWireLayout(13, 3, 230, 101, 150, 7, DpsSettlementFormat.V8)
            };
        }
    }
}