# 抽卡协议说明（接手 AI / 维护者先读这份）

> 更新日期：2026-12-17
> 适用范围：`Services\Gacha` 抽卡抓包解析、`Models\Gacha\GachaCaptureConfig`、相关排障与后续版本维护。
> 结论先说：**异环抽卡记录没有可直接调用的官方公开 HTTPS API；当前可靠路线是抓包被动解析游戏自己请求回来的 UDP 响应块。** 主动构造请求直接向服务器拉全量需要当前登录会话与完整封包，有风控/封号风险，未验证通过前不要做。

## 0. 接手 5 分钟清单

1. 先读本文件，再读上一级 `Services\Gacha\README.md`。
2. 记住当前解析器版本：`GachaBlockParser.ParserVersion = "P12"`。
3. 看代码顺序：
   - `GachaCaptureService.cs`：公共抓包中心 → UDP 单段扫描 / TCP 重组 → `EmitParsed`；
   - `Protocol\GachaBlockParser.cs`：raw + shift8 视图扫描 marker → 解信封/块帧/行 → 生成 `GachaRecord`；
   - `Protocol\GachaProtocolTypes.cs`：协议身份证（marker、信封常量、池归类规则）；
   - `Protocol\GachaUsmapReference.cs`：从 `NTE_v1.3.usmap` 提取的 RPC 枚举 ID 与记录结构字段（仅作协议对照，不参与解析）；
   - `Models\Gacha\GachaCaptureConfig.cs`：默认端口表 `30031,10012,30230,30118`。
4. 修改解析器后：提升 `ParserVersion` → 编译 → 用 `D:\TrustNTE\UDP\抽卡记录.pcapng` 回放验证记录数/字段 → 同步更新本文件。
5. 不要硬编码单次抓包的会话字节；不要保存登录 token；不要把 usmap 字段顺序直接当成线上字节布局（见第 5 节说明）。

## 1. 数据来源

| 来源 | 路径 | 用途 |
|---|---|---|
| 解包类型映射 | `E:\异环解包\NTE_v1.3.usmap` | UE 反射类型/枚举表，共 23042 个类型、4025 个枚举；提供 RPC 消息枚举名和记录结构字段名 |
| 解包资产 | `E:\异环解包\extracted\HT\Content` | 卡池配置/展示资源；`DataTable` + `DataAssets` 扫出的 URL 只有活动/客服/社区页，没有抽卡 API |
| 抽卡样本 | `D:\TrustNTE\UDP\抽卡记录.pcapng` | 实测抽卡 UDP 流量；含 102 个 45B 客户端请求与 101 页左右响应块，历史结果 502 条唯一记录 |

关于 `NTE_v1.3.usmap` 的取证方法：用 CUE4Parse 的 `FileUsmapTypeMappingsProvider` 加载后遍历 `MappingsForGame.Types / Enums` 即可，无需重新扫全量 `.uasset`。

## 2. 网络层事实（2026-12-17 样本）

- 抽卡记录实际流：**UDP，服务端端口 `30118`**（样本中为 `101.42.37.35:30118` ↔ 客户端临时端口），不是 HTTPS JSON。
- `30031` 在样本里是商店/品牌相关 TCP 业务，不是抽卡记录；默认端口表仍保留历史端口并已补入 `30118`。
- `GachaCaptureService` 当前对 **所有 UDP 单段无条件做 marker 扫描**，所以即使端口表没列 30118 也能解出单包块；但为了让配置/日志/后续端口过滤语义一致，默认端口表已补 `30118`。
- TCP 仍保留流重组与 `PortGated` 端口过滤/自动发现逻辑，用于其他可能承载抽卡块的 TCP 流。

### 2.1 客户端 45B 请求（UDP，目的端口 30118）

样本中所有抽卡记录请求长度均为 **45 字节**。下面是观测到的字节布局（偏移为 0-based，小端）：

