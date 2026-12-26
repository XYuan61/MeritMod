using System;
using System.Collections.Generic;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【战斗职位】按钮的统一出口 —— 士兵功勋面板与侍从档案面板**共用这一份**（口径唯一）。
    ///
    /// ⚠️ 口径改造：以前这里叫「头衔」，跟"称谓"混在一起；现在**完全分开、分别管理**：
    ///    · **战斗职位** = `MeritCombatRoleKind`（9 种，有战场效果，占「2 × 家族等级」名额）⇒ 本文件；
    ///    · **头衔** = `VeteranRecord.CustomName`（纯称谓，无战场效果、不占名额）⇒ `MeritTitleNameUI`。
    ///
    /// 弹窗 = 9 种任选（当前那个标【当前职位】）＋ 当前有职位时多一项「撤销职位」。
    /// ⚠️ 一律用原生 `MBInformationManager.ShowMultiSelectionInquiry`：零面板改动、v1.3.15 / v1.4 通用。
    /// ⚠️ 判据与写入**全部转调 `MeritCombatRoleService`**（唯一写入口）；前置守卫走它的 `CanEdit`（唯一判据）。
    /// ⚠️ 失败绝不静默：被拒原因原样写日志；成功才给一句屏幕提示（维护者 定：失败不弹屏幕）。
    /// </summary>
    public static class MeritCombatRolePickerUI
    {
        private const string RevokeId = "revoke";
        private const string KindPrefix = "kind:";

        /// <summary>打开「战斗职位」弹窗（选定后才落地）</summary>
        /// <param name="record">目标档案（士兵或侍从的 `VeteranRecord`）</param>
        /// <param name="allowPromoted">士兵面板传 false（已晋升的请去侍从面板改）；侍从面板传 true</param>
        /// <param name="onChanged">真的改动之后的刷新回调（可为 null）</param>
        public static void Show(VeteranRecord record, bool allowPromoted, Action onChanged)
        {
            try
            {
                string reason;
                if (!MeritCombatRoleService.CanEdit(record, allowPromoted, out reason))
                {
                    MeritModSubModule.LogInfo("[职位] 弹窗被挡：" + (reason ?? "未知"));
                    if (record != null) InformationManager.DisplayMessage(new InformationMessage(reason));
                    return;
                }

                string who = MeritCombatRoleService.DescribeVeteran(record);
                MeritCombatRoleKind cur = MeritCombatRoleService.GetKind(record);

                var elements = new List<InquiryElement>();
                for (int i = 0; i < MeritCombatRoleData.All.Count; i++)
                {
                    MeritCombatRoleKind kind = MeritCombatRoleData.All[i];
                    if (kind == null) continue;
                    string hint = kind.Description;
                    if (cur != null && cur.Id == kind.Id) hint = "【当前职位】" + hint;
                    elements.Add(new InquiryElement(KindPrefix + kind.Id, kind.Name, null, true, hint));
                }
                if (cur != null)
                {
                    elements.Add(new InquiryElement(RevokeId, "撤销职位", null, true,
                        "清掉战斗职位（称呼保留）：战场上不再给同一编队的友军加成，名字前的【职位】也会去掉"));
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "战斗职位",
                    descriptionText: string.Format(
                        "{0}\n战斗职位占「2 × 家族等级」名额（现在 {1}/{2}）；已经带职位的换种类不额外占名额。\n（想改他的称呼，请用「头衔」按钮）",
                        who, MeritCombatRoleService.CountTitledActive(), MeritCombatRoleService.GetTitleCap()),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen => OnPicked(record, chosen, onChanged)),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, pauseGameActiveState: true, prioritize: false);
                MeritModSubModule.LogInfo(string.Format("[职位] 打开「战斗职位」：{0}｜当前 {1}｜共 {2} 项",
                    who, cur != null ? "「" + cur.Name + "」" : "无职位", elements.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：打开弹窗异常", ex);
            }
        }

        /// <summary>弹窗回调：`kind:&lt;id&gt;` = 设职位；`revoke` = 撤销</summary>
        private static void OnPicked(VeteranRecord record, List<InquiryElement> chosen, Action onChanged)
        {
            try
            {
                if (record == null || chosen == null || chosen.Count == 0) return;
                string pick = chosen[0].Identifier as string;
                if (string.IsNullOrEmpty(pick)) return;

                if (pick == RevokeId)
                {
                    bool ok = MeritCombatRoleService.Revoke(record);
                    MeritModSubModule.LogInfo(string.Format("[职位] 撤销：{0}{1}｜当前名额 {2}/{3}",
                        MeritCombatRoleService.DescribeVeteran(record), ok ? "成功" : "无需撤销（本来就没有）",
                        MeritCombatRoleService.CountTitledActive(), MeritCombatRoleService.GetTitleCap()));
                    if (ok && onChanged != null) onChanged();
                    return;
                }

                if (!pick.StartsWith(KindPrefix, StringComparison.Ordinal)) return;
                MeritCombatRoleKind kind = MeritCombatRoleData.Find(pick.Substring(KindPrefix.Length));
                if (kind == null)
                {
                    MeritModSubModule.LogInfo("[职位] 未知的职位 id「" + pick + "」⇒ 忽略");
                    return;
                }

                bool granted = MeritCombatRoleService.Grant(record, kind);
                MeritModSubModule.LogInfo(string.Format("[职位] 设置：{0} ⇒ 「{1}」{2}｜名额 {3}/{4}{5}",
                    MeritCombatRoleService.DescribeVeteran(record), kind.Name, granted ? "成功" : "失败",
                    MeritCombatRoleService.CountTitledActive(), MeritCombatRoleService.GetTitleCap(),
                    granted ? "" : ("｜原因：" + (MeritCombatRoleService.LastGrantReject ?? "未知"))));

                if (granted)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0}：战斗职位已设为「{1}」", MeritCombatRoleService.DescribeVeteran(record), kind.Name)));
                    if (onChanged != null) onChanged();
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "改不了：" + (MeritCombatRoleService.LastGrantReject ?? "未知原因")));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：回调异常", ex);
            }
        }
    }
}
