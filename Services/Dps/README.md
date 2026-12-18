# DPS 抓包解析模块说明（维护者 / 接手 AI 必读）

## 1. 模块职责

`Services\Dps` 负责战斗伤害统计的数据来源与协议解析，两条路线：

- **A 路线（主用，抓包）**：`Services\Dps\LocalV2` + `Services\Dps\Local`，抓 UDP 流量，按版本化协议配置解码请求与结算，聚合入账后每 250ms 推 `DpsBattleSummaryDto` 给 UI。
- **B 路线（兜底，内存）**：`Services\Dps\LocalV2\DpsMemoryEngine.cs`，抓包长时间无结算时，只读打开游戏进程（`HTGame.exe`）读取已反序列化的战斗数据。**当前只完成进程打开/读内存基础，`PollHits()` 尚未定位战斗对象，返回空列表。**

DI 注册在 `App.xaml.cs`：`services.AddSingleton<IDpsCoreService, DpsLocalEngineV2>();`

## 2. 关键文件

| 文件 | 作用 |
|---|---|
| `Assets\Nte_Dps\protocol_schema.json` | **共享协议 schema**：声明所有已标定 profile（DPS 请求/结算字段 + 定位字段），改协议参数优先改这里 |
| `Services\Net\ProtocolSchema.cs` | 公共 schema 加载器（定位与 DPS 共用）；文件缺失/损坏时回退内置 4 套配置 |
| `Services\Net\UeNetTransport.cs` | **公共 UE 传输层**：UDP → prefix 校验 → bunch 拆帧 → 分片重组 → 原始字段回调；LocalV2 与定位共用 |
| `Services\Net\PacketCaptureHub.cs` | **公共抓包中心**：全进程一次 Npcap 会话，链路层/IP 分片/UDP/TCP 解析后分发给订阅者；DPS/定位/抽卡共用 |
| `Services\Dps\LocalV2\DpsProtocolSchema.cs` | DPS 侧适配：把公共 `ProtocolProfile` 转成 `DpsWireLayout` |
| `Services\Dps\LocalV2\DpsWireLayout.cs` | 布局记录 `DpsWireLayout`、枚举 `DpsSettlementFormat { V6, V7, V8 }`；`KnownProfiles` 来自共享 schema |
| `Services\Dps\LocalV2\DpsCalibratedCodec.cs` | 位流解码器：请求解码缓存、结算解码、请求/结算完整配对、妮夏旧索引别名 |
| `Services\Dps\LocalV2\DpsCalibratedLedger.cs` | 入账账本：按 `(Message, TargetId)` 去重（`ApplyBatch`），聚合输出摘要 |
| `Services\Dps\LocalV2\DpsLocalEngineV2.cs` | 引擎：抓包回调、每条连接并行多 lane 探测、唯一合格配置选定、内存兜底切换 |
| `Services\Dps\Local\DpsCaptureSource.cs` | DPS 抓包入口：实时抓包订阅公共 `PacketCaptureHub`；保留 `Replay(path, handler)` 用于 pcap 离线回放 |
| `Services\Dps\Local\DpsTransportDecoder.cs` | 旧版 `DpsLocalEngine` 使用的 UE 拆帧（保留兼容，不再新增功能）；LocalV2 已改用 `Services\Net\UeNetTransport.cs` |
| `Services\Dps\LocalV2\DpsMemoryEngine.cs` | B 路线只读内存引擎 |
| `Assets\Nte_Dps\characters.json` / `skill_effects.json` | 角色（31 个）与技能效果名（7410 条）数据 |
| `Assets\AvatarDataTable\256\*.png` | 角色头像（如 `Characterawaken_Nitsa_100.png`、`256_Fashion_1044_0.png`） |

## 3. A 路线数据流（必须保持的语义）

1. `DpsCaptureSource` 收到 UDP payload，引擎取 `prefix = payload[0] & 0x3F`，以 `(local, remote, localPort, remotePort, prefix)` 归入一条 `FlowState`。**不要加服务器 IP / prefix 白名单过滤**，会挡掉真实伤害包。
2. 每条连接为 schema 中每套 profile 建一条 `LaneState`（各自独立的 `DpsTransportDecoder` + `DpsCalibratedCodec`）。
3. 出站字段 `index == layout.RequestIndex` → `DecodeRequest`，按 message 缓存 `(Source, Target, EffectIndex)`。
4. 入站字段 `index == layout.SettlementIndex` → `DecodeSettlement`，只有与缓存请求在 message/source/target/effect 上完整配对时 `completePairing = true`，该 lane 标记 `Qualified`。
5. **选型**：某条流恰好只有 1 条 lane 合格 → `Selected=true`，只保留它、丢弃其余 lane、回放 `Pending` 缓存命中；多条合格记录 `AMBIGUOUS` 诊断；0 条继续探测。
6. 未选定前命中只进 `lane.Pending` 不发布；选定后 `_ledger.ApplyBatch(hits)`。
7. `TickSummary` 每 250ms 推 `BattleSummaryReceived`；每秒一行 `[DPS-V2 统计]` 日志。

## 4. 协议 schema 格式

