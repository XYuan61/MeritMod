using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ComponentInterfaces;

namespace MeritMod.Core
{
    /// <summary>
    /// ⛔ **已停用**：护佑者（原「鼓舞」）已从"固定减伤"改成"**加血量上限**"（见 `MeritCombatRoleAuraBehavior.HealthAdd` +
///    `MeritAgentStatPatches.ApplyHealthBonus`）⇒ **本类不再被挂载**，文件**保留不删**（静默归档，将来要用还能捡回来）。
///   ⚠️ 停用原因：固定减伤是"把伤害抹成 0"，战功一高就"打不死"（模拟过：3 万战功 ⇒ 减伤 31 ⇒ 25 伤攻击全归零）；
///   血量是有限资源，加多少都还能被打死。
/// 以下是停用前的原始说明：【固定减伤】（ 维护者拍板：把「鼓舞」（现名「护佑者」）从"勇气 +5"改成"固定减伤、初始 1"）。
    ///
    /// <para>⭐⭐ **为什么必须动这一层**：`AgentDrivenProperties` 那 98 个字段里**没有任何"固定减伤/承伤乘区"**
    /// （只有护甲、勇气、移速、伤害加成之类的**攻击侧**或非线性项）⇒ 想做到"每次挨打直接少 N 点"，
    /// 只能挂在**伤害结算**上。</para>
    ///
    /// <para>⭐⭐ **挂钩点选在 `AgentApplyDamageModel.CalculateDamage`（实测最稳）**：
    /// 它是 `AgentApplyDamageModel` 上**唯一的、且非 virtual** 的方法，
    /// 内部才去 `MissionGameModels.Current.AgentApplyDamageModel` 取当前模型并依次调用
    /// `IsDamageIgnored / ApplyDamageAmplifications / ApplyDamageScaling / **ApplyDamageReductions** / ApplyGeneralDamageModifiers`
    /// （`AgentApplyDamageModel.cs:8-20`）。
    /// · 换成"改具体模型"（注册我们自己的 `AgentApplyDamageModel`）**会和 RBM 这类重写伤害模型的 mod 打架**；
    /// · 换成 patch `ApplyDamageReductions` 也不行 —— 那是 **abstract**，真正执行的是各具体模型的 override，
    ///   而抽象方法本身**不会**被调用 ⇒ 补丁永远不触发。
    /// ⇒ 所以补丁挂在这个**非 virtual 的入口方法**上：不管当前用的是原版模型还是别的 mod 的模型，**都会经过它**。
    /// ⚠️ `Mission.cs:6549` 是它的调用点（`MissionGameModels.Current.AgentApplyDamageModel.CalculateDamage(in …, in …, num)`）。</para>
    ///
    /// <para>⚠️ 这是**热方法**（每次挨打都跑）⇒ 按铁律：**只在行为初始化时挂、战斗结束/卸载时卸**（与
    /// `MeritAgentStatPatches` 同一个生命周期），Postfix 里**先判空、再查表、全程零分配**。</para>
    /// </summary>
    public static class MeritFlatDamageReductionPatch
    {
        private static MethodInfo _target;
        private static bool _attached;

        /// <summary>挂补丁（幂等；找不到目标方法只打日志、绝不抛）</summary>
        public static void Attach()
        {
            try
            {
                if (_attached) return;

                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony == null)
                {
                    MeritModSubModule.LogError("[职位] Harmony 实例为空，固定减伤补丁未挂载", new Exception("HarmonyInstance == null"));
                    return;
                }

                // ⚠️ 参数里有 `in`（byref）⇒ 必须显式给类型，否则 AccessTools 可能取错重载
                Type[] signature = new Type[]
                {
                    typeof(AttackInformation).MakeByRefType(),
                    typeof(AttackCollisionData).MakeByRefType(),
                    typeof(float)
                };
                MethodInfo target = AccessTools.Method(typeof(AgentApplyDamageModel), "CalculateDamage", signature);
                if (target == null)
                {
                    MeritModSubModule.LogError("[职位] 找不到 AgentApplyDamageModel.CalculateDamage，固定减伤未生效（其余功能不受影响）",
                        new Exception("target == null"));
                    return;
                }

                // 双加载防重：已经有一个"同名类型的 Postfix"（可能是另一个程序集实例挂的）⇒ 不重复挂
                Patches info = Harmony.GetPatchInfo(target);
                if (info != null && info.Postfixes != null)
                {
                    foreach (Patch patch in info.Postfixes)
                    {
                        if (patch.PatchMethod != null && patch.PatchMethod.DeclaringType != null
                            && patch.PatchMethod.DeclaringType.FullName == typeof(MeritFlatDamageReductionPatch).FullName)
                        {
                            _target = target;
                            _attached = true;
                            MeritModSubModule.LogInfo("[职位] 固定减伤补丁已存在（同类型），跳过重复挂载");
                            return;
                        }
                    }
                }

                HarmonyMethod postfix = new HarmonyMethod(typeof(MeritFlatDamageReductionPatch).GetMethod(nameof(Postfix)));
                harmony.Patch(target, postfix: postfix);   // ⚠️ 必须命名参数

                _target = target;
                _attached = true;
                MeritModSubModule.LogInfo("[职位] 固定减伤补丁已挂载：AgentApplyDamageModel.CalculateDamage（护佑者战斗职位用）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 固定减伤补丁挂载失败", ex);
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
                    MeritModSubModule.LogInfo("[职位] 固定减伤补丁已卸载（" + source + "）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 固定减伤补丁卸载异常", ex);
            }
            finally
            {
                _attached = false;
                _target = null;
            }
        }

        /// <summary>
        /// ⛔ **已停用**：原逻辑是 `__result = max(0, 伤害 − 固定减伤)`。
        /// 护佑者改成"加血量上限"后**不再有"固定减伤"这个概念** ⇒ 这里改成**永不放行修改**：
        /// 万一有人重新把这个补丁挂上去，它也只会**原样放行伤害**（绝不拿"血量加成"当减伤用，那是语义错误），
        /// 并且**只在第一次**打一行警告，方便排查"为什么血量没生效"。
        /// </summary>
        private static void Postfix(ref AttackInformation attackInformation, ref float __result)
        {
            try
            {
                if (_loggedDisabled) return;
                _loggedDisabled = true;
                MeritModSubModule.LogInfo("[职位] 注意：固定减伤补丁已被调用，但它**已停用**（护佑者现在是加血量上限）⇒ 伤害原样放行");
            }
            catch
            {
                // 热方法里绝不抛、也绝不刷屏
            }
        }

        private static bool _loggedDisabled;
    }
}
