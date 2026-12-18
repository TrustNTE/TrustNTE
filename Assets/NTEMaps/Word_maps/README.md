# 地图成品索引

> 全部地图已统一标定，配色与游戏内一致（参考基准：`海特洛市_TestMap.png`）
> 生成脚本：`..\make_all_maps_calibrated.py`

---

## 瓦片原图在哪

切割后的瓦片 PNG 有两份：

| 位置 | 内容 | 说明 |
|---|---|---|
| **`..\map_tiles\<目录名>\`** |   **推荐用这个** | 按源目录分开，不会互相覆盖 |
| `..\map_png\` | 早期扁平导出 | `map_bigworld_*.png` 2601 张 + 各类图标，**目录信息丢失** |

### `..\map_tiles\` 完整清单

| 目录 | 张数 | 用途 |
|---|---|---|
| `13-bigworldmap-1` | 2601 | 主城 51×51（高清） |
| `13-bigworldmap-2` | 625 | 主城 25×25 |
| `13-bigworldmap-3` | 144 | 主城 12×12 |
| `13-bigworldmap-4` | 36 | 主城第 4 档（废弃） |
| `13-bigworldmap-fog_fog-1_images` | 576 | 迷雾 1 |
| `13-bigworldmap-fog_fog-6_image` | 289 | 迷雾 6 |
| `13-bigworldmap-fog_fog-7_image` | 484 | 迷雾 7 |
| `13-bigworldmap-fog_fog-8_image` | 1225 | 迷雾 8 |
| `bigworldmap` | 1936 | 海特洛市 44×44 |
| `bigworldmapSecond` | 484 | 海特洛市 22×22 |
| `bigworldmapThird` | 121 | 海特洛市 11×11 |
| `bigworldmapChessboard_Mainland` | 100 | 4N 沃伦大陆（彩色插画） |
| `bigworldmapChessboard_Village` | 100 | 4N 绵绵村 |
| `bigworldmapChessboard_Lake` | 100 | 4N 琥珀湖 |
| `bigworldmapChessboard_SnowMountain` | 225 | 4N 牛奶雪冰山 15×15 |
| `bigworldmapChessboard_Castle` | 100 | 4N 赤龙古堡 |
| `bigworldmapChessboard_Volcano` | 100 | 4N 巧克力火山 |
| `bigworldmapChessboard_Volcano_BigF` | 100 | 4N 火山大图 |
| `bigworldmap_bank_Floor1` | 100 | 银行 1F |
| `bigworldmap_bank_Floor2` | 100 | 银行 2F |
| `bigworldmap_bank_Floor3` | 100 | 银行 3F |
| `bigworldmap_bank_Floor4` | 100 | 银行 4F |
| `bigworldmap_bank_Floor4_New` | 100 | 银行 5F（**注意目录名是 4F_New**） |
| `bigworldmap_bank_Floor6` | 100 | 银行 6F |
| `bigworldmap_bank_Floor7` | 100 | 银行 7F |
| `DLC_RT_C1` | 64 | 赛车 C1 |
| `DLC_RT_C2` | 64 | 赛车 C2 |
| `bigworldmap_maskarea_*` | 各 36~256 | 区域遮罩（**纯白 alpha=0，不是底图**） |
| `minimapicon_*` | 各 24~114 | UI 图标（不是地图） |

### 瓦片的 pak 源头

```
Client\WindowsNoEditor\HT\Content\PatchPaks\pakchunk4-Windows_0_P.utoc
    └─ HT/Content/UI/UI/minimap/
         ├─ 13-bigworldmap-1/   map_bigworld_10001..12601.uasset
         ├─ bigworldmap/        map_bigworld_10001..11936.uasset
         ├─ bigworldmap_bank/Floor1/  YH_UI_Map_Bank_1F_10001..10100.uasset
         ├─ bigworldmapChessboard/Village/  YH_UI_Map_Village_10001..10100.uasset
         └─ DLC_RT_C1/          map_racingmap_10001..10064.uasset
```

重新导出瓦片：
```powershell
cd ..\bachexport
.\bin\Release\net10.0\DirectExport.exe "HT/Content/UI/UI/minimap" "..\map_tiles"
```

---

## 成品清单

### 主城（51×51）

| 文件 | 尺寸 | 说明 |
|---|---|---|
| `主城_世界地图_51x51.png` | 26112² |   完整世界，含岛屿/噗卡乐园 |
| `主城_LOD1_25x25.png` | 12800² | 低清 |
| `主城_LOD2_12x12.png` | 6144² | 更低清 |

### 海特洛市（测试地图 44×44）

| 文件 | 尺寸 | 说明 |
|---|---|---|
| `海特洛市_44x44.png` | 22528² |   标定基准 |
| `海特洛市_LOD1_22x22.png` | 11264² | 低清 |
| `海特洛市_LOD2_11x11.png` | 5632² | 更低清 |

### 4N 系列（10×10 / 15×15）

| 文件 | 尺寸 |
|---|---|
| `4N_沃伦大陆_10x10.png` | 5120²（彩色插画） |
| `4N_绵绵村_10x10.png` | 5120² |
| `4N_琥珀湖_10x10.png` | 5120² |
| `4N_牛奶雪冰山_15x15.png` | 7680² |
| `4N_赤龙古堡_10x10.png` | 5120² |
| `4N_巧克力火山_10x10.png` | 5120² |

### 银行（10×10）

| 文件 | 尺寸 | 源目录 |
|---|---|---|
| `银行_1F_10x10.png` | 5120² | `bigworldmap_bank_Floor1` |
| `银行_2F_10x10.png` | 5120² | `bigworldmap_bank_Floor2` |
| `银行_3F_10x10.png` | 5120² | `bigworldmap_bank_Floor3` |
| `银行_4F_10x10.png` | 5120² | `bigworldmap_bank_Floor4` |
| `银行_5F_10x10.png` | 5120² | `bigworldmap_bank_Floor4_New` |
| `银行_6F_10x10.png` | 5120² | `bigworldmap_bank_Floor6` |
| `银行_7F_10x10.png` | 5120² | `bigworldmap_bank_Floor7` |

### 赛车（8×8）

| 文件 | 尺寸 |
|---|---|
| `赛车_C1_8x8.png` | 4096² |
| `赛车_C2_8x8.png` | 4096² |

---

## 标定方法

解包瓦片存的是**线性空间**值，游戏显示前做了亮度重映射。
按源图主色分布分 4 组，各自查表：

| 组 | 适用 | 源图主色 | LUT |
|---|---|---|---|
| **city** | 13-bigworldmap-*, bigworldmap*, DLC_RT_* | 1(47%) 13(39%) 18(4%) 85(2%) | `0→18, 1→18, 8→13, 10→27, 13→33, 54→74` |
| **indoor** | bigworldmap_bank_Floor* | 0(90%+) 16 24 33 62 81 | `0→0, 16→30, 33→62, 81→145` |
| **ground** | bigworldmapChessboard_*（除 Mainland） | 16 38 49 0 62 | `0→0, 16→24, 38→52, 49→68, 85→118` |
| **color** | bigworldmapChessboard_Mainland | 全色域 0-255 | sRGB 编码 |

**校验基准**：`海特洛市_44x44.png` 的输出直方图主色 `18(49.9%) 13(36.4%)`，
对应游戏内实测 `18(50.4%) 13(13.2%)` —— 已对齐。

---

## 重新生成

```powershell
cd "C:\ARUANJIAN\Neverness To Everness"
python make_all_maps_calibrated.py
```

输出到本目录，同时生成 `_prev_*.png` 预览图。
