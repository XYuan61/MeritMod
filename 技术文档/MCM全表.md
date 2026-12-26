# MCM 全表

> 一句话：全项目**只有一个** MCM 类（`MeritModSettings`），**60 个设置项 / 22 个分组**。本篇是**全表 + 存值机制**。最要紧的一条机制：**MCM 按 C# 属性名存值** ⇒ **只改默认值不会生效**，想刷新老玩家的值**必须换属性名**（本文件已经为此刻意改过两次名）。

---

## 0 头部元信息

| 项 | 值 |
|---|---|
| 主题域 | MCM 设置（域 9，第 26 篇）|
| 基线 dll 版本 | `0.7.0`（`MeritModSubModule.cs:39`） |
| 基线源码 | `MeritMod_C#\Source\MeritModSettings.cs`（行数随改动，不写死）|
| 唯一 MCM 类 | `MeritModSettings : AttributeGlobalSettings<MeritModSettings>`（`:14`）|
| 统计 | **60 项** = **20 Bool** + 19 Integer + **10 FloatingInteger** + **10 Button** + 1 Dropdown；**22 个分组**（2026-12-22 按 `[SettingPropertyXxx(` 实测；删除了旧晋升奖励 3 项）|
| 机制细节 | `..\内部速查.md` §三（MCM 机制与取舍）|
| 各功能归属 | 其余各篇 §7（本篇只做总表与机制，不重复业务理由）|
| 最后核对 | 2026-12-22（按 `[SettingPropertyXxx(` 标记实测：Bool 20 / Integer 19 / FloatingInteger 10 / Button 10 / Dropdown 1 = **60**；唯一分组名 22 个）|

---

## 1 问题定义

MCM 设置看起来只是"一堆开关"，实际有两个**能单独出事**的问题：

1. **改默认值不生效**：MCM 用**属性名**做 JSON 键。玩家改过的值已经落在 JSON 里，你改 C# 里的 `= 1` 改成 `= 2`，读档时**旧值照样被读回来** ⇒ 新默认值永远不生效，而你在代码里看到的默认值却是新的 ⇒ **最容易骗到修改者**。
2. **改属性名会重置玩家配置**：这既是"让新默认值生效"的**唯一手段**，也是**破坏玩家设置**的手段。所以改名必须是有意识的动作，不能手滑。

⇒ 本篇的首要价值不是列清单，而是把**这条机制**和**它的代价**讲清楚。

---

## 2 实现全景

### 2.1 容器：只有一个 MCM 类

`MeritModSettings.cs:14-19`：

```csharp
public sealed class MeritModSettings : AttributeGlobalSettings<MeritModSettings>
{
    public override string Id         => "MeritMod_GlobalSettings";
    public override string DisplayName => "W-MeritMod 功勋晋升";
    public override string FolderName  => "MeritMod";
    public override string FormatType  => "json";
```

⚠️ **全项目只有这一个** `AttributeGlobalSettings` 子类（已全项目搜索确认）。所以「某个东西是不是 MCM 项」的判据**只有一条**：它在不在这 60 项里。

⚠️ **反例（容易被误认成 MCM 项）**：

| 看起来像 | 实际 |
|---|---|
| 「选拔 / 兵种树比例、动态上限」 | ⛔ **不是 MCM 项**，而且**这个机制本身已经不存在了**（⭐ 2026-10-21 · 0.6.0：`GetTreeDynamicCap` 等整条链随"批次提拔老兵"一起归档 ⇒ `_废弃功能\04`）|
| 「战功公式的系数」 | ✅ 是 MCM 项（8 个 `MeritWeight*`）|
| 「驻军/护民队是否自动招募」 | ⛔ **不是 MCM 项** —— 存在 `MeritHallRecord` 里，**每座院各自一个**（ch.20 §7.1）|

### 2.2 ⭐ MCM 按属性名存值（本篇最重要的一条）

`MeritModSettings.cs:166-174` 的原文：

> ⚠️⚠️ **属性名改过两次，两次都是为了"刷新老玩家默认值"，不是手滑、别再改回去**：
> MCM 的 JSON **按属性名存值**（实测玩家存档里就是 `"MeritPerProficiencyPoint": 100`）
> ⇒ **只改默认值、或只改显示名 = 旧值照旧被读回来，新默认值永远不生效**；改名后新键在 JSON 里不存在 ⇒ 走 C# 里的新默认值。
> MCM 读档只按定义逐个取值、**多余键忽略且不报错**（`BaseSettingsJsonConverter.cs:60-67`），写回时只写当前定义 ⇒ **旧键下次保存自动清掉**。

**三条推论**：

1. **想改默认值且要生效 ⇒ 必须换属性名**。
2. **改名后玩家自己调过的值会被重置为新默认** —— 这是**代价**，也是**本意**（两次改名都是为了这个）。
3. **删掉某个设置项是安全的**：JSON 里的残留键**无害且会自动清掉**（`:155`「玩家 JSON 里的残留键无害，不需要清理」）。

**两次改名史**（`:171-173`）：

| 次 | 旧名 → 新名 | 为什么 |
|---|---|---|
| 第 1 次 | `MeritPerProficiencyPoint` → `MeritPerFreeProficiencyPoint` | 让旧值 **100** 失效、默认变成 **1** |
| 第 2 次 | `MeritPerFreeProficiencyPoint` → `MeritFreeProficiencyPerMerit` | **语义从"除法阈值"变成"乘法系数"，名字含义也变了** ⇒ 必须换名，否则「每 5 战功 1 点」的旧值会被当「每战功 5 点」读进来，**点数暴涨 25 倍** |

### 2.3 60 项 / 22 分组分布

