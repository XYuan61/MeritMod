# 内部资料 · 侍从部队自建 AI（`SquirePartyAi`）

> **这一篇干什么用**：动手改侍从部队的"自己怎么走路 / 打不打 / 跑不跑"之前先读它——看懂原生决策循环被我们整支接管到了哪一步。
> 阶段：**已接入**（2026-10-25 首次真接管；链尾 = 照抄来的原生逻辑）
> 上位：`..\内部资料\侍从部队AI收编与指令合流_归纳.md` §B；横向位置 ⇒ 同目录 `_功能树.md` §3.9.2 ④。
> ⚠️ **改本功能代码 ⇒ 同轮更新本篇 §6 / §9 / §10**。

| 项 | 值 |
|---|---|
| 归属 mod | `MeritMod`（侍从带队 · 独立部队 AI） |
| 状态 | **已接入**（2026-10-25 首次真接管）；出问题关 `SquireSystemOn` 即回到原生 AI |
| **最后核对的 dll 版本** | 不随版本（照抄原生决策循环；本篇按 2026-10-25 源码状态写） |
| 相关源码 | 按执行顺序见 §3：`Source\SquirePartyAi.cs`（自建 AI 本体）、`Source\SquirePartyBrain.cs` 的 `DirectIndependentParty`（链头）、`Source\SquireFollowPatches.cs`（入口） |
| 骨架 | 风格 A（文件头表格 + `## 1.`～`## 12.`），对齐 `..\..\内部资料\_索引.md` §三 |

---

## 1. 问题定义

侍从部队现在被**三条路径同时干预**：

| # | 路径 | 频率 | 干什么 |
|---|---|---|---|
| ① | `SquireFollowBehavior.ApplyModeOrder` | 每小时 | 按 mode 下一次初始指令 |
| ② | `SquireFollowPatches` 的 `GetBehaviors` **Prefix** | 每帧 | 按 **mode 白名单**决定"接管 or 放行原生" |
| ③ | `MeritMobilePartyAIModel.GetBestInitiativeBehavior` | 每帧 | 改 `out` 参数（领地清剿 / 强锁定追击） |

病灶不是「哪个 mode 没写好」，而是 **②「按 mode 分白名单」这个做法本身**：白名单漏一个 mode，该模式就**静默走原生**，而且没有任何日志会告诉你漏了（`Recruit`、`Returning` 历史上都漏过，代码注释里记着）。

**解法方向**：让侍从部队**整支退出原生 `MobilePartyAi.Tick`**，由本类接管；抄来的原生逻辑做**链尾兜底**（保住进村 / 跟随 / 围城 / 逃跑 / 守城这些通用能力），链头插我们自己的优先级顺序 ⇒ 白名单这个概念消失。

---

## 2. 实现全景（照抄进度）

```
MobilePartyAi.Tick(dt)                       原生 :311
  └─ 节流（_nextAiCheckTime + 处境倍率）
       └─ TickInternal()                     原生 :427
            ├─ 闸：战斗中 / 不活跃 / 军团附属
            └─ GetBehaviors()                原生 :477  ← **唯一决策出口**
                 ├─ ① MobilePartyAIModel.GetBestInitiativeBehavior（原生评分）
                 ├─ ② switch(AiBehavior) → 各分支
                 └─ ③ 统一算 behaviorObject

本类 SquirePartyAi：
  Tick            ✅ 已抄（含全部处境倍率）
  TickInternal    ✅ 已抄（三闸齐全；落地那一步留空，见 §6-③）
  GetBehaviors    ✅ 已抄（含主动性建议与 behaviorObject 计算）
    ⭐ **链头（Ours）已接**：进来先问 `SquirePartyBrain.DirectIndependentParty` ——
       它出 directive ⇒ 用它并标 `Ours`；返回 null ⇒ 落到下面的链尾原生逻辑。
   ├─ GetInSettlementBehavior        ✅（12 行）
   ├─ GetFollowBehavior              ✅（43 行）
   ├─ GetBesiegeBehavior             ✅（26 行）
   ├─ GetFleeBehavior + CalculateFleePosition + 三个辅助   ✅（≈380 行，全类最难）
   ├─ GetLandPatrolBehavior / GetNavalPatrolBehavior      ✅（≈90 行）
   ├─ GetDefendSettlementBehavior + GetNearbyPartyData…   ✅（≈290 行）
   ├─ GetGoAroundPartyBehavior + GetDefendingPosition     ✅（≈70 行）
   └─ GetBestMoveToNearestLandBehavior                    ✅（16 行）

  ⇒ **2026-10-25 收尾：原生 `MobilePartyAi` 的决策循环已全部抄完，一个分支不剩。**
```