一行 profile 对应 `DpsWireLayout`：

```json
{
  "name": "v8",
  "componentPrefix": 13,
  "channel": 3,
  "fieldUpperExclusive": 230,
  "requestIndex": 101,
  "settlementIndex": 150,
  "netfightTag": 7,
  "settlementFormat": "V8",
  "requestGrammar": "仅供人读说明",
  "settlementGrammar": "仅供人读说明"
}
```

- 代码实际只读取 `componentPrefix / channel / fieldUpperExclusive / requestIndex / settlementIndex / netfightTag / settlementFormat` 这些字段。
- `settlementFormat` 必须是 `V6` / `V7` / `V8` 之一（位流语法在 `DpsCalibratedCodec` 里实现）。
- 当前已内置的 4 套：`(219,100,142,V6)`、`(213,100,139,V6)`、`(219,101,146,V7)`、`(230,101,150,V8)`。
- `prefix` 不在 schema 中：每条连接动态从数据报首字节取。

## 5. 协议更新时怎么维护

| 情况 | 操作 |
|---|---|
| 只是字段号 / 字段上限变化，结算语法仍是 V6/V7/V8 之一 | 在 `protocol_schema.json` 的 `profiles` 新增一条 profile，重启生效。**不需要改 C#** |
| 位流语法变化（如 v7→v8 尾部多 bit、三元组带标记） | 在 `DpsSettlementFormat` 加格式名；在 `DpsCalibratedCodec` 补该格式的请求/结算分支；schema 加 profile |
| 传输层 / 抓包方式变化 | 公共 UE 网络层改 `Services\Net\UeNetTransport.cs`；抓包改 `DpsCaptureSource` |
| schema 文件写坏 | 引擎回退内置配置并打 WARNING `协议 schema 加载失败`，改回即可 |

维护步骤建议：
1. 用游戏抓一份真实 pcapng（如 `UDP\NIXIA.pcapng`）。
2. 对照参考实现 `nte-dps-toolkit`（`wire.rs` / `transport.rs` / `automatic.rs`）或用 `UDP\analyze_nixia_dps.py` 找出新字段上限、请求/结算字段号与结算语法。
3. 改 schema（必要时改 codec）。
4. 整条 pcap 用真实引擎回放验证（见第 7 节），确认自动选中的配置名与伤害/命中数与预期一致。

## 6. B 路线（内存兜底）

- 触发：抓包正在运行、看得到游戏请求（`_requestsSeen > 0`）、但 15 秒（`MemoryFallbackAfterSeconds`）内无结算。
- 行为：`TryAttach(GameConstants.GameExe)` 打开只读句柄 + 取主模块基址；成功后置 `_memoryFallbackActive`；抓包一旦恢复出结算自动切回并关闭内存源。
- 约束：只读（`PROCESS_QUERY_INFORMATION | PROCESS_VM_READ`）、不写内存、不注入、不挂钩。
- **待完成**：战斗结算对象/组件在进程内的定位（需要结合 `E:\异环解包\NTE_v1.3.usmap` 导出类与属性布局校准）；`PollHits()` 目前返回空列表，绝不返回假数据。

## 7. 验证方式

- 主工程编译：`dotnet build D:\TrustNTE\TrustNTE.csproj -c Debug --nologo -v:q`
- 端到端 pcap 回放：需一个引用主工程的临时控制台工程，调用 `new DpsLocalEngineV2(log).ReplayPcapForVerification(pcapPath)`，断言：
  - 日志出现 `[DPS-V2] 已选定协议配置：u230/r101/s150/V8`
  - `TotalHits=158`、`TotalDamage=766503`、`TotalDamageTaken=11127`（妮夏 154 击/666688，黑羽 4 击/99815）
  - 这是 `NIXIA.pcapng` 的验收基线。
- 角色数据备份：`characters.json.bak_before_nixia_20261217_153022`、`skill_effects.json.bak_before_nixia_20261217_152925`。

## 8. 统一抓包改造计划（与 Position / Gacha 共用）

目标：不要再让定位 / DPS / 抽卡各写一套抓包和协议层。

1. **已完成：合并 UE 传输层与共享 schema**：`Services\Net\UeNetTransport.cs` 同时服务 DPS LocalV2 与定位；`Assets\Nte_Dps\protocol_schema.json`（schemaVersion 2）同时声明 DPS 请求/结算字段与定位的 `position.coordinateFieldIndex / mapGroupFieldIndex`。
2. **已完成：合并抓包中心**：`Services\Net\PacketCaptureHub.cs` 是进程内唯一 Npcap 会话；DPS（`DpsCaptureSource.Start`）通过订阅句柄接入，最后一个订阅释放时自动关网卡。
3. **已完成：抽卡接入公共抓包中心**：`GachaCaptureService` 也改为订阅同一中心（TCP 流重组与 `GachaBlockParser` 保留在抽卡模块内）。

注意：DPS 的 `Replay(path, handler)` 仍走 `DpsCaptureSource` 自己的 pcap 文件解析，不经过公共抓包中心；改造后已回归 `NIXIA.pcapng` 基线（158 击 / 766503 输出 / 11127 承受）。