| 顶级 / 子组 | 项数 |
|---|---|
| ⭐ `基础功能/制式亲兵团`（2026-12-19 新组；2026-12-21 +编入费用倍率）| **3**（亲兵上限比例 + 亲兵熟练度成长倍率 + 亲兵编入费用倍率）|
| ⭐ `基础功能/晋升设置/侍从等级`（2026-10-17 新组；2026-10-18 +2 档）| **5** |
| ⭐ `村庄扩展/骑士领`（2026-10-24 晚从 `基础功能/晋升设置/附庸家族` 归入；2026-12-21 +家人 NPC 开关）| **7** |
| `村庄扩展/骑士领/测试` | **2**（`VassalEnfeoffDebug` + `KillCurrentKingForTest`；旧表写 1 是漏记）|
| ⭐ `百科/信鸽`（2026-11-19 新组）| **2**（`PigeonSystemEnabled` + `PigeonInstantDeliveryEnabled`）|
| `基础功能/战斗统计/战功权重` | **8**（最大一组）|
| `基础功能/开发者选项/作弊` | 1 |
| `基础功能/开发者选项/测试` | 2 |
| `基础功能/名字库/测试` | **2**（2026-10-22 加「打开名字库文件夹」）|
| `基础功能/英灵殿/测试` | 3 |
| `基础功能/大地图区域划分` | 1 |
| ⭐ `基础功能/界面显示`（2026-10-19 新组）| **1**（`BattleBannerEnabled` 战功横幅通知）|
| `侍从带队功能` | 3 |
| `侍从带队功能/部队移速` | 2 |
| `侍从带队功能/劫掠AI` | 1 |
| `侍从带队功能/自动募兵` | 1 |
| ⭐ `侍从带队功能/侍从战团`（2026-12-05 新组）| **2**（战团容量系数 + 作弊满级）|
| ⭐ `村庄扩展/荣军院`（2026-10-24 晚从 `荣军院功能` 归入）| 3 |
| `村庄扩展/荣军院/巡逻队` | 3 |
| `村庄扩展/荣军院/测试` | 1 |
| `战斗职位功能` | 5 |
| `战斗职位功能/测试` | 2 |
| **合计** | **60**（2026-12-22 复核：12-21 的 63 项删去旧晋升奖励 3 项）｜本表 **22 行 = 22 个唯一分组名**，逐行相加 = 60；旧计数已过期 |

⚠️ **分组名用 `/` 分层**（MCM 约定：子组在 `group` 名里，不在单独字段）—— 细节见 `..\..\SmithMod_C#\内部经验记录` §11.6 与 `..\内部速查.md` §三。
⚠️ **2026-10-17 计数变化**：46 → **53**（+7 个阈值滑块）、21 → **22** 组（+「侍从等级」）。
⚠️ **2026-10-18 计数变化（T1）**：53 → **55**（+2：`SquireRank4Merit` / `5Merit`，组仍是「侍从等级」不变）⇒ Integer 22 → **24**。
⚠️ **2026-10-18 预告（T2，本批后续）**：删掉 `VassalFamilyRank4Merit` / `5Merit` ⇒ 55 → **53**（回到 53 项）。⛔ **删项 = 动维护者配置资产，须单独授权**。
⚠️ **2026-10-18 实做（T2）**：55 → **51**（删 `VassalFamilyRank4Merit` / `5Merit` 与 2 个家族门槛滑块，已获维护者授权）。
⚠️ **2026-10-19 计数变化**：51 → **52**（+`ClanRecordsTabsEnabled` 家族界面服役记录四页开关，默认**关闭**）、22 → **23** 组（+「界面显示」）⇒ Bool 15 → **16**。
⚠️ **2026-10-24 晚（村庄扩展归组）**：**项数与组数不变（52 项 / 22 组）**，只是把 基础功能/晋升设置/附庸家族 ⇒ 村庄扩展/骑士领、荣军院功能 ⇒ 村庄扩展/荣军院（含 /测试 与 /巡逻队）。MCM 按**属性名**存值 ⇒ 归组**不动玩家已存配置**。
⚠️ **2026-10-24 晚·九**：52 → **53** 项（+`BattleBannerEnabled`「战功横幅通知」，组 `基础功能/界面显示`；只控弹不弹，记账照常）｜组数不变（22）。
⚠️ **2026-10-29**：53 → **54** 项（+`SquireArmyJoinMode`「侍从部队加入军团」，**MCM 首次出现 Dropdown 类型**，组 `侍从带队功能`）｜组数不变（22）。
⚠️ **2026-11-05**：54 → **53** 项（删 `ClanRecordsTabsEnabled`「家族界面：服役记录四页」，功能整体退役）｜组数不变（22；「界面显示」组剩战功横幅通知 1 项）。

---

## 3 代码文件与职责（按执行先后顺序）
执行顺序：见下表「职责」列的先后（改一处前先看 §5 数据流确认上下游）。