---

## 3. 代码文件与职责（按执行先后顺序）

执行顺序：**每帧原生 `Tick` → 我们的 Prefix 拦下侍从 → 链头（我们自己的优先级）→ 链尾（照抄的原生分支）**。

| 顺序 | 文件 | 这一段负责什么 | 关键成员 |
|---|---|---|---|
| ① 入口 | `Source\SquireFollowPatches.cs` | 原生的每帧决策入口 `GetBehaviors` 被 Prefix 拦下；**尾路**把侍从交给本类 | `SquireFollowAiPatch.Prefix`（尾路：侍从 ⇒ `SquirePartyAi.TryDecide` + `return false`） |
| ② 链头 | `Source\SquirePartyBrain.cs` | 我们自己的优先级：早退闸 / 全局前置 / 情报 / 按 mode 分派；出 directive 就用，返回 null 才落到链尾 | `DirectIndependentParty` / `TryEarlyExit` / `TryGlobalPreamble` / `TryBuildIntelligence` / `DispatchByMode` |
| ③ 决策本体 | `Source\SquirePartyAi.cs` | 节流 → 三闸 → 决策（链头优先，链尾原生）→ 输出三元组 | `Tick` / `TickInternal` / `GetBehaviors` / 各 `Get*Behavior` |
| ③ 状态 | 同上 | 原生私有字段的替身，按 `StringId` 存（不随档） | `AiState` / `GetState` / `Reset` / `Clear` |
| ④ 落地 | **原生** | 决策出来的三元组由原生 `TickInternal` 里的 `SetAiBehavior` 落地 | ⛔ 本类不落地（见 §6-③） |

### 3.1 `Source\SquirePartyAi.cs` 的成员

| 成员 | 说明 |
|---|---|
| `AiState` | 原生私有字段的替身：`NextAiCheckTime` / `DefaultBehaviorNeedsUpdate` / `IsAlerted` / `Fleeing` |
| `GetState(party)` / `Reset(party)` / `Clear()` | 按 `StringId` 存的运行时状态（**不随档**，见 §11-2） |
| `Tick(party, dt)` | 节流 + 触发决策 |
| `TickInternal(party, st)` | 三闸 + 一次 `GetBehaviors` |
| `GetBehaviors(...)` | 决策总入口，输出 `(AiBehavior, IInteractablePoint, CampaignVec2)` 三元组 |
| `Get*Behavior` | 各分支（已抄的多个 + 历史桩） |

### 3.2 与既有代码的关系（**第一阶段零关系，现已接入**）

- 第一阶段：本类**没有接进任何地方**（`MeritMobilePartyAIModel`、`SquireFollowPatches` 都还没引用它）⇒ 与"没写"完全等价，只是先把手艺存下来。
- **现在**：`SquireFollowPatches` 的尾路已改为「侍从 ⇒ `SquirePartyAi.TryDecide` 出决策 + `return false`」（见 §12 第 2 条）。

---

## 4. 依赖的原生 API（照抄时的取舍）

### 4.1 能直接读的 public 成员（照抄时优先用）

| 原生 | 用途 | 证据 |
|---|---|---|
| `MobileParty.Ai.AiBehaviorInteractable` | 行为对象（**public get/set**） | `[源码/反编译]` 原生属性 |
| `MobileParty.Ai.DoNotMakeNewDecisions` | 自主决策锁 | `[源码/反编译]` 原生属性 |
| `MobileParty.Ai.IsDisabled` | AI 是否被禁用 | `[源码/反编译]` 原生属性 |
| `MobileParty.Ai.AttackInitiative` / `.AvoidInitiative` | 主动性（**过期判断在属性内部**，不用自己存时刻） | `[源码/反编译]` 原生属性实现 |
| `MobileParty.AiBehaviorTarget` | 当前行为目标点（public，转发 `Ai.BehaviorTarget`） | `[源码/反编译]` 原生属性 |
| `MobileParty.Speed` | 替代原生私有字段 `_lastCalculatedSpeed` | `[源码/反编译]` 原生属性 |
| `MobileParty.ShortTermBehavior` | 短期行为（public get，set 是 internal） | `[源码/反编译]` 原生属性 |
| `MobilePartyAi.FleeingData` | **public 嵌套类**，可 `new` ⇒ 逃跑状态能自己存 | `[源码/反编译]` 原生嵌套类 |

