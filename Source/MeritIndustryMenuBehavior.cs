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
    /// 荣军院**产业**的村庄菜单入口（模块 B 深化）。
    ///
    /// 现状说明：这一步先用**原生选择弹窗**（`MultiSelectionInquiry`）把"选产业 → 建造/拆除"
    /// 的功能跑通 —— 玩家的功能先能用；正式的"模拟经营面板"（要写 Prefab 双母本）放到下一轮做样式。
    ///
    /// 两个入口：
    ///   · 「荣军院产业·建造」→ 列出**当前等级已解锁且没建过**的产业（未解锁的在描述里提示）
    ///   · 「荣军院产业·拆除」→ 列出**已建**的产业（返还一半造价）
    ///
    /// ⚠️ 一切校验都在 `MeritIndustryService.CanBuild` 里做，本类只负责取列表与弹窗。
    /// </summary>
    internal sealed class MeritIndustryMenuBehavior : CampaignBehaviorBase
    {
        private const string MenuId = "village";

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                // 【 改版】原来是「建造」「拆除」两个原生弹窗；
                // 现在改成**一个入口打开正式面板**（左右两栏 + 选中 + 底部按钮），
                // 见 `MeritIndustryPanelManager` 与母本 `PrefabTemplates\Panels\MeritIndustryPanel.*.xml`。
                // ⚠️ 下面两个弹窗项的代码**保留**（万一面板出问题可以快速切回来），只是不再注册。
                starter.AddGameMenuOption(MenuId, "merit_industry_panel", "荣军院产业",
                    PanelCondition, PanelConsequence);

                // starter.AddGameMenuOption(MenuId, "merit_industry_build", "荣军院产业·建造",
                //     BuildCondition, BuildConsequence);
                // starter.AddGameMenuOption(MenuId, "merit_industry_remove", "荣军院产业·拆除",
                //     RemoveCondition, RemoveConsequence);

                MeritDebug.Log("荣军院", "[产业] 菜单入口已注册（village 菜单：荣军院产业 → 打开面板）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryMenuBehavior.OnSessionLaunched异常", ex);
            }
        }

        // ─────────────────────── 面板入口（现行） ───────────────────────

        private bool PanelCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return false;
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                return true;
            }
            catch { return false; }
        }

        private void PanelConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return;
                MeritMod.UI.MeritIndustryPanelManager.Open(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryMenuBehavior.PanelConsequence异常", ex);
            }
        }

        // ─────────────────────── 建造（旧版弹窗，保留备切） ───────────────────────

        private bool BuildCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return false;
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                return true;
            }
            catch { return false; }
        }

        private void BuildConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return;

                MeritHallRecord rec = MeritHallManager.FindHall(s);
                int level = rec != null ? rec.Level : 1;
                int slots = MeritIndustryData.GetSlotCount(level);
                int used = MeritIndustryService.GetUsedSlots(s);

                List<MeritIndustryData.Industry> buildable = MeritIndustryService.GetBuildable(s);
                List<MeritIndustryData.Industry> locked = MeritIndustryService.GetLocked(s);

                var elements = new List<InquiryElement>();
                for (int i = 0; i < buildable.Count; i++)
                {
                    MeritIndustryData.Industry ind = buildable[i];
                    string reason;
                    bool ok = MeritIndustryService.CanBuild(s, ind, out reason);
                    elements.Add(new InquiryElement(ind.Key,
                        string.Format("{0}：产 {1} ×{2}/天　造价 {3}{4}",
                            ind.DisplayName, ind.ItemId, ind.BaseYield, ind.Cost,
                            ok ? "" : string.Format("　[{0}]", reason)),
                        null));
                }

                var desc = new System.Text.StringBuilder();
                desc.AppendFormat("产业槽位 {0}/{1}（槽位 = 荣军院等级）。\n建造后每晚产出，产物进荣军院贮藏处。\n平民头人每人 +10% 产量。",
                    used, slots);
                if (locked.Count > 0)
                {
                    desc.Append("\n\n尚未解锁：");
                    for (int i = 0; i < locked.Count; i++)
                        desc.AppendFormat("{0}（{1}级） ", locked[i].DisplayName, locked[i].RequiredLevel);
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "荣军院产业·建造",
                    descriptionText: desc.ToString(),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "建造",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen == null || chosen.Count == 0) return;
                        if (chosen[0].Identifier is string key)
                        {
                            string reason;
                            if (!MeritIndustryService.Build(s, key, out reason) && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage("建不了：" + reason));
                        }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryMenuBehavior.BuildConsequence异常", ex);
            }
        }

        // ─────────────────────── 拆除 ───────────────────────

        private bool RemoveCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return false;
                if (MeritIndustryService.GetUsedSlots(s) <= 0) return false;   // 没产业就不显示这一项
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                return true;
            }
            catch { return false; }
        }

        private void RemoveConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!MeritHallManager.IsMeritHall(s)) return;

                List<string> built = MeritIndustryService.GetBuilt(s);
                var elements = new List<InquiryElement>();
                for (int i = 0; i < built.Count; i++)
                {
                    MeritIndustryData.Industry ind = MeritIndustryData.Find(built[i]);
                    if (ind == null) continue;
                    int refund = (int)Math.Round(ind.Cost * 0.5f);
                    elements.Add(new InquiryElement(ind.Key,
                        string.Format("{0}：产 {1} ×{2}/天　拆除返还 {3}",
                            ind.DisplayName, ind.ItemId, ind.BaseYield, refund),
                        null));
                }
                if (elements.Count == 0) return;

                var data = new MultiSelectionInquiryData(
                    titleText: "荣军院产业·拆除",
                    descriptionText: "拆掉一个产业，立刻释放槽位，并返还一半造价。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "拆除",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen == null || chosen.Count == 0) return;
                        if (chosen[0].Identifier is string key)
                        {
                            string reason;
                            if (!MeritIndustryService.Remove(s, key, out reason) && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage("拆不了：" + reason));
                        }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryMenuBehavior.RemoveConsequence异常", ex);
            }
        }
    }
}