| 偏移 | 长度 | 观测特征 | 说明 |
|---|---:|---|---|
| `0x00` | 1 | 固定 `00` | 固定头 |
| `0x01–0x04` | 4 | 每包变化 | 传输层/序号/校验相关，不要当业务字段 |
| `0x05–0x08` | 4 | `ff ff ff ff` 或末字节 `7f` | 标志/校验相关，不要硬编码 |
| `0x09–0x0C` | 4 | `0x0C` 随请求递增（样本 0x3C–0xB2，偶有跳号）；`0x0A=0x12`、`0x0B=0x01` 固定 | 请求序号区域（`0x0C` 像序号；语义待进一步对照 usmap） |
| `0x0D–0x1E` | 18 | 同一会话内固定；换账号/重登会变 | 会话/上下文区域（样本值 `65 16 07 86 0A 18 DB 26 B0 0A 00 00 00 18 10 00 00 00 00`，**不可跨账号硬编码**） |
| `0x1F–0x22` | 4 | `uint32` 小端：`4, 8, 12, … 404`（每次 +4） | 分页游标；每页 5 条；样本 102 次请求中 101 个不同游标（1 次重复重试） |
| `0x23–0x2C` | 10 | 全部固定 `7c 10 00 00 00 08 00 00 00 0c` | 固定尾段 |

注意：这些是**抓包观测结论**，还不是 RPC 结构体的完整字节级 schema；不要把 `0x0D–0x1E` 示例值写死，也不要把 45B 请求直接当成某个 RPC 枚举 ID 的已证实格式。

### 2.2 服务端响应块（当前 P12 解析）

响应数据包长度不一（样本约 276–666B，含多条记录或控制包）。解析器扫描两个 marker：

- `FMonopolyLotteryRecordData`（角色池/常驻池等，`RecordType = "monopoly"`）
- `FForkLotteryRecordData`（Fork 池，`RecordType = "fork"`）

marker 可能不在字节边界，因此解析器同时看 **raw 视图** 和 **shift8:1..7 视图**：

- 从原始 payload 的 `ShiftViewByteOffset = 8` 开始，按位偏移 `1..7` 重新拼字节，长度 `payload.Length - 8`；
- 只有该视图里含 marker 才解码并扫描；
- 这个逻辑同时用于 `GachaCaptureService.ScanMarker` 和 `GachaBlockParser.ParsePayloadBlocks`。

#### Monopoly 块

marker 相对偏移（`markerPos` 为 marker 首字节下标）：

| 相对偏移 | 字段 | 当前校验/含义 |
|---:|---|---|
| `-26` | protocolConstant | 必须 `0x03000000` |
| `-22` | queryRaw | 高位 `0x80000000` → `QueryHigh` |
| `-18` | pageRaw | `PageIndex = pageRaw & 0x7FFFFFFF` |
| `-14` | blockKind | 必须 `527` |
| `-10` | poolToken | 组成 `StreamKey = "monopoly:{poolToken}"` |
| `-6` | footer | 必须 `1,774,080` |

信封校验：`!QueryHigh && PageIndex == 0` 视为非法段。

块帧（marker 之后）：

- 跳过可选的 1 个 `0x00`；
- `pos + 4`：`declaredSize`（u32），须 ≥ 4；
- `pos + 8`：`rowCount`（u32），不得超过 `MaxRowsPerBlock = 100`；
- `rowsStart = pos + 12`；`blockEnd = rowsStart + declaredSize - 4`，必须在数据范围内。

Monopoly 行字段（`TryParseMonopolyRowCore` + 尾部回溯）：

1. `rawRollPoints`：u32；
2. `itemSpec`：长度前缀字符串（`Reader.String`：u32 长度，≤256，末尾 NUL 自动去掉，UTF-8）；`ParseItemSpec` 按最后一个逗号拆出 `ItemId` 和正整数 `Count`；
3. `zero`：u32，必须为 `0`；
4. `secondaryCount`：u32；
5. `secondaryItem`：长度前缀字符串；
6. `resultOrPool`：长度前缀字符串；
7. 可选额外 `poolId` 字符串：若下一字符串以 `CardPool_` 开头则消费，否则回退位置；
8. `ticks`：u64（.NET DateTime ticks；转时间规则见 `TicksToDateTime`）；
9. 可选尾部 `lotteryId`：若下一字符串以 `Lottery_` 开头则消费。

行布局可能有多种合法切分，`ParseMonopolyRows` 用回溯状态机（每层最多 8 条候选路径）解出唯一布局；0 解或内容冲突会报错。

#### Fork 块

marker 相对偏移：