### 4.2 够不着、必须绕开的

| 原生 | 可见性 | 我们的处理 | 证据 |
|---|---|---|---|
| `MobilePartyAi.SetShortTermBehavior(...)` | **internal** | ⛔ 不调；决策只输出三元组，落地交给调用方（见 §6-③） | `[源码/反编译]` 原生签名 |
| `MobilePartyAi.SetAiBehavior(...)` | private | 同上 | `[源码/反编译]` 原生签名 |
| `_fleeingData` / `_nextAiCheckTime` / `DefaultBehaviorNeedsUpdate` | private / internal | 用 `AiState` 自己存 | `[源码/反编译]` 原生字段 |
| `_lastCalculatedSpeed` | private | 用 `party.Speed`（`[抄改]` 已标注） | `[源码/反编译]` 原生字段 |

⛔ **不用反射硬改私有字段**：跨版本字段名会变，出错时是一串看不懂的异常；能公开读的都用公开读法。

---

## 5. 数据流

```
Campaign.PartiesThink(dt)
  → party.Ai.Tick(dt)                        原生
       → 我们的 Prefix（SquireFollowAiPatch）
            → 不是侍从 ⇒ 放行原生（return true）
            → 是侍从  ⇒ SquirePartyAi.TryDecide ⇒ 三元组 + return false
  → TickInternal（节流 + 三闸：战斗中 / 不活跃 / 军团附属）
       → GetBehaviors
            → ① 链头 SquirePartyBrain.DirectIndependentParty
                 出 directive ⇒ 标 Ours
                 返回 null   ⇒ ② 链尾照抄的原生分支（Ported）
       → 三元组 (behavior, object, point)
  → 原生 TickInternal 的 SetAiBehavior(...) 落地（不是我们做）
```

---

## 6. 关键设计决策

1. **抄来的方法体尽量一字不改**；改过的每一处都在注释里标 `[抄改]` 并写理由 ⇒ 否则将来没人分得清"这是原生的"还是"我们改的"，回归时无从对比。（`[源码/反编译]` 12 处 `[抄改]` 全部在代码里带注释，清单见 §11-3）
2. **状态自己存，但只存真正需要的**：原生的 `AttackInitiative` / `AvoidInitiative` 有 public 属性，自己再存一份就是**两份真源** ⇒ 不存（代码里有注释说明为什么不存）。（`[源码/反编译]` 原生属性内部已做过期判断）
3. **决策与落地分离**：原生的 `GetBehaviors` 在决策过程中会顺手 `SetShortTermBehavior`（`EngageParty` / `Patrol` / 围城那几处）。那方法是 **internal**，我们够不着，而且"边决策边落地"本身就该拆开 ⇒ 本类**只输出三元组**，落地由调用方统一做。（`[源码/反编译]` `SetShortTermBehavior` 可见性 + 原生调用点）
4. **未抄的分支返回 `false` 而不是抛异常**：调用处 `if (!Try...) { 保持原样 }`。第一阶段不会被调用，所以返回值无影响。
5. ⭐ **决策所有权 = 我们的**（`AiDecisionSource`）：抄来的整份代码**就是我们的代码**，原生那份实现我们根本不调用了（`GetBehaviors` 已被 patch 拦下）⇒ 责任在我们身上。枚举只用来让「改动风险」可见 —— `Ours`（我们发明，随便改）vs `Ported`（照抄的原生基线，可改但等于偏离原生）。⛔ 别把这个枚举当成「Ported 就不许动」的借口。日志形如 `[自建AI] 已接管决策：<队名>｜<行为>｜来源 原生基线｜…`。（`[实测]` 日志格式见 §9）
6. **军团附属闸必须保留**（`TickInternal` 里）：军团长带的人不自己决策，否则军团里每支队都会跟军团长抢方向。（`[源码/反编译]` 原生 `TickInternal` 的军团闸）

---

## 7. 调参口全表

**本类不引入任何可调项**；它用的 `AiCheckInterval` 等一律读原生模型。

⭐ **同一功能面的唯一 MCM 项**（不属本类，但直接影响侍从部队的移动归属）：

