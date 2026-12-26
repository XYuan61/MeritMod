using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 「荣军院调整」子菜单（ 维护者要求归拢）：**改名 / 撤销 / 搬迁** 三项收敛到一个子菜单里，
    /// 免得村庄菜单被一堆荣军院选项撑爆。
    ///
    /// 结构照项目既有的子菜单范式（英灵殿 `ValhallaMenuId`、酒馆 `TavernMenuId`）：
    ///   · `MenuOverlayType.SettlementWithBoth`（与村庄菜单一致，避免配图错误）
    ///   · 子菜单内最后一项「返回村庄」= `GameMenu.SwitchToMenu("village")`
    ///
    /// ⚠️ 各项都只调 `MeritHallManager` 的公开 API，本类不自己动存档数据。
    /// </summary>
    internal sealed class MeritHallAdjustMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>子菜单 id（村庄菜单里的入口会 SwitchToMenu 到这里）</summary>
        public const string MenuId = "merit_hall_adjust";

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                // ⭐【荣军院功能总开关】关闭时不注册子菜单（村庄菜单里的入口也已一并停注册）
                if (!MeritModSettings.HallSystemOn)
                {
                    MeritDebug.Log("荣军院", "[荣军院] 功能总开关已关闭，「荣军院调整」子菜单未注册");
                    return;
                }

                starter.AddGameMenu(MenuId, "荣军院调整", null, GameMenu.MenuOverlayType.SettlementWithBoth);

                // ① 改名（只在「这里是荣军院」时出现）
                starter.AddGameMenuOption(MenuId, "mh_adjust_rename", "为荣军院改名",
                    RenameCondition, RenameConsequence);

                // ② 撤销（不限归属，用于救回早期误改的村庄）
                starter.AddGameMenuOption(MenuId, "mh_adjust_restore", "撤销荣军院（还原为村庄）",
                    RestoreCondition, RestoreConsequence);

                // ③ 搬迁（两段式）：这里记下源，走到目标村再点「迁入荣军院」
                starter.AddGameMenuOption(MenuId, "mh_adjust_move_begin", "搬迁荣军院（另择一地）",
                    MoveBeginCondition, MoveBeginConsequence);

                starter.AddGameMenuOption(MenuId, "mh_adjust_move_cancel", "取消荣军院搬迁",
                    MoveCancelCondition, MoveCancelConsequence);

                // ④ 返回
                starter.AddGameMenuOption(MenuId, "mh_adjust_back", "返回村庄",
                    args => true, args => GameMenu.SwitchToMenu("village"));

                MeritDebug.Log("荣军院", "[调整] 子菜单已注册：改名 / 撤销 / 搬迁 / 取消搬迁 / 返回");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.OnSessionLaunched异常", ex);
            }
        }

        // ─────────────────────── 改名 ───────────────────────

        private bool RenameCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return false;
                args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
                return true;
            }
            catch { return false; }
        }

        private void RenameConsequence(MenuCallbackArgs args)
        {
            ShowRenameDialog(Settlement.CurrentSettlement);
        }

        /// <summary>
        /// 弹出「为荣军院改名」输入框（**唯一实现**）。
        /// ⚠️ ：由 `private` 提为 `public`，供军务台「领地管理」面板直接转调 ——
        ///   面板**不重写**改名逻辑，改名口径全项目只有这一处（纪律：同一概念禁止两处判据）。
        /// </summary>
        public static void ShowRenameDialog(Settlement s)
        {
            try
            {
                if (s == null || !MeritHallManager.IsMeritHall(s)) return;

                MeritHallRecord rec = MeritHallManager.FindHall(s);
                string cur = rec != null && !string.IsNullOrEmpty(rec.DisplayName)
                    ? rec.DisplayName
                    : (s.Name != null ? s.Name.ToString() : "");

                // ⚠️ 旧版本没有 ShowTextInputPrompt，统一走 ShowTextInquiry + TextInquiryData
                //    （与改造荣军院时的取名走同一套，见 MeritHallMenuBehavior）。
                var inquiryData = new TextInquiryData(
                    titleText: "为荣军院改名",
                    text: string.Format("给「{0}」取个新名字。留空则恢复原来的村名。", cur),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(input =>
                    {
                        try
                        {
                            if (MeritHallManager.RenameHall(s, input))
                                InformationManager.DisplayMessage(new InformationMessage(
                                    string.IsNullOrEmpty(input) ? "已恢复原来的村名。" : "荣军院已改名为「" + input + "」。"));
                            else
                                InformationManager.DisplayMessage(new InformationMessage("改名失败（详见日志）。"));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("改名回调异常", ex); }
                    }),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    // ⚠️ 这里**允许留空**（留空 = 恢复原村名），所以只限制长度上限
                    textCondition: new Func<string, Tuple<bool, string>>(input =>
                        input == null || input.Trim().Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "名字不能超过 20 个字符")),
                    soundEventPath: "",
                    defaultInputText: cur);
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.RenameConsequence异常", ex);
            }
        }

        // ─────────────────────── 撤销 ───────────────────────

        private bool RestoreCondition(MenuCallbackArgs args)
        {
            try
            {
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                Settlement s = Settlement.CurrentSettlement;
                return MeritHallManager.IsMeritHall(s) || s == MeritHallManager.GetPendingMoveSource();
            }
            catch { return false; }
        }

        private void RestoreConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return;
                MeritHallManager.Restore(s);
                GameMenu.SwitchToMenu("village");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.RestoreConsequence异常", ex);
            }
        }

        // ─────────────────────── 搬迁 ───────────────────────

        private bool MoveBeginCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return false;
                if (MeritHallManager.GetPendingMoveSource() != null) return false;   // 已有待搬迁源
                args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
                return true;
            }
            catch { return false; }
        }

        private void MoveBeginConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (MeritHallManager.BeginMove(s))
                    InformationManager.DisplayMessage(new InformationMessage(
                        "已记下这座荣军院。走到你自己的另一座村庄点「迁入荣军院」即可完成搬迁。"));
                GameMenu.SwitchToMenu("village");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.MoveBeginConsequence异常", ex);
            }
        }

        private bool MoveCancelCondition(MenuCallbackArgs args)
        {
            try
            {
                if (MeritHallManager.GetPendingMoveSource() == null) return false;
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                return true;
            }
            catch { return false; }
        }

        private void MoveCancelConsequence(MenuCallbackArgs args)
        {
            RequestMoveCancel();
        }

        // ══════════════════ 供「领地管理」面板转调的公开入口══════════════════
        // ⚠️ 这三个入口只是把上面**菜单里那套代码**原样暴露出来给面板调，**没有第二份实现**：
        //   面板点按钮 = 菜单点同名项，行为必然一致（含屏幕消息与副作用）。

        /// <summary>撤销荣军院（还原为村庄）。⚠️ 与菜单项一样**没有二次确认**，调用即生效。</summary>
        public static void RequestRestore(Settlement s)
        {
            try
            {
                if (s == null) return;
                MeritHallManager.Restore(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.RequestRestore异常", ex);
            }
        }

        /// <summary>记下待搬迁源（走到另一座自家村庄再点「迁入荣军院」完成搬迁）。</summary>
        public static void RequestMoveBegin(Settlement s)
        {
            try
            {
                if (s == null) return;
                if (MeritHallManager.BeginMove(s))
                    InformationManager.DisplayMessage(new InformationMessage(
                        "已记下这座荣军院。走到你自己的另一座村庄点「迁入荣军院」即可完成搬迁。"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.RequestMoveBegin异常", ex);
            }
        }

        /// <summary>取消待搬迁的荣军院。</summary>
        public static void RequestMoveCancel()
        {
            try
            {
                MeritHallManager.CancelMove();
                InformationManager.DisplayMessage(new InformationMessage("已取消荣军院搬迁。"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallAdjustMenuBehavior.RequestMoveCancel异常", ex);
            }
        }
    }
}
