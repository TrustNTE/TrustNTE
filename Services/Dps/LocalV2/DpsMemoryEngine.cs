using System.Runtime.InteropServices;
using System.Text;
using TrustNTE.Services.Dps.LocalV2;

namespace TrustNTE.Services.Dps.Memory
{
    /// <summary>
    /// B 路线（内存兜底）核心：不解析网络协议，直接读游戏进程里已反序列化的对象。
    /// 分三层：
    ///   1) 进程与模块：OpenProcess + EnumProcessModules 取主模块基址（游戏 ASLR 后的实际加载地址）；
    ///   2) UE 反射：按 usmap/解包得到的类与属性名定位对象（GObjects 名字池遍历），
    ///      对象内字段有名字，不依赖结构体偏移，所以版本升级只需更新 usmap 映射而非逻辑；
    ///   3) 命中提取：读取战斗结算对象（目标：BP_PlayerControllerBase 的战斗组件 / 结算 RPC 参数），
    ///      产出 DpsHit 交给同一个 DpsCalibratedLedger，UI 无感知。
    /// 约束：只读（PROCESS_VM_READ | PROCESS_QUERY_INFORMATION），不注入、不写内存。
    /// </summary>
    internal sealed class DpsMemoryEngine : IDisposable
    {
        private IntPtr _process;
        private ulong _moduleBase;
        private int _pid;
        private bool _attached;
        private readonly object _gate = new();

        public bool IsAttached { get { lock (_gate) return _attached; } }
        public int Pid { get { lock (_gate) return _pid; } }
        public ulong ModuleBase { get { lock (_gate) return _moduleBase; } }
        public string? LastError { get; private set; }

        /// <summary>打开游戏进程并记录主模块基址。成功返回 true。</summary>
        public bool TryAttach(string exeName)
        {
            lock (_gate)
            {
                if (_attached) return true;
                try
                {
                    var proc = System.Diagnostics.Process.GetProcessesByName(
                        System.IO.Path.GetFileNameWithoutExtension(exeName)).FirstOrDefault();
                    if (proc is null) { LastError = "游戏进程未运行。"; return false; }

                    _pid = proc.Id;
                    _process = OpenProcess(ProcessAccessFlags.QueryInformation | ProcessAccessFlags.VirtualMemoryRead,
                        false, _pid);
                    if (_process == IntPtr.Zero) { LastError = "OpenProcess 失败（权限不足）。"; return false; }

                    if (!EnumProcessModules(_process, null, 0, out var needed))
                    {
                        LastError = "EnumProcessModules 探测失败。";
                        return false;
                    }
                    var modules = new IntPtr[needed / IntPtr.Size];
                    if (!EnumProcessModules(_process, modules, needed, out _) || modules.Length == 0)
                    {
                        LastError = "EnumProcessModules 读取失败。";
                        return false;
                    }
                    _moduleBase = (ulong)modules[0].ToInt64();
                    _attached = true;
                    LastError = null;
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    _attached = false;
                    return false;
                }
            }
        }

        /// <summary>读取任意进程内存。addr 为绝对虚拟地址，len 为字节数。</summary>
        public bool TryRead(ulong addr, Span<byte> buffer)
        {
            lock (_gate)
            {
                if (!_attached) return false;
                // P/Invoke 不能直接 marshal Span<T>，经租用数组中转。
                var temp = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
                try
                {
                    if (ReadProcessMemory(_process, (IntPtr)(long)addr, temp,
                        buffer.Length, out var read) == 0) return false;
                    temp.AsSpan(0, read).CopyTo(buffer);
                    return read == buffer.Length;
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(temp);
                }
            }
        }

        public T? Read<T>(ulong addr) where T : unmanaged
        {
            Span<byte> buf = stackalloc byte[Marshal.SizeOf<T>()];
            if (!TryRead(addr, buf)) return null;
            return MemoryMarshal.Read<T>(buf);
        }

        public ulong? ReadPointer(ulong addr) => Read<ulong>(addr);

        /// <summary>读以 0 结尾的 UTF-8/ANSI 字符串（UE FName/文本常见形式）。</summary>
        public string? ReadCString(ulong addr, int maxChars = 256)
        {
            if (maxChars <= 0) return null;
            var buf = new byte[maxChars];
            if (!TryRead(addr, buf)) return null;
            var end = Array.IndexOf(buf, (byte)0);
            if (end < 0) end = buf.Length;
            return Encoding.UTF8.GetString(buf, 0, end);
        }

        /// <summary>
        /// 战斗结算扫描：遍历战斗对象池，产出新增伤害。
        /// 实现说明：本骨架先提供稳定的数据源接口与 P/Invoke 基础。
        /// 具体对象路径需结合当前客户端的 SDK dump（可用 CUE4Parse + NTE_v1.3.usmap 导出）确定；
        /// 在拿到 BP_PlayerControllerBase / 结算组件地址前，该方法返回空列表并记录待定位状态。
        /// </summary>
        public IReadOnlyList<DpsHit> PollHits()
        {
            lock (_gate)
            {
                if (!_attached) return Array.Empty<DpsHit>();

                // TODO(定位)：以下偏移来自 UE 反射结构，需按当前版本 dump 校准：
                //   GObjects 地址 = 模块基址 + GObjectsOffset
                //   GObjects[Obj] → UObject { ClassPrivate*, NamePrivate(FName), OuterPrivate* }
                //   找到 PlayerController → 战斗组件 → 结算队列/数组 → 逐条读 DpsHit 字段。
                // 当前骨架不产出虚假数据；一旦定位完成，这里填充命中即可让 UI 正常显示。
                LastError = "战斗对象尚未定位（需要当前客户端 SDK dump 标定 GObjects/结算组件偏移）。";
                return Array.Empty<DpsHit>();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_process != IntPtr.Zero) CloseHandle(_process);
                _process = IntPtr.Zero;
                _attached = false;
            }
        }

        #region Win32 P/Invoke
        [Flags]
        private enum ProcessAccessFlags : uint
        {
            QueryInformation = 0x0400,
            VirtualMemoryRead = 0x0010
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(ProcessAccessFlags access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int ReadProcessMemory(IntPtr process, IntPtr baseAddress,
            [Out] byte[] buffer, int size, out int bytesRead);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EnumProcessModules(IntPtr process, [In, Out] IntPtr[]? modules,
            int size, out int needed);
        #endregion
    }
}