| 位置 | 行 | 职责 |
|---|---|---|
| `MeritModSettings` 类头 | `:14-19` | `Id` / `DisplayName` / `FolderName` / `FormatType` |
| 构造函数（按钮绑定）| `:21-150` | 10 个 `Action` delegate 的实现（§5.2）|
| 晋升设置注释块 | `:152-174` | **⭐ MCM 存值机制 + 两次改名史** |
| 旧晋升奖励 | 已删除 | `MeritFreeProficiencyPerMerit` / `MeritPerAttributePoint` / `MeritPerFocusPoint` 已移除 |
| 村庄扩展/骑士领 | `:253-322` | 6 项数值 + 2 项测试（2026-10-20 加「AI 领主生成附属家族」；2026-10-24 晚归入「村庄扩展」）|
| 战功权重 | `:307-390` | 8 项 |
| 藏兵洞（自定义 setter）| `:384-398` | `EnableHideout` |
| 侍从带队 | `:455-520` | 6 项 |
| 荣军院 | `:480-600` | 6 项（含巡逻队 2 项）|
| 战斗职位 | `:610-680` | 7 项 |
| 调试日志（自定义 setter）| `:682-700` | `DebugLogMaster` |
| ⭐ 百科/信鸽（2026-11-19 加）| `:307-330` 附近 | `PigeonSystemEnabled`：关掉后按钮隐藏、不再派信，**已派出的照常回信**；`PigeonInstantDeliveryEnabled`（默认关）：开启后付款即弹确认、不再等 1~2 天 |
| ⭐ 界面显示（2026-10-19 新组）| 见 §2 分组表 | 1 项：`BattleBannerEnabled`（战功横幅通知，默认开启）；~~服役记录四页开关~~已于 2026-11-05 删除 |
| ⭐ 开发者选项/测试（2026-11-29 加按钮）| `MeritModSettings.cs` 尾部 | `TestChildbirthButton`（Action，空 setter，对第一对已婚侍从夫妻调原生 `HeroCreator.DeliverOffSpring`）；生育修复本身常开、无开关 |

---

## 4 依赖的原生 API（MCM 框架）

> 完整语义在 `..\内部速查.md` §三 与 `..\..\SmithMod_C#\内部经验记录` §11.6；此处只留指针。

| MCM 元素 | 用在本项目 | 关键语义 | 证据 |
|---|---|---|---|
| `AttributeGlobalSettings<T>` | 类继承 | 全局设置（非战役内） | [源码/反编译] |
| `[SettingPropertyBool(...)]` | **20 项** | 布尔开关 | [源码/反编译] |
| `[SettingPropertyInteger(...)]` | **19 项** | 整数，**必须给 min/max** | [源码/反编译] |
| `[SettingPropertyFloatingInteger(...)]` | **10 项** | 浮点（MCM 用整数滑块表示） | [源码/反编译] |
| `[SettingPropertyButton(...)]` | **10 项** | 按钮，绑定 `Action`（新增「立即分娩」） | [源码/反编译] |
| `[SettingPropertyGroup("A/B/C")]` | **22 个唯一值** | **斜杠分层**，子组写在 group 名里（60 项各带一条 group 标记） | [源码/反编译] |
| `SettingPropertyDefinition.Order` | — | 同组内排序（细节 §11.6） | [源码/反编译] |
| `RequireRestart` | 全部 `false` | 本项目全部即时生效（除少数自注释说明） | [源码/反编译] |
| `HintText` | 大部分项 | **一行中文**，细节放 JSON | [源码/反编译] |
| `BaseSettingsJsonConverter.cs:60-67` | — | **读档按定义逐个取值、多余键忽略且不报错** | [源码/反编译] |

---

## 5 数据流

### 5.1 读值流程

```
玩家 JSON（Configs\MeritMod\GlobalSettings.json）
  → MCM 按**属性名**逐个匹配 60 项定义
      · 匹配上 ⇒ 用 JSON 里的值（**覆盖 C# 默认值**）
      · 匹配不上 ⇒ 用 C# 里的 `= X` 默认值
      · JSON 里多余键 ⇒ **忽略且不报错**，下次保存时清掉
  → MeritModSettings.Instance.XXX
```

⚠️ 所以「我在代码里把默认值从 100 改成 1」对**老玩家**完全无效（§2.2）。

### 5.2 10 个按钮（`Action` delegate，构造函数 `:21-150` 绑定）

| # | 属性 | 显示名 | 做什么 |
|---|---|---|---|
| 1 | `ExportNameLibrary` | 重新导出原生名字库 | `NameLibrary.ManualExport()` |
| 2 | `OpenNamesFolder`（2026-10-22 新）| 打开名字库文件夹（姓名库 + 横幅库）| `System.Diagnostics.Process.Start(explorer.exe, 引号包裹的 MeritPaths.NamesDir)` —— ⚠️ 路径含空格，**引号不能省** |
| 2 | `RunValhallaSelfTest:536` | 英灵殿自检（快照往返）| `ValhallaSnapshotService.RunSelfTest()` |
| 3 | `RestoreValhallaFromSave:543` | 从当前存档恢复英灵名录 | `ValhallaManager.RestoreFromInnerBackup()` |
| 4 | `RunValhallaCoverageAudit:550` | 英灵快照体检（字段覆盖审计）| `ValhallaSnapshotService.RunCoverageAudit()` |
| 5 | `PurgeOrphanHallNames:591` | 清理残留的荣军院名字（自愈）| `MeritHallManager.PurgeOrphanCustomNames` |
| 6 | `GrantCombatRolesToAllVeterans:673` | 测试：给全体老兵随机分配战斗职位 | `MeritCombatRoleService.GrantRandomToAll()` |
| 7 | `ClearAllCombatRoles:680` | 测试：清除所有战斗职位 | `MeritCombatRoleService.ClearAll()` |
| 8 | `KillCurrentKingForTest:227` | 测试：杀死当前国王（触发选王）| 附庸家族测试用 |
| 9 | `TestChildbirthButton` | 立即分娩（原生）| 对第一对已婚侍从夫妻调 `HeroCreator.DeliverOffSpring`；测试用，可能崩游戏 |

⚠️ **按钮的共同点**：全部通过 `InformationManager.DisplayMessage` 反馈结果（`:26`、`:32`、`:40` 等），**不自建 UI**（`..\内部开发规范` §一.1）。

### 5.3 2 个自定义 setter（有额外逻辑）

