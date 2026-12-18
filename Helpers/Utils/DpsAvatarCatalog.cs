using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TrustNTE.Helpers.Utils
{
    /// <summary>
    /// DPS 角色头像目录:char_id → 头像 png 绝对路径(独立模块,与 CharacterCatalog 解耦)。
    /// 数据源:Assets\AvatarDataTable\AvatarDataTable.json(游戏本体拆包头像表)。
    /// 键=纯数字 char_id(角色头像);Fashion_/Like_/1/2(时装/羁遇/默认头像)自动排除。
    /// AssetPathName 尾段 player_XXX_256_1 ↔ 256 目录 player_XXX_256.png(先原名,再去 _1 兜底)。
    /// 查不到返回 null,调用方用属性色首字圆环兜底。
    /// 解析结果按 charId 缓存,避免 DPS 面板每次刷新(每秒 4 次)都去读盘解析 JSON。
    /// </summary>
    public static class DpsAvatarCatalog
    {
        private static readonly Lazy<Dictionary<string, string>> Map = new(Load);
        private static readonly Lazy<Dictionary<uint, string>> TableAvatars = new(LoadTableAvatars);
        private static readonly ConcurrentDictionary<uint, string?> Resolved = new();

        /// <summary>解析角色头像绝对路径;无表/无文件/非角色 ID 返回 null。</summary>
        public static string? Resolve(uint charId) => Resolved.GetOrAdd(charId, ResolveCore);

        private static string? ResolveCore(uint charId)
        {
            // ① 先查 AvatarDataTable.json 映射（player_XXX_256 系列）
            if (Map.Value.TryGetValue(charId.ToString(), out var p)) return p;

            // ①-b 按 charId 直查（如 1033 → player_1033_256.png，用户修正版头像）。
            //     仅当文件名恰好等于 charId 时命中；其它角色素材号是三位数(003/...)，不受影响。
            foreach (var size in new[] { "256", "200", "100" })
            {
                var direct = Path.Combine(AppContext.BaseDirectory,
                    "Assets", "AvatarDataTable", size, $"player_{charId}_{size}.png");
                if (File.Exists(direct)) return direct;
            }

            // ② 兜底：Nte_Dps/characters.json 的 avatar 字段（charId → player_XXX.png），
            //    覆盖 AvatarDataTable.json 未收录的 1033/1074/1075/1090 等角色。
            if (TableAvatars.Value.TryGetValue(charId, out var fromTable)) return fromTable;

            // ③ 最后兜底：Fashion 编号格式（256_Fashion_{charId}_0.png）。
            var baseDir256 = Path.Combine(AppContext.BaseDirectory, "Assets", "AvatarDataTable", "256");
            foreach (var name in new[]
            {
                $"256_Fashion_{charId}_0",
                $"Fashion_{charId}_0",
                $"256_Fashion_{charId}_1",
            })
            {
                var path = Path.Combine(baseDir256, name + ".png");
                if (File.Exists(path)) return path;
            }
            return null;
        }

        /// <summary>一次解析 characters.json 的 avatar 字段，按 256→200→100 目录序找变体并缓存。</summary>
        private static Dictionary<uint, string> LoadTableAvatars()
        {
            var dict = new Dictionary<uint, string>();
            var jsonPath = Path.Combine(AppContext.BaseDirectory,
                "Assets", "Nte_Dps", "characters.json");
            if (!File.Exists(jsonPath)) return dict;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                var root = doc.RootElement;
                var ch = root.TryGetProperty("characters", out var c) ? c : root;
                foreach (var prop in ch.EnumerateObject())
                {
                    if (!uint.TryParse(prop.Name, out var charId)) continue;
                    if (!prop.Value.TryGetProperty("avatar", out var av)) continue;
                    var avatar = av.GetString();
                    if (string.IsNullOrEmpty(avatar)) continue;

                    var stem = Path.GetFileNameWithoutExtension(avatar);
                    foreach (var candidate in NameVariants(stem))
                    {
                        string? found = null;
                        foreach (var size in new[] { "256", "200", "100" })
                        {
                            var path = Path.Combine(AppContext.BaseDirectory,
                                "Assets", "AvatarDataTable", size, candidate + ".png");
                            if (File.Exists(path)) { found = path; break; }
                        }
                        if (found is not null) { dict[charId] = found; break; }
                    }
                }
            }
            catch { /* 表损坏静默降级 */ }
            return dict;
        }

        private static IEnumerable<string> NameVariants(string stem)
        {
            yield return stem;
            if (stem.EndsWith("_1", StringComparison.Ordinal)) yield return stem[..^2];
            foreach (var suffix in new[] { "_256", "_100" }) yield return stem + suffix;
            foreach (var prefix in new[] { "200_", "256_", "100_" })
                if (stem.StartsWith(prefix, StringComparison.Ordinal))
                    yield return "256_" + stem[prefix.Length..];
        }

        private static Dictionary<string, string> Load()
        {
            var dict = new Dictionary<string, string>();
            try
            {
                var jsonPath = Path.Combine(AppContext.BaseDirectory,
                    "Assets", "AvatarDataTable", "AvatarDataTable.json");
                var pngDir = Path.Combine(AppContext.BaseDirectory,
                    "Assets", "AvatarDataTable", "256");
                if (!File.Exists(jsonPath)) return dict;

                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                var rows = doc.RootElement.TryGetProperty("rows", out var rowsEl) ? rowsEl : doc.RootElement;
                foreach (var prop in rows.EnumerateObject())
                {
                    if (!uint.TryParse(prop.Name, out var charId) || charId < 1003)
                        continue; // 排除 Fashion_/Like_ 与默认头像(1/2),角色 ID 均 ≥1003

                    var asset = prop.Value.GetProperty("BigImage")
                                          .GetProperty("AssetPathName").GetString();
                    if (string.IsNullOrEmpty(asset) || asset == "None") continue;

                    // "/Game/UI/UI_Icon/AvatarImage/.../player_kaesi1_256_1.player_kaesi1_256_1" → "player_kaesi1_256_1"
                    var stem = asset.Split('/')[^1].Split('.')[0];
                    foreach (var candidate in new[] { stem, stem.EndsWith("_1") ? stem[..^2] : stem })
                    {
                        var path = Path.Combine(pngDir, candidate + ".png");
                        if (File.Exists(path)) { dict[charId.ToString()] = path; break; }
                    }
                }
            }
            catch { /* 表损坏或缺文件时静默降级为首字圆环兜底 */ }
            return dict;
        }
    }
}