| 项 | 值 |
|---|---|
| 键 | `SquireArmyJoinMode`（MCM →「侍从带队功能」→「侍从部队加入军团」，下拉框） |
| 默认 | **玩家可以拉** |
| 分档 | 0 不加入 / 1 玩家可以拉 / 2 全部领主可以拉 |
| 读取口 | `MeritModSettings.SquireArmyJoinModeIndex` |
| 实现 | `SquireFollowPatches.SquireArmyJoinBlockPatch`（挂 `MobileParty.Army` setter） |

⚠️ 放行 ≠ 一定能拉：原生还有自己的门槛（见 §8）。

---

## 8. 兼容性与边界

- ⭐ **军团硬状态**：只要 `mp.Army != null`，侍从**任何模式**（跟随 / 巡逻 / 驻守 / 劫掠 / 募兵 / 撤退）都不再自我指挥。`SquirePartyBrain.EnsureArmyMove` 只做一件事 —— 未合并时 `SetMoveEscortParty(军团长)` 主动靠拢（让原生 `Army.Tick` 的 `ShortTermTargetParty == LeaderParty` 合并判据成立）；已合并后什么都不做。检查点：`ApplyModeOrder` / `DirectIndependentParty` / `RefreshAll` / `MaintainRaidParties` / `ForceSideRetreatIfMauled` / `SquireFollowAiPatch`。
  军团解散（原生 `ArmyDispersed`，成员清空前派发）⇒ 军团内侍从**不改 `PartyMode`**（入军期间它一直保持入军前的值）+ `SetMoveModeHold`，把移动交还原模式驱动 ⇒ 解散后回到入军前的状态。真正并入（`AttachedTo != null`）时打一行 `[侍从军团] 已并入军团：…`（判据与会话实测 ⇒ `..\内部交接记录` §一 已验收行）。
- ⭐ **已放开原生职务限制**：`OnCanBeGovernorOrHavePartyRole` 不再改 `result`（事件注册保留）⇒ 侍从可被指派部队职位 / 总督、可被家族调动（城镇滞留候选）；建队候选（`CanHeroLeadParty`）**仍保留**未带队侍从的屏蔽（属于侍从自己的建队体系）。
- ⭐ **侍从入军团后的移动归属**（接入「玩家可以拉 / 全部领主可以拉」后新增的边界）：入军后由**原生军团**接管移动 —— 原生 `MobilePartyAi.TickInternal` 的军团闸（`party.Army != null && LeaderParty.AttachedParties.Contains(party) ⇒ return`）在调 `GetBehaviors` **之前**就返回，所以本类决策与 `SquireFollowAiPatch` 的跟随分支**都不会被调用**，不存在"侍从跟玩家抢方向"。退团后 `Army == null` ⇒ 原来的流程自动恢复。
- ⚠️ **入军的原生门槛不归我们改**：玩家军团界面拉人要求队伍人数 ≥ 上限的 40%（`DefaultArmyManagementCalculationModel.CheckPartyEligibility`）；AI 军团拉人要求 `PartySizeRatio > AIMobilePartySizeRatioToCallToArmy` + 距离内 + 影响力够（`CanLordCreateArmy`）⇒ 侍从部队人少时**玩家看得到但拉不动**，这是原生规则，不是拦截补丁的问题。
- 🔴 **已接入（首次真接管）**：`SquireFollowAiPatch.Prefix` 的**尾路**现在把**所有侍从部队**都交给本类决策 ⇒ 从这一刻起**有真实行为变化**（虽然链尾是照抄来的原生逻辑，理论上等价，仍有 12 处 `[抄改]` 差异）。
  ⇒ **出问题的退路**：关 `SquireSystemOn` —— `TryDecide` 直接返回 false ⇒ 全部放行原生 AI，等价于没接。