| 属性 | 行 | 额外逻辑 |
|---|---|---|
| `EnableHideout` | `:389` | 藏兵洞（**Alt+P**）：一个不分位置、容量无限的兵员仓库，可任意存取士兵，且**接入侍从士兵功勋档案** |
| `DebugLogMaster` | `:687` | 改开关**即时生效** —— 调 `MeritDebug.InvalidateCache()`（`:695`）|
| `TestChildbirthButton` | — | 文件尾部（Button）| 立即分娩（原生）：对第一对已婚侍从夫妻调 `HeroCreator.DeliverOffSpring` |

---

## 6 关键设计决策

### 6.1 改默认值必须改名（最贵的教训）

见 §2.2。**这条已经踩了两次**，而且两次都是**有意为之**。

⚠️ **判据**：改完 MCM 默认值后，问自己一句「**老玩家读档后会拿到新值吗？**」—— 答"不会"就对了（除非你换了名）。

⚠️ **授权边界**（`..\内部开发规范` §一.5）：
> **改属性名 / 重置配置 / 迁移换键都会动到维护者配置，必须维护者明确授权**；改代码默认值本身不构成授权。

### 6.2 旧晋升奖励设置已删除

2026-12-22：随亲兵系统（0.7.0）改为按 8 项技能自动折算属性/专精点，旧「每1战功给X点自由熟练度 / 每X战功给1属性点 / 每X战功给1专精点」三个 MCM 项与 `MeritPromotionReward` 死类已删除；旧 JSON 键由 MCM 忽略并在下次保存时清掉。

### 6.3 互斥项用自定义 setter，不用联动逻辑散在调用处

> ⚠️ **2026-10-21：这条决策的对象已删除** —— `UseRealisticDistribution` / `UseClassicDistribution` 两个互斥项随「逐人真实记账」退场（`_废弃功能\05`）。**但这条原则本身仍然有效**：以后若有互斥项，互斥写在 **setter 里**，别散在调用处。
**为什么**：如果把互斥写在 UI 或调用处，只要新增一个入口就漏一次 ⇒ 出现「两项全关」的非法状态。

### 6.4 退役选项静默归档，不删键

`:154-156`：2026-09-26 方案 A 把「每服役天数给自由熟练度」/「每击杀给自由熟练度」两个选项**删除（静默归档）**——
> 它们只是不再被读取；玩家 JSON 里的残留键无害，不需要清理。

**为什么**：删定义 + 残留键由 MCM 自动清（§2.2 第 3 条推论）⇒ **不需要写迁移代码**。

### 6.5 一行中文 + JSON 细节

`HintText` 只写**一行中文**，把细节留给实现与 JSON（`..\内部开发规范` §一 维护者偏好）。
⚠️ **玩家可见文本禁写 Markdown 记号**（UI 不解析会原样显示）。

---

### 6.6 本节证据对照

| 决策 | 证据标号 | 依据 |
|---|---|---|
| 6.1 改默认值必须改名（最贵的教训） | [实测] | 正文所述（未标具体行号） |
| 6.2 自由熟练度必须是乘法 | [实测] | 正文所述（未标具体行号） |
| 6.3 互斥项用自定义 setter，不用联动逻辑散在调用处 | [源码/反编译] | 2026-10-21 |
| 6.4 退役选项静默归档，不删键 | [源码/反编译] | 2026-09-26 |
| 6.5 一行中文 + JSON 细节 | [实测] | 正文所述（未标具体行号） |

## 7 调参口全表（⭐ 本篇主体：60 项）

> 格式：**属性名** = 默认值（行号）— 显示名。「组」用 `/` 分层。
> ⚠️ 改任一项都要先读 §2.2（默认值改了不生效）与 `..\内部开发规范` §一.5（改键名要授权）。

### 7.1 晋升设置（5 项）

| 属性 | 默认 | 行 | 显示名 / 说明 |
|---|---|---|---|
| ⭐ `SquireRank1Merit` | **1000** | 晋升设置段 | 侍从1级所需战功（100~50000）⚠️ 读取口 `SquireRank1MeritOn` 有单调钳制 |
| ⭐ `SquireRank2Merit` | **3000** | 同上 | 侍从2级所需战功；自动 ≥ 1级+1 |
| ⭐ `SquireRank3Merit` | **10000** | 同上 | 侍从3级所需战功；**同时是分封门槛**（`VassalClanService.RequiredMerit`）|
| ⭐ `SquireRank4Merit` | **20000** | 同上 | 🆕 2026-10-18：侍从4级（熟练骑士）所需战功（**100~100000**，不是 50000）；自动 ≥ 3级+1 |
| ⭐ `SquireRank5Merit` | **30000** | 同上 | 🆕 2026-10-18：侍从5级（传奇骑士，**满级**）所需战功（100~100000）；自动 ≥ 4级+1 |
| — | — | — | 组：`基础功能/晋升设置/侍从等级`（旧三项奖励组已删除） |

### 7.1b 制式亲兵团（3 项 · 2026-12-19 新组；2026-12-21 +编入费用倍率）

| 属性 | 默认 | 行 | 显示名 / 说明 |
|---|---|---|---|
| `RetainerCapPercent` | **30** | 晋升设置段后 | 亲兵上限比例（%）（5~60）；亲兵上限 = 部队成员容量上限 × 该百分比；读取口 `RetainerService.GetCap/GetCapRatio` |
| `RetainerGrowthMultiplier` | **1.00f** | 同上 | 亲兵熟练度成长倍率（0.2~5）；实战/坐镇/行路技能经验统一乘此倍率；读取口 `RetainerProgression.AddSkillXp` |
| ⭐ `RetainerEnlistCostMultiplier` | **0.80f** | 2026-12-21 新增 | **亲兵编入费用倍率**（0~1）；编入买断费 = 原兵种全身装备默认价值合计 × 此倍率（四舍五入）；读取口 `RetainerService.GetEnlistCostRatio` / `GetEnlistCost` |

组：`基础功能/制式亲兵团`（3 项）

### 7.2 附庸家族（9 项）

