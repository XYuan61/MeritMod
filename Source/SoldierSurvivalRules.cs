using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【士兵生死修正 · 受伤与命硬】
    ///
    /// ── 维护者  定的口径（两次口述合起来）──
    ///   「不要做成会退役；先设计为**记录受伤次数**，**受伤越多越容易死**，就像现在一样就足够了。」
    ///   「这是**士兵**的机制，不是只属于老兵，**所有士兵纳入这一套系统**。」
    ///   ⇒ 所以本类**不再有"够格老兵"这道门槛**：我方每一个已绑定的普通士兵都纳入。
    ///   ⚠️⚠️ ** 补记（维护者当场质问）**：上面这句 10-21 就写下了，但 `ProtectFor` 里那道
    ///   `IsVeteran || TitleKindId` 的闸**忘了删** ⇒ 条款写"全员"、实现对非老兵返回 0 保护，
    ///   再叠"没有修正就不插手"⇒ **全员 `插手 = 0`**（pid=708 实测：我方 14 次判死、插手 0 次）。
    ///   本日已删除该闸，代码与维护者的口径**重新一致**。
    ///   ⛔ **不做退役出口**（原 P3 作废）：没有"旧伤够了送荣军院"这条路。
    ///
    /// ── 落在哪（唯一正规入口，实机已验证）──
    ///   `Mission.GetAgentState(affector, agent, damageType, weaponFlags)`（反编译 `Mission.cs:5011-5051`）
    ///   遍历 `MissionBehaviors`、**第一个实现 `IAgentStateDecider` 的行为接管**；返回 `None` 才落回原生掷骰。
    ///   实机日志 `★探针到达★ …（首例：looter，原生真死概率 0.893）` + `★探针统计★ … 被调用 12 次` 已证这条链在单人战斗里会跑。
    ///   ⚠️ `AgentDecideKilledOrUnconsciousModel` **不能**用：它的签名只拿 `CharacterObject`，**拿不到 Agent** ⇒ 做不到"按人"。
    ///
    /// ── 公式（三项乘法，常量都在本类里；本轮仍**零 MCM**）──
    /// <code>
    ///   p0 = 原生真死概率（= 1 − PartyHealingModel.GetSurvivalChance，**医术/外科**就在这一项里）
    ///   p1 = p0 × (1 − 命硬保护)        命硬保护 = min(0.90, 战功 ÷ 10000 × 0.5)   ← **全员**，战功 > 0 就有
    ///   p2 = p1 × (1 + 受伤惩罚)        受伤惩罚 = min(1.00, 0.10 × 受伤次数)      ← **全员**
    ///   最终 = clamp(p2, 0, 1)
    /// </code>
    ///   · **受伤越多越容易死**：受伤 0→0%；1 次 +10%；5 次 +50%；10 次触顶 **+100%**（真死概率最多翻倍）。
    ///   · **命硬**：战功越高越难死（462 ≈ 2.3%｜1000 = 5%｜5000 = 25%｜10000 = 50%｜≥18000 触顶 90%），**永不满血**。
    ///     ⚠️ 中点  由 20000 压到 **10000**（维护者选 B），因为放开到全员后 1% 量级根本看不出来。
    ///       数值仍属"早期温和、中后期明显"，想再动请**先问维护者**（曲线是平衡参数）。
    ///   · 两者相乘 ⇒ 打得多的兵更能扛，但**伤多了照样会把优势抵消掉**（这正是维护者要的"难死但会死"）。
    ///
    /// ── ⚠️ 医术（维护者  专门问过）──
    ///   ① **直接吃得到，但是乘法继承**：`p0` 来自原生 `PartyHealingModel.GetSurvivalChance`，
    ///      那一项的大头就是**随军外科医生（Medicine）技能**（反编译 `DefaultPartyHealingModel.AddSurgeonSurvivalBonus`：
    ///      玩家参战时全额、AI 半额/四分之一）。我们没有替换那个模型、只是**在它的结果上乘系数**
    ///      ⇒ 医术高 ⇒ `p0` 小 ⇒ 我们这层修正也跟着小。**没有重复计算（double dip）**。
    ///   ② **`usedSurgery` 必须置 `true`**（本轮修正）：Sandbox 模型里 `useSurgeryProbability` **恒为 1f**，
    ///      原生 `Unconscious` 分支 `randomFloat > 1f − 1f` ⇒ 几乎必然置真 ⇒ `BattleSurgeonLogic` 靠它发**医术经验**。
    ///      我们接管判定后如果还报 `false`，玩家就会**白丢那份医术经验**（以前是 `false`）。同队误伤那条由引擎自己归零。
    ///
    /// ── 三条纪律 ──
    ///   ① **只碰我方、已绑定、非英雄的士兵**；其余（敌人 / 英雄 / 没认出来的）一律由调用方 `return AgentState.None` 交还原生；
    ///   ② **没有任何修正项就不插手**（受伤 0 **且** 战功 0 ⇒ 返回 false）⇒ 一个战功为 0 的纯新兵完全走原生，随机流也不动；
    ///      ⚠️  修：以前这里写"受伤 0 且保护 0"，而"保护 0"被 `ProtectFor` 的老兵闸**暗中塞给了全体非老兵**
    ///      ⇒ 全员都被挡在外面。现在只有**战功真的为 0** 才不插手。
    ///   ③ **命硬看战功本身**（连续曲线，**全员**）—— ⛔ 不再用 `IsVeteran`（战功 ≥1000）当门槛，
    ///      也不再要求持战斗职位；那两个是面板"绿点/金点"的显示口径，与生死判定无关。
    /// </summary>
    internal static class SoldierSurvivalRules
    {
        /// <summary>命硬曲线中点：战功到它 ⇒ 50% 保护（再高按比例涨，触顶 90%）
        /// ⚠️  维护者选 B：**20000 → 10000**。理由：原值是按"只有老兵吃"定的，
        ///   放开到全员后主队（战功 288~462）只有 0.7%~1.2% 保护 ⇒ 机制在跑但肉眼看不出来。
        ///   压到 10000 后：462 ≈ 2.3%｜1000 = 5%｜5000 = 25%｜10000 = 50%｜18000 触顶 90%。</summary>
        internal const float MeritMidpoint = 10000f;

        /// <summary>命硬上限（**永不 100%**）</summary>
        internal const float MaxProtect = 0.90f;

        /// <summary>每受一次伤，真死概率加成的比例（0.10 = +10%）</summary>
        internal const float WoundPenaltyPerWound = 0.10f;

        /// <summary>受伤惩罚上限（1.00 = 真死概率最多翻倍；防止越打越必死）</summary>
        internal const float MaxWoundPenalty = 1.00f;

        /// <summary>
        /// 命硬保护率（0~0.90）。**全员**：只看战功，**没有老兵门槛**。
        /// ⚠️⚠️  **修一处自相矛盾的代码**（维护者当场质问："这个机制不是老兵独有是全体士兵？为什么没有改过来"）：
        ///   10-21 批·七 的注释与更新日志都写着「判定门槛从'够格老兵'放开到我方每一个已绑定的普通兵」，
        ///   但 `ProtectFor` 内部**还留着** `eligible = IsVeteran || TitleKindId 非空` 这道闸 ⇒
        ///   **非老兵的 `prot` 恒为 0** ⇒ 再叠上 `TryDecide` 的"没有修正项就不插手" ⇒ 全员 `插手 = 0`、
        ///   命硬只剩老兵吃得到。实测代价：pid=708 我方 14 次判死、`插手 0 次`（主队最高战功 462，全员非老兵）。
        ///   ⇒ 现在**彻底删掉这道闸**：战功 > 0 就有保护，曲线连续，人人有份、越打越硬。
        /// ⚠️ 战功是实时计算属性（`MeritScore` 不落盘）⇒ 读到的永远是最新值。
        /// </summary>
        internal static float ProtectFor(VeteranRecord rec)
        {
            if (rec == null) return 0f;
            try
            {
                int merit = rec.MeritScore;
                if (merit <= 0) return 0f;

                float prot = ((float)merit / MeritMidpoint) * 0.5f;
                if (prot > MaxProtect) prot = MaxProtect;
                return prot > 0f ? prot : 0f;
            }
            catch
            {
                return 0f;   // 算不出来就别改生死（宁可交还原生）
            }
        }

        /// <summary>
        /// 受伤惩罚系数（1.0 = 不惩罚；1.5 = 真死概率 ×1.5）。**所有士兵都有**，看 `WoundCount`。
        /// </summary>
        internal static float WoundPenaltyFor(VeteranRecord rec)
        {
            if (rec == null) return 1f;
            int wounds = rec.WoundCount;
            if (wounds <= 0) return 1f;
            float add = WoundPenaltyPerWound * wounds;
            if (add > MaxWoundPenalty) add = MaxWoundPenalty;
            if (add < 0f) add = 0f;
            return 1f + add;
        }

        /// <summary>
        /// 给一个"倒下的 Agent"判生死。
        /// <para>返回 <c>true</c> ⇒ <paramref name="state"/> 是**我们**的判决，调用方必须原样返回（且 `usedSurgery` 置 true）；</para>
        /// <para>返回 <c>false</c> ⇒ 不归我们管（没有修正项 / 不是我方 / 英雄 / 没绑定），调用方 `return AgentState.None`。</para>
        /// </summary>
        /// <param name="savedByArmor">true = 这一下**本来是死**、被命硬救了下来（可用于日志/旧伤记录）</param>
        /// <param name="woundPenalty">受伤惩罚系数（1.0 = 无）</param>
        internal static bool TryDecide(Agent agent, float deathProbability,
            out AgentState state, out VeteranRecord record, out bool savedByArmor,
            out float protect, out float woundPenalty)
        {
            state = AgentState.None;
            record = null;
            savedByArmor = false;
            protect = 0f;
            woundPenalty = 1f;

            try
            {
                if (agent == null) return false;
                if (agent.IsHero) return false;                 // 英雄走原生 CanDie
                if (deathProbability <= 0f) return false;       // 本来必活 ⇒ 别插手（也不多掷骰）
                if (deathProbability > 1f) deathProbability = 1f;

                VeteranRecord rec;
                if (!MeritVeteranBinder.TryGet(agent, out rec) || rec == null) return false;

                float prot = ProtectFor(rec);
                float penalty = WoundPenaltyFor(rec);
                // ② 纪律：没有修正项就完全交还原生（新手 / 满血 / 战功为零）
                if (prot <= 0f && penalty <= 1f) return false;

                float p = deathProbability;
                if (prot > 0f) p = p * (1f - prot);             // 命硬：先救
                if (penalty > 1f) p = p * penalty;              // 受伤：再把风险加回去
                if (p < 0f) p = 0f;
                if (p > 1f) p = 1f;

                // ⚠️ 与原生**同样**的掷法（`Mission.GetAgentState` 的 None 分支就是 randomFloat < p ⇒ Killed）
                float roll = MBRandom.RandomFloat;
                bool wouldDieNatively = roll < deathProbability;
                bool diesNow = roll < p;

                state = diesNow ? AgentState.Killed : AgentState.Unconscious;
                record = rec;
                protect = prot;
                woundPenalty = penalty;
                savedByArmor = wouldDieNatively && !diesNow;
                return true;
            }
            catch
            {
                state = AgentState.None;
                record = null;
                savedByArmor = false;
                protect = 0f;
                woundPenalty = 1f;
                return false;   // 异常 ⇒ 一律交还原生
            }
        }
    }
}
