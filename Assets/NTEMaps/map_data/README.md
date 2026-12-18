# map_data JSON 数据字典

> 本目录下 JSON 分两类：
> **① 原始 DataTable 导出**（`DT_*.json`）—— 游戏配置表原样，嵌套深、字段全
> **② 整理后的坐标表**（`coords_*.json` / `map_meta.json` / `coords.csv`）——   **直接用这个**
>
> 源容器：`Client\WindowsNoEditor\HT\Content\PatchPaks\pakchunk1-Windows_0_P.utoc`
> 导出工具：`..\dtxport\DTExport.exe`、`..\export_coords.py`

---

## ⭐ 坐标文件一览（优先用这些）

| 文件 | 条数 | 内容 |
|---|---|---|
| **`coords_ALL.json`** | **738** |   全部坐标合并（固定图标 + 传送点） |
| **`coords_fixed_icons.json`** | **612** | 固定图标：商店/设施/篝火/挑战点/地标 |
| **`coords_teleport.json`** | **126** | 传送点：落点 + 复活点 + 类型 |
| **`coords_area_centers.json`** | **16** | 各区域中心坐标 + 边界框 + 图标数 |
| **`map_meta.json`** | 1 |   地图参数（原点/缩放/换算公式） |
| **`coords.csv`** | 738 行 | Excel 直接打开（UTF-8 BOM） |

### 单条记录长这样（扁平，无需再递归）

```json
{
  "id": "WertheimerTower_001",
  "x": -94823.0,          // 世界坐标 X
  "y": 165376.0,          // 世界坐标 Y
  "z": 4128.0,            // 世界坐标 Z
  "px": 9947.23,          //   地图像素 X（已算好）
  "py": 15855.05,         //   地图像素 Y（已算好）
  "tile_row": 30,         // 所在瓦片行
  "tile_col": 19,         // 所在瓦片列
  "tile_id": 11550,       // 瓦片编号
  "icon_type": "Heterotopia",
  "icon_name": "维特海默塔",
  "area_id": "001",
  "area_name": "桥间地",
  "floor": "0",
  "level": "XL_map_bigworld_test",
  "under_fog": false
}
```

**`px` / `py` 已经是最终像素坐标**，直接对应 `..\map_out\世界地图_sRGB.png`（26112×26112），不用自己再换算。

> ⚠️ **渲染地图时记得做 sRGB gamma 编码**，否则颜色会偏暗。
> 瓦片存的是线性空间值（max=98），游戏显示时做了 `srgb_encode()` 才变成看到的亮度。
> 详见 `..\地图解包流程.md` 的「配色」章节。

### `map_meta.json`

```json
{
  "grid": 51, "tile_size": 512, "canvas": 26112,
  "scale": 30.501754,
  "origin": { "x": -398230.9, "y": -318230.9 },
  "center": { "x": 0.0, "y": 80000.0 },
  "edge_size": 796461.8,
  "world_range": { "x": [-398230.9, 398230.9], "y": [-318230.9, 478230.9] },
  "formula": {
    "world_to_px": "px = (x - origin.x) / scale ; py = (y - origin.y) / scale",
    "px_to_world": "x = origin.x + px * scale ; y = origin.y + py * scale",
    "world_to_tile": "row = floor(py / 512) ; col = floor(px / 512)",
    "tile_id": "10001 + row * 51 + col"
  },
  "note": "DisplayPointZeroMappingWorldLocation=(-150000,100000) IS NOT the origin"
}
```

### 重新生成

```powershell
cd "C:\ARUANJIAN\Neverness To Everness"
python export_coords.py
```

---

# 以下为原始 DataTable 详解

## 0. 快速上手（TL;DR）

```
想知道"某个点在世界哪里"      → DT_MiniMapFixedIcons.json  → Data.IconTransform.Translation {X,Y,Z}
想知道"这个点是什么"           → 拿 MapIconID 查 DT_MiniMapIcon.json → Data.IconName.Text
想知道"这个点属于哪个区域"     → 拿 BelongsAreaID 查 DT_MiniMapArea.json → Data.AreaName.Text
想把世界坐标画到地图上         → 用 DT_LevelMiniMap.json 的参数换算（见第 3 节）
```

一行 Python 拿到全部手动点：

