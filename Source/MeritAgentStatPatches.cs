using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【光环属性的唯一写入口】Postfix 原生 `Agent.UpdateAgentStats()`。
    ///
    /// ⚠️⚠️ **为什么挂在这里，而不是挂 `SandboxAgentStatCalculateModel.UpdateAgentStats`**（反编译实证）：
    /// · 属性是**整体重算**的：`Agent.UpdateAgentProperties()` → `AgentDrivenProperties.UpdateDrivenProperties(this)`
    ///   → `MissionGameModels.Current.AgentStatCalculateModel.UpdateAgentStats(...)`（战役实现是 `SandboxAgentStatCalculateModel`，
    ///   它最后一句是 `属性 = bonuses.ResultNumber`，把我们的写入整个盖掉）→ 再把数组推给 native。
    /// · 而"哪个模型在跑"**可能被别的 mod 换掉**（本项目也换过一堆模型）⇒ 挂具体模型类会失效。
    ///   `Agent.UpdateAgentStats()` 是**模型无关**的统一入口（`[MBCallback]`，native 侧重算也走它，
    ///   v1.3.15 / v1.4.x 都存在同名同签名方法）。
    /// · Postfix 跑在"重算 + 推送 native"之后 ⇒ 我们改完必须自己再 `UpdateCustomDrivenProperties()` 推一次。
    ///
    /// 【挂载时机（本项目铁律）】**绝不在模块加载期 patch 引擎热方法** —— 由 `MeritCombatRoleAuraBehavior`
    ///   在 `OnBehaviorInitialize` 挂、`OnRemoveBehavior`/`OnEndMissionInternal` 精确卸（`Detach` 幂等）。
    ///   ⚠️ Patch 一律写**命名参数 `postfix:`**（历史上参数位置写错 ⇒ Postfix 被挂成 Prefix ⇒ 功能整条失效且零报错）。
    ///
    /// 【双加载防重】ModuleLoader 可能把本 dll 加载两份 ⇒ 两个程序集各挂一次 ⇒ **加成会被叠加两遍**。
    ///   这里在挂之前查一次 Harmony 已有补丁：只要已经有一个**同名类型**（跨程序集用全名比对）的 Postfix，就跳过。
    /// </summary>
    public static class MeritAgentStatPatches
    {
        private static MethodInfo _target;
        private static bool _attached;
        private static bool _applying;   // 防重入（我们自己的写入触发不了重算，留个保险）

        /// <summary>挂补丁（幂等；找不到目标方法时只打日志、绝不抛）</summary>
        public static void Attach()
        {
            try
            {
                if (_attached) return;

                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony == null)
                {
                    MeritModSubModule.LogError("[职位] Harmony 实例为空，光环属性补丁未挂载", new Exception("HarmonyInstance == null"));
                    return;
                }

                MethodInfo target = AccessTools.Method(typeof(Agent), "UpdateAgentStats", new Type[0]);
                if (target == null)
                {
                    MeritModSubModule.LogError("[职位] 找不到 Agent.UpdateAgentStats，光环属性补丁未挂载", new Exception("target == null"));
                    return;
                }

                // 双加载防重：已经有一个"同名类型的 Postfix"（可能是另一个程序集实例挂的）⇒ 不重复挂
                Patches info = Harmony.GetPatchInfo(target);
                if (info != null && info.Postfixes != null)
                {
                    foreach (Patch patch in info.Postfixes)
                    {
                        if (patch.PatchMethod != null && patch.PatchMethod.DeclaringType != null
                            && patch.PatchMethod.DeclaringType.FullName == typeof(MeritAgentStatPatches).FullName)
                        {
                            _target = target;
                            _attached = true;
                            MeritModSubModule.LogInfo("[职位] 光环属性补丁已存在（同类型），跳过重复挂载");
                            return;
                        }
                    }
                }

                HarmonyMethod postfix = new HarmonyMethod(typeof(MeritAgentStatPatches).GetMethod(nameof(Postfix)));
                harmony.Patch(target, postfix: postfix);   // ⚠️ 必须命名参数

                _target = target;
                _attached = true;
                MeritModSubModule.LogInfo("[职位] 光环属性补丁已挂载：Agent.UpdateAgentStats");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 光环属性补丁挂载失败", ex);
            }
        }

        /// <summary>卸补丁（幂等）</summary>
        public static void Detach(string source)
        {
            try
            {
                if (!_attached || _target == null) return;
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony != null)
                {
                    harmony.Unpatch(_target, HarmonyPatchType.Postfix, harmony.Id);
                    MeritModSubModule.LogInfo("[职位] 光环属性补丁已卸载（" + source + "）");
                }
                _attached = false;
                _target = null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 光环属性补丁卸载失败", ex);
            }
        }

        /// <summary>
        /// 属性刚刚被原生算完并推给 native ⇒ 这里按光环表**增量**叠加，再推一次。
        /// ⚠️ 只做增量（`+=` / `*=`），绝不整体覆盖 —— 原生 perk / 队长 / 军旗本来就在写同一批字段。
        /// </summary>
        public static void Postfix(Agent __instance)
        {
            if (_applying || __instance == null) return;
            try
            {
                MeritCombatRoleBuff buff = null;
                bool hasBuff = MeritCombatRoleAuraState.HasAny
                               && MeritCombatRoleAuraState.TryGet(__instance, out buff)
                               && buff != null && !buff.IsEmpty;

                // ⭐ 血量加成要**单独处理"加成被撤掉"**的情形（属性那部分靠重算覆盖，天然幂等；血量是直接写在 Agent 上的）
                if (!hasBuff)
                {
                    if (MeritCombatRoleAuraState.GetAppliedHealth(__instance) != 0f)
                        ApplyHealthBonus(__instance, 0f);   // 光环没了 ⇒ 把血量上限加的那部分撤回去
                    return;
                }

                AgentDrivenProperties props = __instance.AgentDrivenProperties;
                if (props == null) return;                 // 原生会把它置 null（ResetAgentProperties），必须判空

                if (buff.SpeedMult != 1f) props.MaxSpeedMultiplier *= buff.SpeedMult;
                if (buff.MeleeDamageAdd != 0f) props.MeleeWeaponDamageMultiplierBonus += buff.MeleeDamageAdd;
                if (buff.ArmorAdd != 0f)
                {
                    props.ArmorHead += buff.ArmorAdd;
                    props.ArmorTorso += buff.ArmorAdd;
                    props.ArmorLegs += buff.ArmorAdd;
                    props.ArmorArms += buff.ArmorAdd;
                }
                if (buff.AccuracyMult != 1f) props.WeaponInaccuracy *= buff.AccuracyMult;
                if (buff.ReloadMult != 1f) props.ReloadSpeed *= buff.ReloadMult;
                if (buff.MountSpeedMult != 1f)
                {
                    // ⭐ 掠袭者：**马速**与**起步加速**（骑乘时速度由马决定 ⇒ 写 `MountSpeed` 才是真加速；
                    //   `MountSpeed` 是绝对值（由 stat 模型按马的速度算出）⇒ 乘 1.05 即"马速 +5%"）。
                    //   ⚠️ 步战单位这两个字段无效/为 0，写入无害；每次重算原生会覆盖 ⇒ 我们的 Postfix 重新乘（幂等）。
                    props.MountSpeed *= buff.MountSpeedMult;
                    props.MountDashAccelerationMultiplier *= buff.MountSpeedMult;
                }

                _applying = true;
                __instance.UpdateCustomDrivenProperties();  // 推给 native（Postfix 跑在原生推送之后）
                _applying = false;

                // ⭐【实装校验】 维护者问"属性是不是没生效" ⇒ 给一个**量具**：
                //   只对**玩家本人**打一行，且**值变了才打**（不刷屏），把"写完之后的实际数值"摊开
                //   —— 这样"到底写进去了没有、写了多少"在日志里一眼可查，不用靠感觉。
                if (__instance.IsMainAgent) LogAppliedForPlayer(__instance, props, buff);
                return;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 光环属性叠加异常", ex);
            }
            finally
            {
                _applying = false;   // 兜底（正常路径在上面就已经复位了）
            }
        }

        /// <summary>上一次给玩家打过的"实装校验"内容（值没变就不重复打）</summary>
        private static string _lastAppliedLog;

        /// <summary>
        /// ⭐【实装校验】只对**玩家本人**、且**内容变了**才打一行：把光环写入后的实际数值摊开。
        /// 用途：维护者不用靠"感觉"，日志里直接能看到 `移速 ×1.05 / 护甲 +1 / 近战 ×1.10 / 血量上限 +5` 这些有没有真写进去。
        /// </summary>
        private static void LogAppliedForPlayer(Agent agent, AgentDrivenProperties props, MeritCombatRoleBuff buff)
        {
            try
            {
                if (!MeritDebug.MasterEnabled) return;      // 关着调试日志时一行都不产生（也不拼串）
                string msg = string.Format(
                    "[职位] 光环实装校验（玩家本人）：移速 ×{0:F3}｜近战伤害 ×{1:F2}｜护甲 头/身/腿/臂 = {2:F0}/{3:F0}/{4:F0}/{5:F0}｜散布 ×{6:F3}｜装填 ×{7:F3}｜血量上限 {8:F0}（光环补血上限 +{9:F0}）",
                    props.MaxSpeedMultiplier, 1f + props.MeleeWeaponDamageMultiplierBonus,
                    props.ArmorHead, props.ArmorTorso, props.ArmorLegs, props.ArmorArms,
                    props.WeaponInaccuracy, props.ReloadSpeed,
                    agent.HealthLimit, MeritCombatRoleAuraState.GetAppliedHealth(agent));
                if (msg == _lastAppliedLog) return;         // 值没变 ⇒ 不重复
                _lastAppliedLog = msg;
                MeritDebug.Log("职位", msg);
            }
            catch (Exception ex)
            {
                MeritMod_SafeLog(ex);
            }
        }

        private static void MeritMod_SafeLog(Exception ex)
        {
            try { MeritModSubModule.LogError("[职位] 实装校验日志异常", ex); } catch { }
        }

        /// <summary>
        /// 【护佑者】把某单位的**血量上限**调到"基础值 + 加成值"（维护者 ：固定减伤改成"加 5 血量"）。
        ///
        /// ⚠️⚠️ 三条硬事实（反编译实证）：
        /// · 血量**不在** `AgentDrivenProperties` 里（那 98 个字段没有 MaxHealth）⇒ 只能直接写 `Agent`：
        ///   `BaseHealthLimit` / `HealthLimit` / `Health` 三个都是 **public get/set**（`Agent.cs:885/889/1477`）。
        /// · **只补差值**（`want − applied`），绝不能每次重算都 `+=` —— `UpdateAgentStats` 会被反复调用，
        ///   无脑累加等于**无限治疗**，那就又变回无敌了（本轮刚把减伤改成加血就是为了不无敌）。
        /// · **撤销时只夹上限、绝不扣当前血量**：涨的时候把"新增的那部分"补进当前血量（否则新出生的兵会差一截），
        ///   撤的时候只把当前血量夹到新上限以下，**不主动扣血**（撤加成不该把人撤死）。
        /// </summary>
        private static void ApplyHealthBonus(Agent agent, float want)
        {
            try
            {
                if (agent == null || !agent.IsActive()) return;

                float applied = MeritCombatRoleAuraState.GetAppliedHealth(agent);
                float delta = want - applied;
                if (delta == 0f) return;

                agent.BaseHealthLimit += delta;
                agent.HealthLimit += delta;
                if (delta > 0f)
                {
                    agent.Health += delta;                       // 涨：把新增的补给当前血量
                }
                else if (agent.Health > agent.HealthLimit)
                {
                    agent.Health = agent.HealthLimit;            // 撤：只夹上限，不主动扣血
                }

                MeritCombatRoleAuraState.SetAppliedHealth(agent, want);
                MeritDebug.Log("职位", string.Format(
                    "[职位] 血量上限调整：{0:+0.#;-0.#;0} 点 ⇒ 上限 {1:F0}、当前 {2:F0}（护佑者，累计加成 {3:F0}）",
                    delta, agent.HealthLimit, agent.Health, want));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 血量加成异常", ex);
            }
        }
    }
}