> ⚠️ **2026-10-18（T2）删掉 4 项**：`VassalFamilyRank2~5Merit`。原因：家族等级改成「**跟随始祖军衔 − 2**」，不再有家族战功门槛（详见 `骑士领调动.md` §3）。本次删项**经维护者明确授权**（"全删 4 个"）。
> ⭐ **2026-10-20 新增 `AiVassalSpawnEnabled`**：AI 领主「诞生」侍从附属家族的**独立开关**（默认开启）。此前它没有自己的闸、只跟着 `VassalSystemEnabled` 跑 ⇒ 无法"骑士领照常结算、世界里不再长新家族"。

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `VassalEnfeoffDebug` | `false` | `:263` | 分封调试：忽略条件（调试用）|
| `VassalSystemEnabled` | `true` | `:271` | 附庸家族功能总开关 |
| ⭐ `AiVassalSpawnEnabled` | **`true`** | `:284` | **AI 领主生成附属家族**（🆕 2026-10-20；只停"新建"，已有的保留）|
| ⭐ `VassalClanFamilySpawnEnabled` | **`true`** | `:399` | **侍从建家族生成家人 NPC**（🆕 2026-12-21；默认开启；仅玩家侍从经 `VassalClanService.CreateVassalClan` 建的家族；AI 附属家族不受影响）|
| `VassalTavernIncomeRatio` | `0.5f` | `:298` | 骑士领酒馆收入系数 |
| `VassalTaxBasePerHearth` | **2** | `:305` | 村庄税收估算基数（第纳尔/户）|
| `VassalTaxShareRatio` | `0.2f` | `:312` | 村庄税收分成比例 |
| `VassalIgnoreMeritLimits` | `false` | `:320` | 解除战功限制 |
| `KillCurrentKingForTest` | — | `:291`（Button）| 测试：杀死当前国王（触发选王）|

组：`村庄扩展/骑士领`（**7 项**）+ `…/测试`（2 项）

⚠️ **两个开关是「与」关系，不是替代关系**（`MeritCampaignBehavior.OnDailyTick`）：
`VassalSystemOn` 为假 ⇒ 整块（骑士领日结算 + AI 生成）都不跑；`AiVassalSpawnOn` 为假 ⇒ 只有 AI 生成停，骑士领照结。
读取口 `MeritModSettings.AiVassalSpawnOn`（`:523`，取不到设置对象 ⇒ **true**，与其它总开关一致）。

⭐ **2026-12-21 新增 `VassalClanFamilySpawnEnabled`（默认开启）**：侍从经 `VassalClanService.CreateVassalClan` 建家族时，按原版同伴分封生成 2 名同族 NPC（同文化 `LordTemplates`、随机年龄、两套固定技能预设、入族/入定居点/与玩家及彼此关系 +5~10）；覆盖村庄骑士领与城/堡封臣两条路径；AI 附属家族（`MeritAiVassalService` 自己的 4 口之家）不受影响。读取口 `MeritModSettings.VassalClanFamilySpawnOn`（`:665`，取不到设置对象 ⇒ **true**）。

### 7.3 战斗统计（10 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `MeritWeightServiceDay` | **5** | `:314` | 服役战功权重（每天）|
| `MeritWeightBattle` | **5** | `:323` | 参战战功权重（每场）|
| `MeritWeightLordKill` | **10** | `:332` | 斩将战功（每次）|
| `MeritWeightFirstOverWall` | **15** | `:341` | 先登战功（每次）|
| `MeritWeightBreakFormation` | **15** | `:350` | 陷阵战功（每次）|
| `MeritWeightCaptureBanner` | **10** | `:359` | 夺旗战功（每次）|
| `MeritBreakFormationKillThreshold` | **10** | `:368` | 陷阵击杀阈值（单场）|
| `MeritGlobalMultiplier` | **`1f`** | `:378` | 全局战功倍率 |

组：`基础功能/战斗统计/战功权重`（8）

⚠️ **改这 8 个权重会连锁重算全部历史档案**（`MeritScore` 是 `[JsonIgnore]` 实时计算属性）—— 改前必读 `战功公式与战斗结算.md`（ch.17）。

### 7.4 开发者选项（3 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `EnableHideout` | `false` | `:389` | 启用藏兵洞（作弊）**Alt+P**；不分位置、容量无限的兵员仓库，可任意存取士兵，且接入侍从士兵功勋档案 **⚠️ 自定义 setter** |
| `DebugLogMaster` | `false` | `:687` | 调试日志总开关；开启后才输出各模块详细调试日志，关闭时只保留错误日志与生命周期摘要 **⚠️ 自定义 setter（即时生效）** |

组：`基础功能/开发者选项/{作弊,测试}`

### 7.5 名字库 / 英灵殿 / 大地图（6 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `ExportNameLibrary` | — | Button | 重新导出原生名字库 |
| `OpenNamesFolder` | — | Button（**2026-10-22 新**）| **打开名字库文件夹（姓名库 + 横幅库）** |
| `RunValhallaSelfTest` | — | `:536`（Button）| 英灵殿自检（快照往返）|
| `RestoreValhallaFromSave` | — | `:543`（Button）| 从当前存档恢复英灵名录 |
| `RunValhallaCoverageAudit` | — | `:550`（Button）| 英灵快照体检（字段覆盖审计）|
| `MapKingdomLabelsEnabled` | `true` | `:633` | 大地图显示区域划分 |

组：`基础功能/名字库/测试`、`…/英灵殿/测试`、`…/大地图区域划分`