```python
import json
icons = json.load(open('DT_MiniMapFixedIcons.json', encoding='utf-8'))
pts = [(i['RowName'],
        i['Data']['IconTransform']['Translation']['X'],
        i['Data']['IconTransform']['Translation']['Y']) for i in icons]
```

---

## 1. 表间引用关系图

```
                       DT_LevelMiniMap
                   （地图参数：中心/边长/网格）
                              │
                              │ 决定
                              ▼
                  世界坐标 ──► 像素坐标 ──► 瓦片 (row,col)
                              ▲
                              │ 提供 X,Y,Z
                              │
        ┌─────────────────────┴─────────────────────┐
        │                                           │
DT_MiniMapFixedIcons                        DT_TeleportPoint
  （612 个固定图标）                            （126 个传送点）
        │                                           │
        │ MapIconID ────────┐          ┌────────────┘
        ▼                   ▼          ▼
   DT_MiniMapIcon    DT_MiniMapArea  （AreaId）
  （320 个图标定义）   （19 个区域中文名）
        │                   │
        ▼                   ▼
   IconName.Text       AreaName.Text
     「宝箱」            「桥间地」
        │
        │ BelongsAreaID ────► DT_MiniMapArea
        │
        └► DT_MiniMapFogBlock      （迷雾状态）
        └► DT_MiniMapFloor / FloorArea（楼层）
        └► DT_MiniMapIconDetailsFunc（点击详情）
```

---

## 2. 每个文件的详细说明

### 2.1 `DT_MiniMapFixedIcons.json`   最重要的文件

**612 行** —— 所有有固定位置的图标（异象点、宝箱、传送塔、设施、地标）。

#### 结构

```json
[
  {
    "RowName": "WertheimerTower_001",
    "Data": {
      "IconTransform": {
        "Rotation": { "IsNormalized": "True", "Size": "1", "SizeSquared": "1" },
        "Translation": { "X": -94823.0, "Y": 165376.0, "Z": 4128.0 },
        "Scale3D": { "X": 1.0, "Y": 1.0, "Z": 1.0 }
      },
      "MapIconID": "Heterotopia",
      "BelongsAreaID": "001",
      "BelongsLevel": "XL_map_bigworld_test",
      ...
    }
  }
]
```

#### 字段表

| 字段 | 类型 | 含义 | 怎么用 |
|---|---|---|---|
| `RowName` | string | 图标唯一 ID | 主键 |
| `Data.IconTransform.Translation` | `{X,Y,Z: float}` |   **世界坐标（厘米）** | 算像素位置 |
| `Data.IconTransform.Rotation` | FQuat | 旋转（地图图标基本不用）| 忽略 |
| `Data.MapIconID` | string | 图标类型 ID | **查 `DT_MiniMapIcon`** |
| `Data.BelongsAreaID` | string | 所属区域 ID | **查 `DT_MiniMapArea`** |
| `Data.BelongsLevel` | string | 所属地图名 | 对应 `DT_LevelMiniMap.RowName` |
| `Data.BelongsFloorArea` | string | 所属楼层区域 | 多层建筑用 |
| `Data.floor` | int | 楼层号 | `0` = 地面 |
| `Data.bOnlyShowInBelongsFloor` | bool | 是否仅在该楼层显示 | |
| `Data.IconType` | enum | `EMiniMapIcon::Default` 等 | 显示样式 |
| `Data.ShowInMiniMapType` | int | 小地图显示规则 | |
| `Data.ShowInMiniMapMode` | int | 小地图显示模式 | |
| `Data.bUnderFog` | bool | 是否被迷雾遮挡 | `true` = 需探索解锁 |
| `Data.IconNameOverride` | `{Text}` | 自定义显示名（空=用默认） | |
| `Data.IconRegion` | `{Text}` | 地区标签 | |
| `Data.ShowCondition` | FInstancedStruct | 显示条件（脚本） | 复杂，一般忽略 |
| `Data.ExtendDatas` / `FunctionData` | array | 扩展数据 / 功能脚本 | 忽略 |

#### 区域分布统计

