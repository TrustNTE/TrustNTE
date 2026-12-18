using System;
using System.IO;
using System.Text;
using OpenCvSharp;
using TrustNTE.Tests.Core;
using TrustNTE.Tests.DebugTools;
using TrustNTE.Tests.Tools.ActivityProgress;
using TrustNTE.Tests.Tools.QEnergy;
using TrustNTE.Tests.Tools.HuanHe;
using TrustNTE.Tests.Tools.InputTest;
using TrustNTE.Helpers.MiniMap;

namespace TrustNTE.Tests
{
    public class ProgramTest
    {
        // ═══════════ 工具注册表：新增工具 = 在这里加一行 ═══════════
        private static readonly IDebugToolTest[] Tools =
        {
            new QEnergyToolTest(),              // Q 能量检测
            new ActivityToolTest(),             // 活跃度进度条检测
            new ActivityClaimClickerTest(),     // 活跃度执行情况
            new HuanHeToolTest(),               // 环合数值采集
            new RawInputClickTest(),            // WM_INPUT(Raw Input) 注入点击实验
            // new XxxTool(),                  // ← 以后新工具在这里加一行
        };

        [STAThread]
        public static void Main(string[] args)
        {
            // 强制控制台使用 UTF-8 编码，解决 Emoji 和状态字符乱码
            Console.OutputEncoding = Encoding.UTF8;

            // 离线回放回归：dotnet run --project TrustNTE.Tests -- --replay [pcap目录]
            // 不依赖截图无人机/游戏，逐包喂解码器跑四断言 + 两用例。
            if (args.Length > 0 && string.Equals(args[0], "--replay", StringComparison.OrdinalIgnoreCase))
            {
                var dir = args.Length > 1 ? args[1] : null;
                new TrustNTE.Tests.Position.PcapReplayTool(dir).Run(Console.WriteLine);
                return;
            }

            // 朝向匹配基准：对比全图 vs 局部锁定搜索的角度一致性与耗时
            // dotnet run --project TrustNTE.Tests -- --heading-bench [样本图目录]
            if (args.Length > 0 && string.Equals(args[0], "--heading-bench", StringComparison.OrdinalIgnoreCase))
            {
                RunHeadingBench(args.Length > 1 ? args[1] : null);
                return;
            }

            Console.WriteLine("========================================");
            Console.WriteLine("  TrustNTE 调试工具集");
            Console.WriteLine("========================================");
            for (int i = 0; i < Tools.Length; i++)
                Console.WriteLine($"  [{i + 1}] {Tools[i].Name,-16} {Tools[i].Description}");
            Console.WriteLine("  [0] 退出");
            Console.WriteLine("========================================");
            Console.Write("请输入编号: ");

            string? input = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(input) || input == "0") return;
            if (!int.TryParse(input, out int idx) || idx < 1 || idx > Tools.Length)
            {
                Console.WriteLine("无效编号。");
                return;
            }

            // 统一启动截图无人机，传给工具
            using var drone = new TestCaptureDrone();
            if (!drone.BindAndStart(50))
            {
                Console.WriteLine("❌ 启动失败，请确保异环游戏已运行。");
                return;
            }

            try
            {
                Tools[idx - 1].Run(drone);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n工具执行异常: {ex.Message}");
            }
            finally
            {
                Cv2.DestroyAllWindows();
            }
        }

        private static void RunHeadingBench(string? sampleDir)
        {
            sampleDir ??= Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "MapDebug", "MinimapSamples");
            var files = Directory.Exists(sampleDir)
                ? Directory.GetFiles(sampleDir, "minimap_*.png").OrderBy(f => f).ToArray()
                : Array.Empty<string>();
            if (files.Length == 0) { Console.WriteLine($"样本图目录为空: {sampleDir}"); return; }

            const int coarse = 10, fine = 2, tmpl = 48, margin = 6;
            Console.WriteLine($"样本数={files.Length}  目录={sampleDir}");
            Console.WriteLine($"参数: 粗步长={coarse}° 细步长={fine}° 模板={tmpl}px 局部外扩={margin}px");
            Console.WriteLine("------------------------------------------------------------");
            using var matcher = new ArrowHeadingMatcher();

            foreach (var file in files)
            {
                using var img = Cv2.ImRead(file, ImreadModes.Color);
                if (img.Empty()) { Console.WriteLine($"无法读取: {file}"); continue; }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var full = matcher.Match(img, coarse, fine, tmpl, out var fullReason);
                sw.Stop();
                var fullMs = sw.Elapsed.TotalMilliseconds;

                if (full == null) { Console.WriteLine($"{Path.GetFileName(file)} 全图匹配失败: {fullReason}"); continue; }

                int fullDeg = (full.Value.RotationDeg + 270) % 360;
                // 用全图结果中心作为上帧中心，跑不同外扩的局部匹配
                foreach (var m in new[] { 0, 2, 4, 6, 10 })
                {
                    sw.Restart();
                    var local = matcher.MatchAt(img, full.Value.ArrowCenter, m, coarse, fine, tmpl, out var localReason);
                    sw.Stop();
                    var localMs = sw.Elapsed.TotalMilliseconds;
                    if (local == null)
                    {
                        Console.WriteLine($"  {Path.GetFileName(file)} margin={m,2}: 失败 {localReason} ({localMs:F1}ms)");
                        continue;
                    }
                    int localDeg = (local.Value.RotationDeg + 270) % 360;
                    int diff = Math.Abs(fullDeg - localDeg); diff = diff > 180 ? 360 - diff : diff;
                    Console.WriteLine($"  {Path.GetFileName(file)} margin={m,2}: 全图{fullDeg}°({fullMs:F0}ms) 局部{localDeg}°({localMs:F1}ms) 角差={diff}° conf={local.Value.Confidence:F2} 提速={fullMs / Math.Max(0.01, localMs):F0}×");
                }
            }
            Console.WriteLine("------------------------------------------------------------");
        }
    }
}