### 7.6 侍从带队（7 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `SquirePartySystemEnabled` | `true` | `:455` | 侍从带队功能总开关 |
| `SquireWageEnabled` | `true` | `:462` | 向侍从发放日薪 |
| ⭐ `SquireArmyJoinMode` | **`玩家可以拉`**（下拉 0/1/2） | `:682` | 侍从部队加入军团 |
| `SquireIndependentSpeedMult` | **`1.2f`** | `:470` | 独立行动速度倍率 |
| `SquireFleeSpeedMult` | **`1.2f`** | `:502` | 遇敌逃离速度倍率 |
| `SquireRaidRetreatRatio` | `0.5f` | `:510` | 劫掠回撤兵力比例 |
| `SquireRecruitTargetRatio` | `0.8f` | `:518` | 自动募兵上限比例 |
| ⭐ `WarbandCapacityMultiplier` | **`2`**（1~10） | `:825` | 战团容量系数（下属上限 = 队长有效等级 × 系数） |
| ⭐ `WarbandCheatMaxRank` | **`false`** | `:832` | 作弊：按 5 级队长计算战团容量 |

组：`侍从带队功能`（3）+ `/部队移速`（2）+ `/劫掠AI`（1）+ `/自动募兵`（1）+ `/侍从战团`（2）

### 7.7 荣军院（7 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `MeritHallSystemEnabled` | `true` | `:480` | 荣军院功能总开关 |
| `PatrolSceneShowEnabled` | `true` | `:784` | 村庄内巡逻队表演（关闭后进村不生成场景小队）|
| `PatrolFormation` | **0** | `:487` | 巡逻队队形（0 = 2×2 尾随 / 1 = 两前两后）|
| `PatrolTidiness` | **`1f`** | `:494` | 巡逻队整齐度（1 = 更自然；0 = 严丝合缝）|
| `MeritHallMarketSharePercent` | **0** | `:574` | 荣军院产出交给村民售卖的比例 |
| `MeritHallMaidProficiencyPool` | **600** | `:584` | 侍女熟练度总池 |
| `PurgeOrphanHallNames` | — | `:591`（Button）| 清理残留的荣军院名字（自愈）|

组：`村庄扩展/荣军院`（3）+ `/巡逻队`（3）+ `/测试`（1）

⚠️ **驻军/护民队是否自动招募不在这里** —— 那是 `MeritHallRecord` 上的**每院独立开关**（ch.20 §7.1），不是 MCM 项。

### 7.8 战斗职位（7 项）

| 属性 | 默认 | 行 | 显示名 |
|---|---|---|---|
| `MeritCombatRoleSystemEnabled` | `true` | `:610` | 战斗职位系统总开关 |
| `MeritVeteranMarkerEnabled` | `true` | `:618` | 显示老兵标识 |
| `MeritCombatRoleMarkerEnabled` | `true` | `:648` | 显示职位标识 |
| `MeritCombatRoleAuraEnabled` | `true` | `:656` | 战斗职位加成 |
| `MeritCombatRolePowerScale` | **100** | `:666` | 加成强度倍率（ch.23 §7 的「战斗职位强度倍率」）|
| `GrantCombatRolesToAllVeterans` | — | `:673`（Button）| 测试：给全体老兵随机分配战斗职位 |
| `ClearAllCombatRoles` | — | `:680`（Button）| 测试：清除所有战斗职位 |

组：`战斗职位功能`（5）+ `/测试`（2）

### 7.9 计数核对

**17** Bool + **20** Integer + **8** FloatingInteger + **10** Button + **1** Dropdown = **56** ✅（2026-11-29 按 `[SettingPropertyXxx(` 实测复算；生育修复常开后删了原 bool）

### 7.10 开发者测试 · 生育（1 项）

| 属性 | 默认 | 行 | 显示名 / 说明 |
|---|---|---|---|
| `TestChildbirthButton` | — | 文件尾部（Button）| 立即分娩（原生）：对第一对已婚侍从夫妻调 `HeroCreator.DeliverOffSpring`；只在战役且存在已婚侍从夫妻时执行 |

组：`基础功能/开发者选项/测试`（与 `DebugLogMaster` 同组）

---

## 8 兼容性与边界

### 8.1 老档 / 老配置

| 场景 | 处理 |
|---|---|
| 玩家 JSON 有已删除的键 | MCM **忽略且不报错**，下次保存自动清掉（§2.2 第 3 条推论）|
| 玩家 JSON 缺新加的键 | 走 C# 默认值 |
| 想刷新老玩家某个值 | **必须换属性名**（§2.2），并接受「玩家自己调过的值被重置」这个代价 |
| 属性名被改 | ⚠️ 玩家该配置**全部回默认** |

### 8.2 边界

- ⛔ **改属性名 = 改玩家配置**，必须**维护者明确授权**（`..\内部开发规范` §一.5）。
- ⛔ **改代码默认值不构成授权** —— 它只是"新玩家的初值"，老玩家完全不受影响。
- ⛔ **不要给 MCM 项加 `+/-` 按钮或输入框**（维护者明确不要，`..\内部开发规范` §一）。
- ⛔ **玩家可见文本禁写 Markdown 记号**。
- ⚠️ **`HintText` 只写一行中文**，细节放实现/JSON。
- ⚠️ **判断"是不是 MCM 项"只能看这 60 项**（§2.1），别按"看起来像设置"猜。

---

## 9 量具与判据（去哪 / 做什么 / 看到什么算对 / 不对怎么查）

> **四要素读法**：**去哪** = 游戏内对应界面 + `Modules\MeritMod\logs\MeritMod.log`（调试级开关见 §7）；**做什么** = 按每行场景各复现一次；**看到什么算对** = 表中「判据 / 期望 / 该看到什么」列；**不对怎么查** = 先看该行「日志 / 观察点」是否出现 —— 没出现说明该埋点没走到（按 §4 的挂点顺序回查），出现了但结果不对说明判据逻辑写错。

