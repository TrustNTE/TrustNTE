using System;
using System.Collections.Generic;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Tests.Fakes
{
    /// <summary>
    /// 记录型日志服务：只把日志文本按顺序收集起来，供测试断言“某条路径是否输出了日志”。
    /// 不依赖 WPF，可在没有 Application 的单元测试里直接使用。
    /// </summary>
    public sealed class RecordingLogService : ILogService
    {
        public List<string> Lines { get; } = new();
        public event Action<string>? OnLogReceived;

        public bool IsEnabled { get; set; } = true;
        public bool VerboseEnabled { get; set; }
        public bool TraceEnabled { get; set; }

        public void Log(string message) => Lines.Add(message);
        public void LogDebug(string message) => Lines.Add(message);
        public void LogInfo(string message) => Lines.Add(message);
        public void LogWarning(string message) => Lines.Add(message);
        public void LogError(string message) => Lines.Add(message);
        public void LogTrace(string message) => Lines.Add(message);
        public void LogCapture(string message) => Lines.Add(message);

        public int ClearLogFiles() => 0;

        /// <summary>统计包含指定片段的日志条数。</summary>
        public int Count(string fragment)
        {
            int n = 0;
            foreach (var l in Lines) if (l.Contains(fragment, StringComparison.Ordinal)) n++;
            return n;
        }
    }
}
