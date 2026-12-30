# 炼字坊（CharForge）

《杀戮尖塔 2》（Slay the Spire 2）模组：把牌名拆成单字卡，再把字卡拼成新的牌。战斗中操作手牌，战斗外操作永久牌组。

## 玩法

1. 游戏内顶栏点「炼字」（或控制台输 `charforge`）打开炼字坊；下文以战斗外的牌组操作为例。
2. 页签「拆字」：选一张牌组里的牌 → 原牌离开牌组，牌名里每个汉字变成一张「字形卡」进入牌组；牌已升级的，每一级强化还会多掉一张「+」字形卡。
   - 字形卡是同一注册类型 `ScratchCard`，1 费、无效果、稀有度衍生；显示的字（或加号）由实例参数 `Glyph` 决定（存档随 `SerializableCard.Props` 往返）。
3. 页签「拼字」：点选牌组里的字形卡 → 右侧实时列出这些字能拼出的所有原版牌（会跨角色、跨稀有度、含其它 mod 与后续更新的牌）→ 点选目标牌预览 → 合成。
   - 还没选字时，右侧自动提示牌组里全部字形卡能拼出的牌（标注所需字），点一条会自动勾选所需字形卡并预览；左侧标题也显示「能拼 N 种牌」。
   - 合成时消耗选中的字形卡，产出目标牌进牌组；多余的汉字自动变回字形卡。
   - 「+」字形卡用于升级：每用 1 个加号给目标牌升 1 级，上限是这张牌自己的最大升级等级；多出来的加号变回字形卡。自动提示也会提示可升级的目标（如「破击+」「破击++」）。
   - 牌名只取汉字，空格与标点忽略。

### 拆解页：可拼的新卡

- 按住窗口左上标题区域可拖动，窗口边缘限制在游戏视口内；页签与关闭按钮照常点击。
- 在「拆解卡牌」页打开「可拼的新卡」，只用已有字形卡盘点永久牌组尚未拥有的卡牌。不拆普通牌、不勾选材料，也不合成。
- 默认看永久牌组字形；战斗中可切换到「仅当前手牌」，战斗外固定看永久牌组。无论字形取自哪里，已拥有的牌始终按永久牌组的卡牌 ID 排除。
- 点击候选可查看卡面信息、所需字形和拼成后的余字。默认只显示字形已凑齐的卡；开启「只差一字」会切到恰缺一个汉字字形的候选，并标出缺字。重复用字需要对应数量的字形卡。

## 词库

词库在运行时（进入游戏后）从 `ModelDb.AllCards` 与各牌自己的本地化标题现建，不写死任何表。每次打开界面重建一次，所以其它 mod 的牌、游戏更新后的新牌都会自动进来。

## 入口

- 顶栏按钮「炼字」：战斗内外均可打开。
- 控制台命令 `charforge`。

## 构建与安装

```
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

默认游戏目录 `C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2`，可用 `-GameDir` 覆盖。需要 .NET 9 SDK 与游戏目录下的 `sts2.dll` / `GodotSharp.dll` / `0Harmony.dll`。

安装位置：`<游戏目录>\mods\CharForge\`（`CharForge.dll`、`CharForge.json`、`README.md`）。

## 依赖

- BaseLib（创意工坊，`dependencies` 已声明，硬依赖）

## 自动化测试

```
set MSBUILDENABLEALLPROPERTYFUNCTIONS=1
dotnet msbuild tests\CharForge.Tests\CharForge.Tests.csproj -t:RunSts2Tests -p:Sts2Path="<游戏目录>"
```

跑前需要把 BaseLib 临时拷进 `mods\` 根目录（`--force-steam=off` 看不到工坊），跑完删掉；用 `resource/PalSpire2/tools/TestStack.ps1 -On / -Off` 或手工拷贝。当前用例：注册、词库、拼字匹配、字形卡存档往返、拆解、合成、界面开关。

## 代码结构

- `src/ModEntry.cs` 入口与 Harmony 扫描
- `src/ForgeEntry.cs` 顶栏按钮、轻提示、控制台命令
- `src/ForgeScreen.cs` 界面（纯代码 Godot 控件自绘）
- `src/ForgeOps.cs` 拆字 / 拼字操作（移除牌、建字形卡、加牌进牌组）
- `src/Lexicon.cs` 运行时词库与匹配
- `src/ScratchCard.cs` 动态字形卡（单注册类型 + `Glyph` 参数）
- `src/Log.cs` 日志（`%APPDATA%\SlayTheSpire2\logs\CharForge.log`）
- `tests/CharForge.Tests` TestTheSpire headless 测试