| BelongsAreaID | 区域 | 数量 |
|---|---|---|
| `005` | 新赫兰德区 | 106 |
| `004` | 米格尔区 | 102 |
| `001` | 桥间地 | 82 |
| `003` | 绘空町 | 78 |
| `None` | 无区域归属 | 73 |
| `010` | 噗卡乐园 | 41 |
| `006` | 泊暮区 | 39 |
| `4N_Main` | 沃伦大陆 | 17 |
| `002` | 未闻浦 | 16 |
| `4N_B` | 巧克力火山 | 14 |
| `4N_D` | 琥珀湖 | 12 |
| `4N_C` | 牛奶雪冰山 | 12 |
| `4N_E` | 赤龙古堡 | 9 |
| `009` | 向阳岛 | 6 |
| `000` | M10区 | 4 |
| `008` | 拘留所 | 1 |

---

### 2.2 `DT_TeleportPoint.json`

**126 行** —— 传送点（传送塔 / 锚点）。

| 字段 | 类型 | 含义 |
|---|---|---|
| `RowName` | string | 传送点 ID（与 FixedIcons 常同名） |
| `Data.Transform.Translation` | `{X,Y,Z}` |   **传送落点世界坐标** |
| `Data.ReliveLocation` | `{X,Y,Z}` | 复活点坐标（比落点略偏移，避免卡墙） |
| `Data.AreaId` | string | 所属区域 → 查 `DT_MiniMapArea` |
| `Data.BelongsLevel` | string | 所属地图 |
| `Data.floor` | int | 楼层 |
| `Data.TeleportPointType` | enum | `ETeleportPointType::WertheimerTower` 等 |
| `Data.CameraRotation` | string | 到达后镜头朝向 `P=0 Y=135 R=0` |
| `Data.bDefaultActived` | bool | 是否默认解锁 |
| `Data.bCanTeleport` | bool | 能否主动传送 |
| `Data.bCanRelive` | bool | 能否在此复活 |
| `Data.bOverrideTeleportTransform` | bool | 是否覆盖传送坐标 |
| `Data.TeleportTransformOverride` | FTransform | 覆盖用的坐标 |
| `Data.UnlockFogID` | string | 传送后解锁哪片迷雾 |
| `Data.bHasPreQuestId` | bool | 是否有前置任务 |
| `Data.QuestId` / `QuestValue` | string/int | 前置任务条件 |
| `Data.bHasReward` / `RewardId` | bool/string | 传送解锁奖励 |
| `Data.ExtensionContent` | — | 扩展内容 |

---

### 2.3 `DT_MiniMapIcon.json`

**320 行** —— **图标定义表**，把 `MapIconID` 翻译成人类可读的信息。

| 字段 | 类型 | 含义 | 示例 |
|---|---|---|---|
| `RowName` | string | 图标 ID | `Explore_TreasureBox` |
| `Data.IconName.Text` | string |   **中文名** | 「宝箱」 |
| `Data.TypeName.Text` | string | 类型名 | |
| `Data.Comment` | string | 开发注释 | 「0.玩家箭头」 |
| `Data.IconRenderStateData` | map | 图标贴图/颜色/状态 | 复杂，一般忽略 |
| `Data.MiniMapIconClass` | object | 图标 Widget 蓝图类 | |
| `Data.ZOrder` | int | 图层顺序（越大越靠上） | `9999` |
| `Data.IsTeleport` | bool | 是否传送类图标 | **63 个 true** |
| `Data.IsMonsterTrace` | bool | 是否怪物追踪 | |
| `Data.IsViewPoint` | bool | 是否观景点 | |
| `Data.CanClick` / `CanChoose` | bool | 能否点击/选中 | |
| `Data.ClickPriority` | int | 点击优先级 | |
| `Data.ShowDistance` | bool | 是否显示距离 | |
| `Data.ShowMapScaleRange` | — | 在哪个缩放范围显示 | |
| `Data.CanTrace` / `TraceIconID` | bool/string | 追踪功能 | |
| `Data.EdgeArrowIconID` | string | 超出屏幕时的边缘箭头图标 | |
| `Data.ClickSound` | string | 点击音效 | |

#### 常用图标 ID → 中文名

**实测说明**：`MapIconID` 与 `DT_MiniMapIcon.RowName` 是同一套 ID，**609/612 能匹配**。
其中 152 个图标的 `IconName.Text` 为空（场景区域 `SceneArea00x`、传送 `Transfer` 等，名称显示在别处），
剩余 460 个都有中文名。

