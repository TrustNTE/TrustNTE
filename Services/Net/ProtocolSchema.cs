using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TrustNTE.Services.Net
{
    /// <summary>一条协议版本配置（来自 Assets/Nte_Dps/protocol_schema.json）。</summary>
    internal sealed record ProtocolProfile(
        string Name,
        byte ComponentPrefix,
        uint Channel,
        uint FieldUpperExclusive,
        uint RequestIndex,
        uint SettlementIndex,
        byte NetfightTag,
        string SettlementFormat,
        int CoordinateFieldIndex,
        int MapGroupFieldIndex)
    {
        public bool IsValid =>
            ComponentPrefix < 64 &&
            Channel < 64 &&
            FieldUpperExclusive >= 2 && FieldUpperExclusive <= 65536 &&
            RequestIndex < FieldUpperExclusive &&
            SettlementIndex < FieldUpperExclusive &&
            RequestIndex != SettlementIndex &&
            CoordinateFieldIndex >= 0 &&
            MapGroupFieldIndex >= 0;
    }

    /// <summary>
    /// 公共协议 schema 加载器：定位 / DPS 共用同一份版本配置。
    /// 文件缺失或损坏时回退到内置配置，绝不让功能因配置问题无法启动。
    /// </summary>
    internal static class ProtocolSchema
    {
        public const string RelativePath = @"Assets\Nte_Dps\protocol_schema.json";
        public const int DefaultCoordinateFieldIndex = 87;
        public const int DefaultMapGroupFieldIndex = 18;

        private static readonly ProtocolProfile[] BuiltIn =
        {
            BuiltInProfile("v6-a", 219, 100, 142, "V6"),
            BuiltInProfile("v6-b", 213, 100, 139, "V6"),
            BuiltInProfile("v7", 219, 101, 146, "V7"),
            BuiltInProfile("v8", 230, 101, 150, "V8")
        };

        private static ProtocolProfile BuiltInProfile(string name, uint upper, uint req, uint set, string format)
            => new(name, 13, 3, upper, req, set, 7, format,
                DefaultCoordinateFieldIndex, DefaultMapGroupFieldIndex);

        public static string Source { get; private set; } = "built-in";
        public static string? LoadError { get; private set; }
        public static IReadOnlyList<ProtocolProfile> Profiles { get; } = Load();

        private static IReadOnlyList<ProtocolProfile> Load()
        {
            var path = Path.Combine(AppContext.BaseDirectory, RelativePath);
            try
            {
                if (!File.Exists(path)) return BuiltIn;
                using var stream = File.OpenRead(path);
                var doc = JsonSerializer.Deserialize<SchemaDocument>(stream,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip });
                var loaded = new List<ProtocolProfile>();
                if (doc?.Profiles is not null)
                {
                    foreach (var p in doc.Profiles)
                    {
                        var profile = p.ToProfile();
                        if (profile is not null && profile.IsValid) loaded.Add(profile);
                    }
                }
                if (loaded.Count == 0)
                    throw new InvalidDataException("schema 中没有有效 profiles。");

                Source = path;
                LoadError = null;
                return loaded.Distinct().ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or InvalidOperationException or FormatException)
            {
                Source = "built-in";
                LoadError = ex.Message;
                return BuiltIn;
            }
        }

        private sealed class SchemaDocument
        {
            public int SchemaVersion { get; set; }
            public List<ProfileDocument>? Profiles { get; set; }
        }

        private sealed class ProfileDocument
        {
            public string? Name { get; set; }
            public byte ComponentPrefix { get; set; }
            public uint Channel { get; set; }
            public uint FieldUpperExclusive { get; set; }
            public uint RequestIndex { get; set; }
            public uint SettlementIndex { get; set; }
            public byte NetfightTag { get; set; }
            public string SettlementFormat { get; set; } = "";
            public PositionDocument? Position { get; set; }

            public ProtocolProfile? ToProfile()
            {
                if (string.IsNullOrWhiteSpace(SettlementFormat)) return null;
                return new ProtocolProfile(
                    string.IsNullOrWhiteSpace(Name) ? $"u{FieldUpperExclusive}/r{RequestIndex}/s{SettlementIndex}/{SettlementFormat}" : Name!,
                    ComponentPrefix,
                    Channel,
                    FieldUpperExclusive,
                    RequestIndex,
                    SettlementIndex,
                    NetfightTag,
                    SettlementFormat.ToUpperInvariant(),
                    Position?.CoordinateFieldIndex ?? DefaultCoordinateFieldIndex,
                    Position?.MapGroupFieldIndex ?? DefaultMapGroupFieldIndex);
            }
        }

        private sealed class PositionDocument
        {
            public int? CoordinateFieldIndex { get; set; }
            public int? MapGroupFieldIndex { get; set; }
        }
    }
}