| 相对偏移 | 字段 | 当前校验/含义 |
|---:|---|---|
| `-17` | protocolConstant | 必须 `0x03000000` |
| `-13` | queryRaw | 高位 `0x80000000` → `QueryHigh` |
| `-9` | pageRaw | `PageIndex = pageRaw & 0x7FFFFFFF` |
| `-5` | blockKind | 必须 `5906` |

Fork 行（无回溯）：`itemSpec` 字符串 → `poolId` 字符串 → `ticks` u64；必须刚好消费完 `declaredSize - 4` 字节。

#### 记录生成与去重

- `RecordType`：`"monopoly"` / `"fork"`；
- `Time`：由 `ticks` 转换的 UTC DateTime；
- `PoolId`、`LotteryId`、`ItemId`、`Count` 等来自行字段；
- 展示名称/稀有度由 `GachaMapCatalog` 查表；
- `RecordId = SHA256(RecordType, Ticks, PoolId, LotteryId, ItemId, Count, RollPoints, RollLabelId, SecondaryItemId, SecondaryCount, EnvTag, RowIndex)` 的十六进制字符串；`EnvTag = "{StreamKey}#{PageIndex}"`，同一记录跨包重复会被 `GachaCaptureService._seenRecordIds` 去重。

样本回归基线（上一轮离线回放）：`105` 个响应大包 → `101` 块 → `502` 条不重复记录、0 警告；全部 `CardPool_Character`，5★ 19 条，时间覆盖 `2026-06-21 10:00:19` ～ `2026-12-17 14:26:35`。

## 3. usmap RPC 对照（`NTE_v1.3.usmap` 实证）

### 3.1 RPC 消息枚举

| 抽卡族 | 枚举名 | 值 → 消息名 |
|---|---|---|
| Common（角色/常驻相关） | `ECommonRPCMsgCToS` | `0 = Lottery_Extract_Request`，`1 = Lottery_Record_Request` |
| Common | `ECommonRPCMsgSToC` | `0 = Lottery_Extract_Result_Responed`，`1 = Lottery_Record_Responed` |
| Fork | `EForkLotteryMsgCToS` | `0 = Lottery_Req`，`1 = LotteryGuaranteeInfo_Req`，`2 = LotteryRecordBaseInfo_Req`，`3 = LotteryRecordPageInfo_Req` |
| Fork | `EForkLotteryMsgSToC` | `0 = Lottery_Rsp`，`1 = LotteryGuaranteeInfo_Rsp`，`2 = LotteryRecordBaseInfo_Rsp`，`3 = LotteryRecordPageInfo_Rsp` |
| Gashapon | `EGashaponLotteryMsgCTS` | `0 = Lottery_Req`，`1 = LotteryRecordPageInfo_Req`，`2 = LotteryRecord_Req`，`3 = LotteryRecord_SkipAnim` |
| Gashapon | `EGashaponLotteryMsgSTC` | `0 = Lottery_Rec`，`1 = LotteryRecordPageInfo_Rec`，`2 = LotteryRecord_Rec` |
| Monopoly | `EMonopolyRPCMsgCToS` | `5 = EMRPCMCTS_LotteryRecord_Request`，`6 = EMRPCMCTS_LotteryPageInfo_Request` |
| Monopoly | `EMonopolyRPCMsgSToC` | `6 = EMRPCMCTS_LotteryRecord_Responce`，`7 = EMRPCMCTS_LotteryPageInfo_Responce` |

对应的机器可读常量在 `Protocol\GachaUsmapReference.cs`。

### 3.2 usmap 记录结构字段

| 类型 | 字段（usmap 顺序） |
|---|---|
| `MonopolyLotteryRecordData` | `DiceNum:IntProperty`、`ItemID:NameProperty`、`CellClass:IntProperty`、`ItemIds:ArrayProperty[NameProperty]`、`PoolID:NameProperty`、`Time:Int64Property`、`ModuleID:NameProperty` |
| `ForkLotteryRecordData` | `ItemID:NameProperty`、`PoolID:NameProperty`、`Time:Int64Property` |
| `GashaponLotteryRecordData` | `ItemID:NameProperty`、`DiceNum:IntProperty`、`GashaponType:Int8Property`、`Time:Int64Property`、`LotteryID:NameProperty`、`bSaveGame:BoolProperty` |