- **换档清理**：`_states` 是静态缓存，接入时必须在换档处调 `Clear()`（工作区规范 §五：静态缓存按 `Campaign.Current` 换档清理）。
- **不适用于**：场景内 `Agent`（那是 `Mission` 侧）、以及非 `MobileParty` 的任何东西。
- ⭐ **已并入的旧逻辑**：`Returning` / `ReturnHome` 的**强制避敌**已停用（`..\_废弃功能\09_返航强制避敌_已停用.cs`），返航改为走 `SquireFollowAiPatch` 的**跟随分支** —— 回程目标就是玩家身边，途中避敌交给本类链尾的原生逻辑。⇒ 也正因为如此，`DirectIndependentParty` 对这两个 mode 直接 `return null`（不再自己算避敌点）。
- ⚠️ **v1.3 与 v1.4 有 API 差异（已用 `#if VERSION_1_3` 处理）**：v1.3 的 `EncounterModel` **还没有海陆之分**（`NeededMaximumNavalDistanceForEncounteringMobileParty` 等四个属性是 v1.4 才拆出来的）⇒ 逃跑距离在老版本用合并后的单一值。⛔ 别把这段 `#if` 当成"可以简化掉的分支"。

---

## 9. 量具与判据（去哪 / 做什么 / 看到什么算对 / 不对怎么查）

| 阶段 | 去哪 | 做什么 | 看到什么算对 | 不对怎么查 |
|---|---|---|---|---|
| 抄写阶段（已完成） | 编译输出 | 六版本 Release 编译 | 0 error / 0 warning；当时没有调用点 ⇒ 行为零变化 | 有 warning ⇒ 先清 warning 再看 |
| **已接入（现在验这个）** | `Modules\MeritMod\logs\MeritMod.log` | 玩一场，让侍从跟随 / 待命 / 巡逻 / 招募各跑一段 | ① 出现 `[自建AI] 已接管决策：…｜累计 N 次` 且 **N 在涨**（= 侍从真的走自建链）；② 侍从部队**不再**出现 `GB-放行原生`（尾路已改）；③ 侍从跟随 / 待命 / 巡逻 / 招募都照旧，**没有原地卡死或来回抖动**；④ 非侍从部队行为完全不变 | N 不涨 ⇒ 尾路没接到 `TryDecide`（看 Prefix 的侍从判据）；出现 `GB-放行原生` ⇒ 尾路还在放行；卡死 / 抖动 ⇒ 先看是否有 `★指令层零目标点★`（§11.5） |
| 抄写正确性 | `..\..\版本参考DLL\反编译源码\v1.4` | 与同名方法逐段比对；`[抄改]` 处逐条复核理由 | 12 处 `[抄改]` 每条都有理由与复核结论（§11-3） | 找不到对应原生方法 ⇒ 版本不对，换 v1.3 / v1.5 快照 |

---

## 10. 版本沿革

- **2026-10-25**：建立。第一阶段 = 抄 `Tick` / `TickInternal` / `GetBehaviors` + 三个分支（进村 / 跟随 / 围城），其余六个分支留桩。**不接、不改行为**。
- **2026-10-25 收尾**：六个分支全部抄完（逃跑 + 三个辅助 / 陆海巡逻 / 守城 + 附近友军统计 / 绕行 + `GetDefendingPosition` / 找最近陆点），**仍不接**。
- **2026-10-25（同日）真机事故**：侍从寻路变直线 ⇒ 修复 + 永久自检（过程与根因见 §11.5）。
- **2026-10-29**：新增 MCM「侍从部队加入军团」三档（`SquireArmyJoinMode`，默认**玩家可以拉**）；`SquireArmyJoinBlockPatch` 从「拦所有」改为按档放行；本类逻辑未动（入军团后由原生军团闸自动让位）。
- **2026-10-29 同日晚**：军团升级为**硬状态** —— 入军后所有模式让位、未合并时主动靠拢、军团解散恢复入军前模式；同时**放开**原生职位 / 总督 / 城镇滞留候选限制（侍从与原生领主一致；建队候选仍保留屏蔽）。

**已否掉的路径**：

- ⛔ 「按 mode 分白名单」的接管方式（漏一个 mode 就静默走原生，且无日志）；
- ⛔ patch `MobilePartyAi.Tick`（改成 patch `GetBehaviors` 尾路，落地仍由原生做，少抄一层节流）；
- ⛔ 在 `TryDecide` 里调 `SetMove*`（同一帧会设两次）。

---

## 11. 已知限制与未决（诚实交底）

1. ✅ **六个分支已全部抄完**（2026-10-25 收尾）。剩下的风险不在"抄没抄"，而在"抄得准不准"：⚠️ **接入前本类零调用点，抄错也不会表现出来** —— 所以接入时必须做 §9 最后一行的逐段比对与行为对照。
2. ⚠️ **`AiState` 不随档**：读档后 `NextAiCheckTime` 等会重置 ⇒ 第一节拍会立刻重算一次，行为无害但日志上会多一次。将来要评估哪些字段必须进存档。
3. 🔴 **接入前必须逐条复核的 `[抄改]`（12 处，全部在代码里带注释）**：