| 想验证的事 | 判据 | 做法 |
|---|---|---|
| MCM 项总数 | **60**（20+19+10+10+1） | 数 `[SettingPropertyXxx(` 标记（⚠️ 不含 `[SettingPropertyGroup`）|
| 分组数 | **22**（唯一值；60 项各有一条 group 标记） | 数唯一 `[SettingPropertyGroup("…")]` 值 |
| 某项真的在 MCM 里 | 在 `MeritModSettings` 里且有 `[SettingPropertyXxx]` | 搜索属性名 |
| 某个项/字符串**进没进 dll** | 设置名 / 分组名 = **UTF-8**（CustomAttribute blob 的 SerString）；运行期日志与提示串 = **UTF-16LE**（`#US` 堆）| ⭐ **两种编码都要搜**；最稳的是用 `Mono.Cecil` 直接读属性上 `SettingPropertyBool` 的参数。⚠️ **只搜 UTF-16 必然假阴性**（2026-10-20 又踩一次）⇒ `..\内部资料\15-判断与口径纪律.md` §⑤ |
| 改默认值有没有生效 | **看老档的表现**，不是看代码 | 老档读档后值没变 ⇒ 正常（§2.2）|
| 改名有没有生效 | 老档该值**回到新默认** | 改完读老档验证 |
| 按钮有没有反应 | 屏幕弹出 `InformationManager` 消息 | 点按钮看局内提示 |
| 按钮是否真的**只在开启时才该有** | `DebugLogMaster` 关 ⇒ 无调试级日志；开 ⇒ 有 | 看 `Modules\MeritMod\logs\MeritMod.log` |

⚠️ **判据要判结果**：`SettingPropertyButton` 的 `Action` 如果是 `null`（构造函数没绑），MCM 里点了**什么都不会发生**。所以新增按钮必须**同轮在构造函数里绑定**（§5.2）。

---

## 10 版本沿革

| 日期 | 变更 | 依据 |
|---|---|---|
| 2026-09-26 | 方案 A：自由熟练度改按战功算；删「每服役天数 / 每击杀给自由熟练度」两项（静默归档）| `:154-156` |
| 2026-09-26 | 第 1 次改名 `MeritPerProficiencyPoint` → `MeritPerFreeProficiencyPoint`（刷新默认 100→1）| `:171` |
| 2026-10-02 | 自由熟练度改 1:1，**语义从除法改成乘法** | `:158-164` |
| 2026-10-02 | 第 2 次改名 `MeritPerFreeProficiencyPoint` → `MeritFreeProficiencyPerMerit`（语义变了必须换名）| `:172-173` |
| — | 战斗职位 7 项接入 | `:610-680` |
| **2026-10-22** | **+1 项按钮**：`OpenNamesFolder`「打开名字库文件夹（姓名库 + 横幅库）」（`基础功能/名字库/测试`，组内 1→2）⇒ 总项数 **51 → 52**、按钮 **8 → 9**；MCM 属性名是**新增**不是改名，老配置键一个没动 | 维护者：「和姓名库一起做一个 MCM 按钮，点击后直接打开这个文件夹」|
| — | 大地图区域划分开关接入 | `:633` |
| **2026-10-17** | ⭐ **+7 个阈值滑块**（侍从1~3级 / 家族2~5级）⇒ 46 → 53 项、21 → 22 组；**新增读取口**（单调钳制）：`SquireRank1~3MeritOn` / `VassalFamilyRank2~5MeritOn` | `军衔与爵位.md` §7、`..\内部交接记录` §2.0v |
| **2026-10-29** | ⭐ **+1 个下拉框** `SquireArmyJoinMode`（侍从部队加入军团：不加入 / 玩家可以拉 / 全部领主可以拉，**默认玩家可以拉**）⇒ 项数 +1（MCM 首次出现 Dropdown 类型） | `侍从部队自建AI.md` §7/§8、`..\内部交接记录` §2.0bp |
| **2026-10-18** | ⭐ **T1：+2 个侍从滑块**（`SquireRank4Merit` = 20000 / `SquireRank5Merit` = 30000，范围 **100~100000**，组不变）⇒ 53 → 55 项；读取口 `SquireRank4MeritOn` / `5MeritOn` 同样单调钳制 | 计划书 §四 T1、`成长与背景.md` §7.1 |
| **2026-10-18** | ⭐ **T2：−4 个家族滑块**（`VassalFamilyRank2~5Merit` 全删，**经维护者授权**）⇒ 55 → **51** 项（Integer 24 → 20）；家族等级改「跟随始祖军衔 − 2」 | 计划书 §四 T2、`骑士领调动.md` §3 |
| **2026-10-19** | +1 项 `ClanRecordsTabsEnabled`（家族界面服役记录四页，**默认关闭**）、+1 组「界面显示」⇒ 51 → 52 项、22 → 23 组 | `<项目>\家族界面服役记录四页.md` |
| **2026-10-20** | ⭐ **+1 项 `AiVassalSpawnEnabled`**（「AI 领主生成附属家族」，**默认开启**，组不变）⇒ 52 → **53** 项（Bool 16 → 17）；读取口 `AiVassalSpawnOn`（取不到 ⇒ true）；服务侧闸门 `MeritAiVassalService.GateSpawnSwitch`。**不改默认行为**，只是多一个能关掉的口子 | 维护者 2026-10-20 要求、`骑士领调动.md` §3.7 |
| **2026-12-21** | ⭐ **+1 项 `VassalClanFamilySpawnEnabled`**（「侍从建家族生成家人 NPC」，**默认开启**，组 `村庄扩展/骑士领`）⇒ 61 → **62** 项（Bool 19 → 20），组数不变（25）；读取口 `VassalClanFamilySpawnOn`；仅 `VassalClanService.CreateVassalClan` 使用（村/城/堡共用；AI 附属家族不受影响）| 维护者 2026-12-21 要求、`骑士领调动.md` §3.6c |
| **2026-12-21** | ⭐ **+1 项 `RetainerEnlistCostMultiplier`**（「亲兵编入费用倍率」，0~1，**默认 0.80**，组 `基础功能/制式亲兵团`）⇒ 62 → **63** 项（FloatingInteger 9 → 10），组数不变（25）；读取口 `RetainerService.GetEnlistCostRatio`；`GetEnlistCost` 统一乘并四舍五入，面板/批量/扣款同源 | 维护者 2026-12-21 要求、`制式亲兵团.md` §7 |

