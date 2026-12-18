# 抽卡抓包解析模块说明（维护者 / 接手 AI 必读）

## 1. 模块职责

`Services\Gacha` 通过 Npcap 抓取抽卡相关网络流量，解析抽卡记录（`GachaRecord`），供抽卡分析页面统计。

> **接手第一步：先读 `Services\Gacha\Protocol\README.md`**。里面整理了 2026-12-17 实测的 UDP 30118、45B 请求布局、P12 响应块信封/行字段、`NTE_v1.3.usmap` RPC 枚举与记录结构对照、维护步骤和红线。这里只放模块级说明，避免两处文档不同步。

## 2. 关键文件

| 文件 | 作用 |
|---|---|
| `Services\Gacha\GachaCaptureService.cs` | 抓包解析主体：订阅公共 `PacketCaptureHub`（AllDevices + IncludeTcp）→ TCP 流重组、端口表路由、去重与扫描 → `GachaBlockParser` |
| `Services\Net\PacketCaptureHub.cs` | **公共抓包中心**：全进程唯一 Npcap 会话，解析链路层/IP 分片/IPv4/IPv6/UDP/TCP 后分发给订阅者 |
| `Services\Gacha\Protocol\GachaBlockParser.cs` | 协议块解析器（P12 版本），`ScanMarker(raw + shift8 全视图)` 扫描与解析 |
| `Services\Gacha\Protocol\GachaProtocolTypes.cs` | 协议指纹、信封常量、池归类规则（解析结果模型见 `Models\Gacha`） |
| `Services\Gacha\Protocol\GachaUsmapReference.cs` | 从 `NTE_v1.3.usmap` 提取的抽卡 RPC 枚举 ID / 记录结构字段（仅作协议对照，不参与解析） |
| `Services\Gacha\Protocol\README.md` | **完整协议文档**：45B 请求布局、P12 响应块、usmap 对照、维护流程与红线 |
| `Services\Gacha\Maps\GachaMapCatalog.cs` | 卡池/角色映射等展示数据 |
| `Models\Gacha\GachaCaptureConfig.cs` | 配置：网卡名（空=全部网卡）、默认端口表 `DefaultTargetPorts = "30031,10012,30230,30118"`、`GetPorts()` 等 |
| `Services\Interfaces\IGachaCaptureService.cs` | 对外接口与事件 |

## 3. 当前实现要点

- 启动前要求 `HTGame` 进程存在。
- 网卡选择：`config.NicName` 为空时向公共抓包中心订阅**全部网卡**（`AllDevices=true`），否则只订阅指定网卡；`IncludeTcp=true`，UDP/TCP 都接收。链路层解析、IP 分片重组已由公共抓包中心完成，不再在本模块维护。
- 端口表来自 `GachaCaptureConfig.GetPorts()`（默认含抽卡记录 UDP 主端口 `30118`）；UDP 单段当前对所有包做 marker 扫描，端口表主要影响 TCP 重组门控与日志；未命中的额外端口记录在 `_extraPorts`。
- 抽卡记录实测是 **UDP 30118 自定义块协议**；`30031` 是商店相关 TCP，不是抽卡记录。抽卡模块不接入 DPS/定位的 UE 位流层，只复用公共抓包中心。
- 自带 `TcpFlow` 重组（IP 分片重组由公共抓包中心完成）；解析器版本由 `GachaBlockParser.ParserVersion` 输出日志（应为 P12）。
- 去重：`_seenRecordIds` + `_dedupHash`。
- 事件：`EngineInfoChanged`、`CountersUpdated`、`RecordDecoded`。

## 4. 协议更新时怎么维护

详细取证与字段表见 `Protocol\README.md`，这里只列动作顺序：

1. 抓包新样本（在抽卡界面抽一次/翻页），确认端口、45B 请求长度与游标、响应 marker/信封/行布局是否变化。
2. 重新解包新版本并用 CUE4Parse 读取 `NTE_v1.3.usmap`，核对 `Protocol\README.md` 第 3 节的 RPC 枚举与记录结构字段。
3. 改代码并同步文档：
   - 只变端口/固定常量：改 `GachaProtocolTypes` / `GachaCaptureConfig`；
   - 变行布局或块帧：改 `GachaBlockParser`，并提升 `ParserVersion`（日志里的版本号用于核对）；
   - 变传输/重组：改 `GachaCaptureService`；
   - 同步更新 `Protocol\README.md` 和 `GachaUsmapReference.cs`。
4. 验证：编译 0 错误；回放 `D:\TrustNTE\UDP\抽卡记录.pcapng`；真实抓包查看 `[解包] 解析器版本 P??`、`CountersUpdated`、`RecordDecoded`，记录条数与内容应和实际抽卡次数一致。
5. 红线：不要主动伪造请求向服务器拉全量，不保存登录 token，不硬编码会话字节。

## 5. 统一抓包改造计划（与 DPS / Position 共用）

目标结构：单次抓包中心 → 按协议/端口分流 → 各功能解析器订阅。

**当前状态：第 1 步已完成（抽卡已接入 `Services\Net\PacketCaptureHub`）；共享 UE 传输层与 schema 改造也已完成（抽卡记录实测是 UDP 自定义块协议，不并入 DPS/定位的 UE 位流层；TCP 流重组保留作兼容）。**

1. ~~合并抓包中心~~（已完成）：`GachaCaptureService` 改为订阅公共抓包中心；链路层/IP 分片/TCP 序号由中心统一提供，抽卡的 TCP 流重组、UDP 单段扫描与 `GachaBlockParser` 仍保留在 Gacha 模块内。
2. **UE 传输层与共享 schema**：抽卡是 UDP 30118 自定义块协议，不并入 UE 位流层；但其版本标识（`ParserVersion` 等）与协议参数统一登记在 `Protocol\README.md` 与 `GachaUsmapReference.cs` 中，便于统一维护。
3. **改造约束**：保持 `IGachaCaptureService` 接口、`RecordDecoded` / `CountersUpdated` / `EngineInfoChanged` 事件与页面绑定不变；改造后回归验证一次真实抽卡抓包，确认记录条数与内容一致。