| MapIconID | 中文名 | 数量 |
|---|---|---|
| `FT_bonfire` | 篝火 | 47 |
| `Shop_10` | 2-Four便利店 | 24 |
| `Place_12` | 治安所 | 20 |
| `Place_2` | ReroRero电话亭 | 18 |
| `Locker` | 「一格」储物柜 | 13 |
| `Transfer` | 火车站 | 13 |
| `Shop_3` | 竹本清源 | 12 |
| `Shop_1` | 9℃ | 10 |
| `Shop_Core_5` | 「午夜」猫刊亭 | 10 |
| `Shop_40` | 猫丸拉面 | 9 |
| `Shop_21` | V.i.B | 9 |
| `FT_gameplay` | 特殊挑战 | 9 |
| `Shop_26` | 蔬菜屋 | 8 |
| `Shop_33` | 抽风猫 | 8 |
| `Shop_7` | 食为天 | 8 |
| `Shop_25` | 普利姆叔叔 | 7 |
| `SceneArea001/002/003` | （空，场景区域） | 114 |
| `Self` | 箭头（玩家自己） | — |
| `VisionArea` | 异象区域 | — |
| `Explore_TreasureBox` | 宝箱 | — |
| `Explore_OracleStone` | 宝箱（神谕石） | — |
| `Explore_MonsterDrop` | 宝箱（怪物掉落） | — |
| `TakeOrders_07/08` | 异象货物 | — |
| `Heterotopia` | 异象点 | — |

> **注意**：`Explore_TreasureBox` 等宝箱类图标**不在** `DT_MiniMapFixedIcons` 里
> （宝箱是随机/动态生成的，不走固定图标表）。固定图标表里主要是设施、商店、传送点、篝火、挑战点。

---

### 2.4 `DT_MiniMapArea.json`

**19 行** —— 区域表。

| 字段 | 类型 | 含义 |
|---|---|---|
| `RowName` | string | 区域 ID（主键） |
| `Data.AreaName.Text` | string |   **中文名** |
| `Data.AreaNameNoneFormat.Text` | string | 无格式版本名 |
| `Data.MapName` | string | 所属大地图（`XL_map_bigworld_test` / `Maps_4N`） |
| `Data.BelongsCityID` | string | 所属城市（`City001`） |
| `Data.FogID` | string | 迷雾配置 ID |
| `Data.TowerID` | string | 关联异象塔 |

#### 完整区域表

| ID | 中文名 | 所属地图 |
|---|---|---|
| `000` | M10区 | XL_map_bigworld_test |
| `001` | 桥间地 | XL_map_bigworld_test |
| `002` | 未闻浦 | XL_map_bigworld_test |
| `003` | 绘空町 | XL_map_bigworld_test |
| `004` | 米格尔区 | XL_map_bigworld_test |
| `005` | 新赫兰德区 | XL_map_bigworld_test |
| `006` | 泊暮区 | XL_map_bigworld_test |
| `008` | 拘留所 | XL_map_bigworld_test |
| `009` | 向阳岛 | XL_map_bigworld_test |
| `010` | 噗卡乐园 | XL_map_bigworld_test |
| `4N_Main` | 沃伦大陆 | Maps_4N |
| `4N_A` | 绵绵村 | Maps_4N |
| `4N_B` | 巧克力火山 | Maps_4N |
| `4N_C` | 牛奶雪冰山 | Maps_4N |
| `4N_D` | 琥珀湖 | Maps_4N |
| `4N_E` | 赤龙古堡 | Maps_4N |

---

### 2.5 `DT_LevelMiniMap.json`   坐标换算的根源

**37 行** —— 每张地图的渲染参数。

#### 关键字段（以 `XL_map_bigworld_test` 为例）

| 字段路径 | 值 | 含义 |
|---|---|---|
| `Data.MiniMapBackgroundRenderData.MiniMapCenterLocation` | `{X:0, Y:80000, Z:60000}` |   地图中心世界坐标 |
| `Data.MiniMapBackgroundRenderData.MiniMapEdgeSize` | `{X:796461.812, Y:796461.812, Z:1}` |   地图边长（世界单位） |
| `Data.MiniMapBackgroundRenderData.BackgroundRenderRule.BackgroundTileDatas[]` | 数组 | 缩放档位列表 |
| `...[].TileCountX` / `TileCountY` | `51` / `51` |   瓦片网格 |
| `...[].ZoomRange` | `{Lower:0.75, Upper:1}` | 该档适用缩放范围 |
| `...[].TileImageDatas[].TileImage` | `.../13-bigworldmap-1/map_bigworld_10001` | 每张瓦片路径 |
| `Data.DisplayPointZeroMappingWorldLocation` | `{X:-150000, Y:100000, Z:2230}` | ⚠️ UI 参考零点，**不是地图原点** |