| # | 抄改点 | 原生做法 | 我们的做法 | 复核要点 |
|---|---|---|---|---|
| 1 | `Tick` 的 MainParty 分支 | `_mobileParty == MainParty` 时特判 | 省略 | 侍从永远不是主队 ⇒ 无影响，接入时确认「确实没有任何路径让侍从当主队」 |
| 2 | `IsDisabled` 分支 | `EnableAgainAtHourIsPast()` 自己管时钟 | 只 `return`，让原生解禁逻辑生效 | 接入后"禁用 / 解禁"由原生 `MobilePartyAi` 管，我们不能重复管 |
| 3 | 落地那一步 | 决策完当场 `SetAiBehavior(...)` | **不落地**，只输出三元组 | 第二阶段必须有 `ApplyDirective`，否则接了也不动 |
| 4 | `EngageParty` 的短期行为 | 顺手 `SetShortTermBehavior` | 省略 | 同上，统一落地 |
| 5 | `PatrolAroundPoint` 的短期行为 | 顺手 `SetShortTermBehavior(GoToPoint)` | 省略 | 同上 |
| 6 | `GoToSettlement` 围城港 | 顺手 `SetShortTermBehavior` | 省略 | 同上 |
| 7 | `DoOperation` 分支 | `Debug.FailedAssert` | 留空 | 该行为本 mod 不产生，不影响 |
| 8 | 逃跑距离（v1.3） | 海陆分开取 | `#if VERSION_1_3` 用合并值 | **版本差异，不是简化**；两版都要编译验证 |
| 9 | `_lastCalculatedBaseSpeed` | 私有字段 | public `LastCalculatedBaseSpeed` | 同名公开属性，等价 |
| 10 | `_lastCalculatedSpeed`（`GoAroundParty`） | 私有字段 | public `Speed` | ⚠️ `Speed` **会重新计算**（有开销），且不是"上次算的值"；该分支极少命中 |
| 11 | `_lastCalculatedSpeed`（`GetNearbyPartyToFlee` / `GetBehaviorForNearbySettlementToFlee` / `CalculateFleePosition` 比较） | 私有字段 | public `Speed` | ⚠️ 同上 —— **这是最需要复核的一条**：速度比较的语义可能从"上次算的"变成"现在算的" |
| 12 | `Campaign.SettlementLocator` | internal 属性 | `Settlement.StartFindingLocatablesAroundPosition` / `FindNextLocatable` | 内部走同一个 `LocatorGrid`，等价 |

⚠️ 其中 **#3~#6（落地交给调用方）与 #10~#11（速度来源）是接入时最可能出行为差异的两组**。

4. ⚠️ **`SquireFollowPatches` 现有 10 个补丁类不能一起删**：速度接管、军团拦截等仍需保留，只退役"决策接管"那一块（`get_Behaviors` Prefix 里的白名单分支）。
5. ⚠️ **「全部领主可以拉」的实际命中面受原生门槛限制**：AI 军团候选池 = 同 `MapFaction` 的 `WarPartyComponents`（玩家入国后侍从才在池里），且要过 `PartySizeRatio` / 距离 / 影响力三道门槛 ⇒ 玩家**未入国**时 AI 领主通常拉不到；入国后也可能因为侍从队人少而不拉。第一版**只放行**，不做候选注入。
6. ⚠️ **放开职务限制后的行为变化**：侍从现在和普通家族成员一样进入「部队职位 / 总督 / 城镇滞留」候选，可能被原生 AI 或玩家指派。没有额外的带队判断（带队列长也一样进候选）；若之后要收紧：判据只改 `OnCanBeGovernorOrHavePartyRole` 一处，同时保证**已担任部队职位的人仍在候选里**（对现任者放行，或收紧前先撤掉其职位），否则原生家族界面会在 `ClanRoleItemVM.Refresh` 里 NRE —— v0.6.2 有过真机实例（军需官同伴转侍从后打开家族界面即崩），机制与崩溃指纹 ⇒ `..\内部经验记录` §十四 ⑬。

### 11.5 🔴 真机事故 · 侍从寻路变直线（2026-10-25，已修）

**现象**（维护者报）：侍从寻路直接走直线。