其他名字（`HTLotteryRecord`、`HTLotterySaveGame`、`HTLotteryManager` 等）属于存档/配置/UI 类，不是线上 RPC 报文结构，排障时不要混淆。

### 3.3 怎么用这些线索，别误解

- **用途**：给 45B 请求/响应字段找候选语义，例如 `LotteryRecordPageInfo_Req` / `..._Responce`、`MonopolyLotteryRecordData` 的 `DiceNum / ItemID / PoolID / Time` 等；后续可用 usmap 字段名对照验证 P12 行字段。
- **不能当成已证实的字节表**：usmap 只给出 UE 反射层面的类型/字段名，不定义网络位流编码顺序；例如 `NameProperty` 线上可能编码为长度前缀字符串，`ArrayProperty` 可能有数量前缀；字段顺序也不保证等于网络序列化顺序。
- **尚无证据把 45B 请求精确对应到某一个 RPC 枚举值**；`0x1F–0x22` 的游标语义来自抓包统计，不是 usmap 已给出的定义。
- **没有官方公开 HTTP API**：`DT_WebUrlConfig` 和 `DataTable/DataAssets` 中的 URL 只有活动/客服/社区页；当前实现不采用主动发包或伪造会话的方式。

## 4. 维护流程（协议更新时）

1. **抓新样本**：在抽卡历史界面翻页/抽卡一次，用 Wireshark/pcap 保存（当前端口 `30118`）。重新确认：
   - 服务器 IP/端口是否变化；
   - 45B 请求长度、游标步长、会话段是否变化；
   - 响应 marker / 信封常量 / 块帧是否变化。
2. **对照 usmap**：解包新版本后，用 CUE4Parse `FileUsmapTypeMappingsProvider` 加载新 `.usmap`，先查第 3 节这些枚举和结构，确认字段增删。
3. **改代码**：
   - 只变端口/固定常量：改 `GachaProtocolTypes` / `GachaCaptureConfig`；
   - 变行布局或块帧：改 `GachaBlockParser`，提升 `ParserVersion`（如 `P13`），保留旧版本需要的常量在 `GachaProtocolTypes`；
   - 变传输/重组：改 `GachaCaptureService`。
4. **更新文档**：同步改本文件（第 2/3 节和日期）与 `GachaUsmapReference.cs`；不能只改代码不更新文档。
5. **验证**：
   - 编译：`dotnet build "D:\TrustNTE\TrustNTE.csproj" -c Debug --nologo -v:q`（0 错误）；
   - 回放 `D:\TrustNTE\UDP\抽卡记录.pcapng`，核对块数、记录数、时间范围、卡池分组、5★ 条数；
   - 启动真实抓包，看日志里 `[解包] 解析器版本 P??` 与 `CountersUpdated` / `RecordDecoded` 是否正常。
6. **红线**：
   - 不主动向游戏服务器伪造/重放请求去拉全量（风控/封号风险）；
   - 不保存登录 token；
   - 不把单次会话字节写死；
   - 不删掉 `raw + shift8` 双视图与去重逻辑。

## 5. 快速定位代码

| 文件 | 关键位置 |
|---|---|
| `Services\Gacha\GachaCaptureService.cs` | `OnHubPacket`、`ScanMarker`、`FeedTcp`、`EmitParsed` |
| `Services\Gacha\Protocol\GachaBlockParser.cs` | `ParsePayloadBlocks`、`ParseEnvelope`、`ParseBlockFrame`、`TryParseMonopolyRowCore`、`ParseMonopolyRows`、`ParseForkBlock`、`BuildRecord` |
| `Services\Gacha\Protocol\GachaProtocolTypes.cs` | marker、`ProtocolConstant`、`MonopolyBlockKind`、`ForkBlockKind`、`MonopolyFooter`、池归类 |
| `Services\Gacha\Protocol\GachaUsmapReference.cs` | usmap RPC 枚举 ID 与记录结构字段常量 |
| `Models\Gacha\GachaCaptureConfig.cs` | `DefaultTargetPorts`、`GetPorts()` |
| `Services\Gacha\README.md` | 模块职责、抓包中心接入、日志与回归要求 |