#### 主城的三个缩放档

| 档 | 目录 | 网格 | 张数 | Zoom |
|---|---|---|---|---|
| 0 | `13-bigworldmap-1` | 51×51 | 2601 | (0.75, 1] |
| 1 | `13-bigworldmap-2` | 25×25 | 625 | (0.45, 0.75] |
| 2 | `13-bigworldmap-3` | 12×12 | 144 | (0, 0.45] |

---

### 2.6 其余小表

| 文件 | 行数 | 作用 | 关键字段 |
|---|---|---|---|
| `DT_MiniMapSubArea.json` | 3 | 子区域细分 | `AreaName` |
| `DT_MiniMapFogBlock.json` | 16 | 迷雾块（探索前黑色区域） | 迷雾 ID / 解锁条件 |
| `DT_MiniMapFloor.json` | 7 | 楼层定义（银行 1F~7F） | 楼层号 / 地图 |
| `DT_MiniMapFloorArea.json` | 3 | 楼层区域映射 | 楼层 → 区域 |
| `DT_MiniMapNavigationPathLine.json` | 5 | 导航路径线（地面指引） | 路径点序列 |
| `DT_MiniMapCustomIcon.json` | 7 | 玩家自定义图钉样式 | 图标资源 |
| `DT_TeleportData.json` | 1 | 传送系统总配置 | — |
| `DT_MiniMapIconDetailsFunc.json` | 4 | 点击图标的详情面板 | — |

---

## 3. 世界坐标 → 地图像素（已验证 612/612 全部落图）

### 3.1 参数

```
Center   = (0.0, 80000.0)          # MiniMapCenterLocation
EdgeSize = 796461.812              # MiniMapEdgeSize
GRID     = 51                      # TileCountX（13-bigworldmap-1）
TILE     = 512
CANVAS   = GRID * TILE = 26112
SCALE    = EdgeSize / CANVAS = 30.501754      # 世界单位 / 像素
ORIGIN_X = Center.X - EdgeSize/2 = -398230.906
ORIGIN_Y = Center.Y - EdgeSize/2 = -318230.906
```

### 3.2 换算函数

```python
SCALE    = 30.501754
ORIGIN_X = -398230.906
ORIGIN_Y = -318230.906
TILE     = 512
GRID     = 51

def world_to_px(wx, wy):
    """世界坐标 -> 地图像素"""
    return (wx - ORIGIN_X) / SCALE, (wy - ORIGIN_Y) / SCALE

def px_to_world(px, py):
    """地图像素 -> 世界坐标"""
    return ORIGIN_X + px * SCALE, ORIGIN_Y + py * SCALE

def world_to_tile(wx, wy):
    """世界坐标 -> (row, col)"""
    px, py = world_to_px(wx, wy)
    return int(py // TILE), int(px // TILE)

def tile_id(row, col):
    """(row, col) -> 瓦片文件名编号"""
    return 10001 + row * GRID + col
```

### 3.3 ⚠️ 常见错误：别把 `DisplayPointZero` 当原点

```
DisplayPointZeroMappingWorldLocation = (-150000, 100000)
```

用它当原点 → **30 个图标里 12 个落在负格子上**。
改用 `Center - EdgeSize/2` → **612/612 全部在图内**。

### 3.4 验证过的样例（实测输出）

| 名称 | 世界坐标 (X, Y) | 像素 (px, py) | 瓦片 (row, col) | 瓦片 ID |
|---|---|---|---|---|
| 桥间地 | (-94823, 165376) | (9947.2, 15855.1) | (30, 19) | 11550 |
| M10区 | (3876, 272754) | (13183.1, 19375.4) | (37, 25) | 11913 |
| 未闻浦 | (-169444, 201203) | (7500.8, 17029.6) | (33, 14) | 11698 |
| 巧克力火山篝火1 | (109920, 117946) | (16659.7, 14300.1) | (27, 32) | 11410 |

