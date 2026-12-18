# 抓包定位模块说明（维护者 / 接手 AI 必读）

## 1. 模块职责

`Services\Position` 通过抓包解码玩家世界坐标并换算成地图像素，发布 `PositionChanged` 事件；同时用 `Acquire/Release` 租约机制管理抓包会话启停（所有者：`Engine`、`MapPage`、`Recorder` 等）。

## 2. 关键文件

| 文件 | 作用 |
|---|---|
| `Services\Position\PositionService.cs` | 服务主体：抓包回调、prefix/端口候选探测、锁定配置、坐标发布、地标/区域计算、租约管理 |
| `Services\Position\PositionDecoder.cs` | 自包含解码器：`BitReader`、UE 网络层 `Transport`、`TryDecodeCoordinate`（field 87 三轴坐标）、字段常量 |
| `Services\Position\PositionCaptureSource.cs` | 定位抓包入口：订阅公共 `PacketCaptureHub`（不再自己打开网卡） |
| `Services\Net\PacketCaptureHub.cs` | **公共抓包中心**：进程内唯一 Npcap 会话，DPS / 定位 / 抽卡共用 |
| `Services\Net\UeNetTransport.cs` | **公共 UE 传输层**：定位与 DPS LocalV2 共用；`PositionDecoder.Transport` 只是它的薄封装 |
| `Services\Net\ProtocolSchema.cs` + `Assets\Nte_Dps\protocol_schema.json` | **共享协议 schema**：候选版本的字段上限、channel、坐标字段号 / 世界组字段号从这里读 |
| `Services\Position\PositionCaptureLogger.cs` | `Logs\CapturePosition_*.log` 逐帧记录 |
| `Models\Position\PositionCaptureConfig.cs` | 可调参数（网卡、锁定帧数、日志节流等）；注释注明协议常量不在此 |

## 3. 当前协议逻辑

- `PositionDecoder.CoordinateFieldIndex = 87`、`MapGroupFieldIndex = 18` 现在只是**默认值/旧回放工具兼容常量**；运行时字段号来自 `protocol_schema.json` 每个 profile 的 `position.coordinateFieldIndex` / `position.mapGroupFieldIndex`。
- `PositionService.BuildCandidates`：从 `ProtocolSchema.Profiles`（当前 4 套：v6-a / v6-b / v7 / v8）枚举 `fieldUpperExclusive`、`channel`、字段号，与观察到的 srcPort / dstPort 组合成候选 `WireProfile` —— 字段上限不再写死 219。
- `prefix = payload[0] & 0x3F`，每条连接动态取。
- 候选端口：srcPort / dstPort 都试；`inbound = srcPort == ServerPort`。
- 命中计分：同一 `(prefix, ServerPort, fieldUpper, ...)` 连续命中达到 `_cfg.LockFrameCount` 即锁定 `_lockedProfile`。
- 坐标位布局：`usedBits` 中固定开销 41 位，`w = (usedBits - 41) / 3`，X/Y/Z 从 bit 8 起各读 `w` 位有符号（LSB-first）；实测 w=16..20。
- 世界组签名：按 `usedBits`（741=main / 597=4n / 789=bank）等识别地图组，一期只写 TRACE 不切图。

## 4. 协议更新时怎么维护

1. 协议版本参数变化（最常见）：改 `Assets\Nte_Dps\protocol_schema.json` 中的 profile（或新增一条），定位与 DPS 同时生效，不用改 C#。
   - 新版本如果字段号/字段上限变了，在对应 profile 里改 `fieldUpperExclusive`、`position.coordinateFieldIndex`、`position.mapGroupFieldIndex`。
   - 字段上限已不再写死在 `PositionService`，请勿在代码里重新硬编码。
2. 坐标位布局变化：改 `PositionDecoder.TryDecodeCoordinate` / `ReadAxis`。
3. UE 网络层变化：改公共 `Services\Net\UeNetTransport.cs`（会同时影响 DPS，改前先回归 `NIXIA.pcapng`）。
4. 用真实抓包回放验证：`TrustNTE.Tests\Position\PcapReplayTool.cs`（内部工具）可逐包喂给 `PositionDecoder.Transport` 检查字段数与坐标。
5. 排查：看 `Logs\CapturePosition_*.log` 和 TRACE 面板；10 秒无任何包会打 WARNING 提示网卡可能选错。

## 5. 统一抓包改造计划（与 DPS / Gacha 共用）

1. **已完成：合并抓包中心**：`PositionCaptureSource` 已改为订阅 `Services\Net\PacketCaptureHub`；定位保留 `Acquire/Release` 租约语义，底层公共抓包中心按订阅句柄引用计数自动启停。
2. **已完成：合并 UE 传输层与共享 schema**：`PositionDecoder.Transport` 已改为委托 `Services\Net\UeNetTransport`；定位候选配置从 `protocol_schema.json` 读取，不再写死 219。
3. **已完成：抽卡接入公共抓包中心**：抽卡与定位/DPS 共用同一个抓包中心。

改造约束：
- 不要破坏 `PositionChanged` 事件、`Latest`、`ProfileText`、`FrameCount` 等对外接口。
- 锁定阈值、坐标合理性校验、租约名义（`Engine` / `MapPage` / `Recorder`）保持不变。
- 合并后先用真实 pcap 对比改造前的坐标输出（X/Y/Z、px/py）确保一致。