---

| **2026-10-21** | ⭐ **−2 项：删掉「真实击杀分配 / 经典抢功模式」**（`UseRealisticDistribution` / `UseClassicDistribution` 及其自定义 setter）⇒ **51 项 / 22 组**（Bool 17→15；组「基础功能/战斗统计/击杀分配」整个消失）。原因 = 击杀归属改逐人真实记账 ⇒ `_废弃功能\05` |
| **2026-11-01** | ⚠️ **计数订正（零代码改动）**：实测 **54 项 = 16 Bool + 20 Integer + 8 FloatingInteger + 9 Button + 1 Dropdown**、22 组。此前写 53 是**漏算 Dropdown** —— 2026-10-29 加的 `SquireArmyJoinMode`（侍从部队加入军团），上表已记「项数 +1」但 §0 / §7.9 的类型统计没跟；§7.1 / §7.2 标题的「（7 项）」同为少 1（两节表格本身各 8 行）| 本篇 §7.9 实测（`MeritModSettings.cs`）；波及 `..\内部开发规范` §一.5、`..\内部速查.md` §四、`_功能索引.md` 域 9、`_功能树.md` §3.9 |

## 11 已知限制与未决

1. ⚠️ **域 9 的旧描述里有一条是错的**：「选拔 / 兵种树比例、动态上限」**不是 MCM 项** —— 而且 ⭐ **2026-10-21（0.6.0）起整条机制已归档**（原硬编码在 `MeritDataManager.GetTreeDynamicCap`，现已删除 ⇒ `_废弃功能\04`）。本篇 §2.1 已订正。
2. ⚠️ **`MeritGlobalMultiplier`（`:378`）与 `MeritCombatRolePowerScale`（`:666`）名字相近但作用完全不同**：前者是**战功公式的全局倍率**，后者是**战斗职位光环的强度倍率**。别混。
3. **`RequireRestart` 全部为 `false`** —— 但**面板 / dll 只在进程启动时读一次**（`..\内部开发规范` §零.5）⇒ UI 相关的开关改完仍需重启才能看到布局变化。
4. **`SettingPropertyDefinition.Order` 的具体配置未逐项核对**（本篇按分组与行号排序，未核 MCM 面板里的实际显示顺序）。
5. 8 个按钮中，有 3 个是**英灵殿专用**（自检 / 恢复名录 / 覆盖审计）、2 个是**战斗职位测试**、1 个**附庸家族测试**、1 个**名字库导出**、1 个**荣军院自愈** —— ⚠️ 这些都属于"调试/自愈"性质，不是玩家日常功能。
6. 各**设置的业务含义与调参后果**不在本篇（本篇只做总表）—— 分别见对应功能篇 §7。
7. ⚠️ **7 个阈值滑块不是普通整数项**：它们是"派生规则的输入"（侍从等阶 / 家族等级 / 爵位 / 分封门槛）⇒ ⚠️ **改任一个都会立刻重算一批人的等级**（战功数字不变）。这是刻意的（维护者要的就是可调），但改前要想到后果。
8. ⚠️ **读取口 ≠ 属性**：业务代码必须走 `SquireRank1~3MeritOn` / `VassalFamilyRank2~5MeritOn`（钳制在里面）；直接摸 `Instance.SquireRank1Merit` 会**绕过单调钳制**、可能算出倒挂等级。

---

## 12 扩展指南

**想加一个 MCM 项**：
1. 在 `MeritModSettings` 里加属性 + `[SettingPropertyXxx("显示名", …)]` + `[SettingPropertyGroup("A/B")]`（**顺序：类型标记 → 分组标记 → 属性声明**）。
2. ⚠️ **整数项必须给 min/max**（`[SettingPropertyInteger(名, min, max, …)]`）。
3. ⚠️ **写 `HintText` 只写一行中文**，不写 Markdown。
4. ⚠️ **同轮更新本篇 §7 对应分组表**（否则表就不全了）。
5. ⚠️ 若这是"某功能的新开关"，还要更新该功能篇 §7 与 `_功能索引.md`。

**想改某个 MCM 项的默认值**：
1. **先读 §2.2**：改默认值对**老玩家无效**。
2. 如果只是"新玩家初值"变了 ⇒ 改 `= X` 就行。
3. 如果想**让老玩家也拿到新值** ⇒ **必须换属性名**，并且：
   - ⚠️ **必须维护者明确授权**（会重置玩家配置）；
   - ⚠️ 同轮更新本篇 §7 + 两份更新日志的「未发布修正」段（"以前怎样→现在怎样"）。

**想删一个 MCM 项**：
1. 删属性与两个标记即可；**不需要写迁移代码**（残留键 MCM 自动清）。
2. ⚠️ 同轮更新本篇 §7（把行删掉），否则表与实际不符。

**想加一个按钮**：
1. 加 `[SettingPropertyButton("显示名", …)]` + `public Action Xxx { get; set; }`；
2. ⚠️ **必须在构造函数（`:21-150`）里绑定 delegate** —— 不绑就是个点了没反应的按钮；
3. 结果反馈一律用 `InformationManager.DisplayMessage`，**绝不自建 UI 控件**。