> 全部 612 个图标换算后 **0 个越界**，可放心直接用于打点。

---

## 4. 完整调用示例

### 4.1 列出所有图标的位置和中文名

> **注意**：`MapIconID` 与 `DT_MiniMapIcon.RowName` 是同一套 ID，实测 **609/612 匹配成功**
> （3 个未匹配：`None` 和 `volleyball_PVE`，属废弃/特殊资源）。
> 152 个图标的 `IconName.Text` 为空 —— 那是场景区域/传送类，名称在别处。

```python
import json
from collections import Counter

icons  = json.load(open('DT_MiniMapFixedIcons.json', encoding='utf-8'))
icdefs = {x['RowName']: x['Data'] for x in json.load(open('DT_MiniMapIcon.json',  encoding='utf-8'))}
areas  = {x['RowName']: x['Data'] for x in json.load(open('DT_MiniMapArea.json',  encoding='utf-8'))}

def txt(v):
    return v.get('Text', '') if isinstance(v, dict) else (v or '')

# 列出所有"篝火"
for ic in icons:
    d = ic['Data']
    name = txt(icdefs.get(d.get('MapIconID'), {}).get('IconName'))
    if name != '篝火':
        continue
    tr   = d['IconTransform']['Translation']
    area = txt(areas.get(d.get('BelongsAreaID'), {}).get('AreaName'))
    print(f"{ic['RowName']:34s} ({tr['X']:9.0f},{tr['Y']:9.0f}) {area}")
```

**图标名统计（按出现次数）**：

| 名称 | 数量 | 名称 | 数量 |
|---|---|---|---|
| 篝火 | 47 | 蔬菜屋 | 8 |
| 2-Four便利店 | 24 | 抽风猫 | 8 |
| 治安所 | 20 | 食为天 | 8 |
| ReroRero电话亭 | 18 | 普利姆叔叔 | 7 |
| 「一格」储物柜 | 13 | Myosotis | 7 |
| 火车站 | 13 | 7-Oceans | 7 |
| 竹本清源 | 12 | 咔叽玛 | 7 |
| 9℃ | 10 | Mr.Brown | 7 |
| 「午夜」猫刊亭 | 10 | 维特海默塔 | 6 |
| 猫丸拉面 | 9 | 白鲸书店 | 6 |
| V.i.B | 9 | DSD | 6 |
| 特殊挑战 | 9 | 莱昂置业 | 6 |

### 4.2 把图标画到地 map 上

```python
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None

mp = Image.open(r'..\map_out\世界地图_最终版.png').convert('RGB')
dr = ImageDraw.Draw(mp)

for ic in icons:
    d = ic['Data']
    tr = d['IconTransform']['Translation']
    px, py = world_to_px(tr['X'], tr['Y'])
    if 0 <= px < 26112 and 0 <= py < 26112:
        dr.ellipse([px-12, py-12, px+12, py+12], outline=(255, 80, 80), width=4)

mp.save('地图_带标注.png')
```

### 4.3 按区域统计

```python
from collections import Counter
c = Counter(ic['Data']['BelongsAreaID'] for ic in icons)
for aid, n in c.most_common():
    print(f"{aid:10s} {txt(areas.get(aid, {}).get('AreaName')):12s} {n:3d}")
```

---

## 5. 重新生成这些 JSON

游戏更新后：

```powershell
cd "C:\ARUANJIAN\Neverness To Everness\dtxport"
dotnet build -c Release
.\bin\Release\net10.0\DTExport.exe
```

输出到 `..\map_data\`。要增删导出的表，改 `dtxport\Program.cs` 里的 `Tables` 数组。

---

## 6. 相关文件

| 路径 | 说明 |
|---|---|
| `..\dtxport\Program.cs` | 导出器源码 |
| `..\map_coords.json` | 早期导出（只有 30 个图标，**不完整，别用**） |
| `..\map_coord_tool.py` | 坐标换算 + 612 图标验证脚本 |
| `..\地图解包流程.md` | 完整解包手册（含瓦片、配色、坑点） |
| `..\map_out\世界地图_最终版.png` | 26112×26112 世界地图 |
| `..\map_tiles\` | 全部瓦片 PNG（按目录分） |