**日志给的证据**（这一段就是全部根因，不用再猜）：

```
[自建AI] 已接管决策：帝国步兵队长 瓦叙罗普斯的部队｜GoToSettlement｜来源 我们｜目标点 0.0,0.0｜累计 1 次
```

**根因（两层）**：

1. 指令层返回 `new AiDirective(AiBehavior.GoToSettlement, 城.Party, CampaignVec2.Zero)` —— **第三个参数一直是 `Zero`**；
2. 原生 `MobilePartyAi.UpdateBehavior()` 对 `GoToSettlement`（且 `AiBehaviorPartyBase` 有效）走的是 `_mobileParty.SetNavigationModePoint(BehaviorTarget)` —— **按"点"走，不是按"目标据点"走**。⇒ `BehaviorTarget = (0,0)` ⇒ 部队朝**地图原点**直线走。

⚠️ 这不是"寻路算法退化了"，是「目标点本来就是 (0,0)」。`EngageParty` 不受影响（它走 switch 读 `AiBehaviorPartyBase`，不用点）。

**修法（两道）**：

- 指令层 5 处 `GoToSettlement` 全部改传 `SettlementApproachPoint(mp, s)`（**海上走港口、陆上走城门**）；
- 链头加双保险：`Point` 为 `Zero` 时**不覆盖** `bestTargetPoint`，保留原生初值 `party.TargetPosition`。

**永久自检**（防复发）：链头遇到「`GoToSettlement` 但 `Point` 为零」时打 `★指令层零目标点★`（永久级、双写 rgl）—— 下次同类问题**一眼可见**，不必再靠翻日志找 `0.0,0.0`。

**教训（写给以后的我）**：

> 日志里**把目标点一起打出来**这个决定救了这次排查 —— 一行 `目标点 0.0,0.0` 就把范围从"寻路系统"缩到"一个参数"。
> ⇒ 凡是"给了方向 / 坐标"的决策日志，**必须把坐标打出来**，否则只能看到"它不想动"，看不到"它想去哪"。

---

## 12. 扩展指南（第二阶段怎么接）

1. ~~先补桩~~ ✅ **已完成**（六个分支全部抄完）。
2. ~~接入口~~ ✅ **已接入（改在 `GetBehaviors` 的尾路，不是 `Tick`）**：现有 `SquireFollowAiPatch.Prefix` 的尾路（原来 `return true` 放行原生）现在改成「侍从 ⇒ `SquirePartyAi.TryDecide` 出决策 + `return false`」。⭐ **为什么比 patch `Tick` 更好**：`GetBehaviors` 只输出三元组，落地由原生 `TickInternal` 里的 `SetAiBehavior` 完成 —— 那一步天然还在，**我们根本不需要自己落地**；而且 `Tick` 的节流与三闸（战斗中 / 不活跃 / 军团附属）继续由原生管，少抄一层。⇒ 于是第 3 步「加落地」**取消**（见下）。
3. ~~加落地~~ ✅ **不需要**：见上（原生替我们落地）。⛔ 但**别在 `TryDecide` 里再调 `SetMoveXxx(...)`** —— 同一帧会设两次。
4. ~~插优先级顺序~~ ✅ **已接（链头）**：`GetBehaviors` 一进来先问 `DirectIndependentParty`，出 directive 就用并标 `AiDecisionSource.Ours`，返回 null 才落到链尾原生（`Ported`）。✅ **四层已拆**（同日）：`DirectIndependentParty` 现在只是一个编排外壳 —— `TryEarlyExit`（早退闸）/ `TryGlobalPreamble`（全局前置）/ `TryBuildIntelligence`（情报）/ `DispatchByMode`（分派）。拆的是结构不是行为（11 个出口 → 11 个 `return true`、16 条日志一句不少，已自动对账）。
5. **退役旧路径**：删掉 `SquireFollowPatches` 的白名单分支、`MeritMobilePartyAIModel.GetBestInitiativeBehavior` 的 out 改写；同轮更新 `_功能树.md` §3.9.2 ②④ 与本篇 §2。

**改完必须做的三件事**：

1. 更新本篇 §6 / §9 / §10 与 `_功能树.md` §3.9.2；
2. 六版本编译（注意 `#if VERSION_1_3` 分支）+ 部署副本核 MD5；
3. 更新 `..\内部交接记录`（⚠️ 游戏内验收永远由维护者做）。
