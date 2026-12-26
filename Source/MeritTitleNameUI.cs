using System;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.UI
{
    /// <summary>
    /// 【赐名】按钮的统一出口 —— 士兵功勋面板 / 侍从档案面板 / 战斗职位面板**共用这一份**。
    ///
    /// ⚠️ ** 口径再改（维护者定）**：按钮从「头衔」改名「赐名」，并且**真的会改游戏里的名字**。
    ///    那一版只写 `VeteranRecord.CustomName`、完全不碰 Hero ⇒ 玩家点完在面板里看见新称呼，
    ///   可部队列表 / 对话 / 百科全书里还是原名 = "改了没反应"。维护者  点破：
    ///   「功能为什么不直接套用原版的改名」。⇒ 现在照原生 `ClanLordItemVM.ExecuteRename` 那一套补齐。
    ///
    /// 【现在的行为】
    ///   ① 校验照 **原版** `CampaignUIHelper.GetIsStringApplicableForHeroName` 的五条规则 ——
    ///      **空名第一条就是非法**（原版原话 "Character name cannot be empty"）；
    ///   ② 写档案：`VeteranRecord.CustomName` + `SquireInfo.CustomPrefix`
    ///      （这两处仍是权威源：英灵殿称号、家族界面服役记录页、酒馆面板都读它）；
    ///   ③ **新增**：有绑定英雄时 `Hero.SetName(全名, 前名)` + `Hero.SetHeroEncyclopediaTextAndLinks`
    ///      + `Party.SetVisualAsDirty()`（后两个是原生同款收尾，不做的话地图/百科还是旧名）；
    ///   ④ 留空 ⇒ **什么都不改**（维护者定：清除为空不修改名称）。
    ///
    /// ⚠️ 与**战斗职位**（`MeritCombatRoleKind`）完全分开：赐名没有战场效果、不占「2 × 家族等级」名额。
    /// ⚠️ `IsNamed` 一旦置真就不再回退（旧版"留空清除"会置假）⇒ 遣散保护 / 炮灰纪念裁剪的保护是永久的，
    ///    这符合"赐名 = 玩家认领了这个兵"的原意。
    /// ⚠️ 纯士兵（`BoundHeroStringId` 为空）没有英雄可改 ⇒ 只写档案，这是正确行为，不是失败。
    /// </summary>
    public static class MeritTitleNameUI
    {
        /// <param name="record">目标档案（士兵或侍从的 `VeteranRecord`）</param>
        /// <param name="allowPromoted">士兵面板传 false；侍从面板传 true</param>
        /// <param name="onChanged">真的改动之后的刷新回调（可为 null）</param>
        public static void Show(VeteranRecord record, bool allowPromoted, Action onChanged)
        {
            try
            {
                // ：赐名不再借战斗职位权限（普通士兵也能赐名；战斗职位只归亲兵）。
                if (record == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("没有选中档案"));
                    return;
                }
                if (!string.IsNullOrEmpty(record.InstanceId)
                    && record.InstanceId.StartsWith("display_", StringComparison.Ordinal))
                {
                    const string tempReason = "这条是读档自愈的临时展示档案，改了不会保存 ⇒ 先存/读一次档让他重新关联";
                    MeritModSubModule.LogInfo("[赐名] 弹窗被挡：" + tempReason);
                    InformationManager.DisplayMessage(new InformationMessage(tempReason));
                    return;
                }
                if (!record.IsAlive)
                {
                    const string deadReason = "已阵亡的档案不能再赐名";
                    MeritModSubModule.LogInfo("[赐名] 弹窗被挡：" + deadReason);
                    InformationManager.DisplayMessage(new InformationMessage(deadReason));
                    return;
                }
                _ = allowPromoted;

                // ⭐  维护者指出并定：**预填必须是全名**。
                //   ⚠️ 原来用 `record.CustomName` 预填是错的 —— 那是"前缀 / 称谓"（例：米占），不是全名。
                //   两个后果，第二个是硬 bug：
                //     ① 玩家看到输入框里只有「米占」，会以为那就是他的全名；
                //     ② **不改动直接点确定**，`fullName` 就成了「米占」⇒ 把「米占 巴旦尼亚」写成「米占」，姓氏被抹掉。
                //   ⇒ 有绑定英雄时一律取 `Hero.Name`（游戏里真正的显示名）；没有英雄（纯士兵）才退回档案名。
                string currentName = ResolveCurrentInput(record);
                var inquiryData = new TextInquiryData(
                    titleText: "赐名",
                    text: string.Format("{0}\n输入他的全名（例：米占 巴旦尼亚 —— 第一个空格前作前名，其余作姓氏；留空 = 不改）",
                        MeritCombatRoleService.DescribeVeteran(record)),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(s => OnDone(record, s, onChanged)),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(CheckName),
                    soundEventPath: "",
                    defaultInputText: currentName
                );
                InformationManager.ShowTextInquiry(inquiryData, false, false);
                MeritModSubModule.LogInfo(string.Format("[赐名] 打开「赐名」：{0}｜当前「{1}」",
                    MeritCombatRoleService.DescribeVeteran(record), string.IsNullOrEmpty(currentName) ? "无" : currentName));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("赐名：打开输入框异常", ex);
            }
        }

        /// <summary>输入回调：空 ⇒ 什么都不改；真的变了才写档案 + 改英雄真名 + 刷面板</summary>
        private static void OnDone(VeteranRecord record, string newName, Action onChanged)
        {
            try
            {
                if (record == null) return;
                string trimmed = newName != null ? newName.Trim() : null;

                // ① 留空 ⇒ 什么都不改（维护者  定）。原版同样不允许空名，所以没有"清除"这条路。
                if (string.IsNullOrEmpty(trimmed))
                {
                    MeritModSubModule.LogInfo("[赐名] 输入为空 ⇒ 不改名字（与原版一致：名字不能为空）");
                    return;
                }

                // ② 再校验一次：弹窗的 textCondition 只是禁用确定按钮，回调仍可能带进不合法串
                Tuple<bool, string> ok = CheckName(trimmed);
                if (!ok.Item1)
                {
                    MeritModSubModule.LogInfo("[赐名] 名字不合法 ⇒ 放弃：" + ok.Item2);
                    InformationManager.DisplayMessage(new InformationMessage(ok.Item2));
                    return;
                }

                // ③ 前名 = 第一个空格前那段（与弹窗文案里承诺的拆分口径一致）
                string fullName = trimmed;
                string firstName = trimmed;
                int sp = trimmed.IndexOf(' ');
                if (sp > 0)
                {
                    string head = trimmed.Substring(0, sp).Trim();
                    if (!string.IsNullOrEmpty(head)) firstName = head;
                }

                // ④ 与"游戏里现在的名字"比（有英雄就是 Hero.Name，没有才比档案名）
                Hero hero = FindBoundHero(record);
                string oldShown = hero != null && hero.Name != null ? hero.Name.ToString() : record.CustomName;
                oldShown = oldShown != null ? oldShown.Trim() : null;
                string oldRecord = record.CustomName;

                if (string.Equals(oldShown, fullName, StringComparison.Ordinal))
                {
                    MeritModSubModule.LogInfo(string.Format("[赐名] {0} 名字没变 ⇒ 跳过（当前显示名「{1}」）",
                        MeritCombatRoleService.DescribeVeteran(record), fullName));
                    return;
                }

                // ⑤ 档案侧（权威源：英灵殿称号 / 家族界面服役记录页 / 酒馆面板）
                //   ⚠️ 口径（ 定）：`CustomName` 存**全名**（它显示在列表里，应当就是玩家看到的名字）；
                //      `CustomPrefix` 存**前名**（名字叫 Prefix，且 `MeritHallMaidService` 的注释写明它
                //      "同时是 Hero 的 first name"）。在此之前两者都写同一个串，正是"前缀被当成全名"的根源。
                record.CustomName = fullName;
                record.IsNamed = true;
                SquireManager.SyncCustomPrefix(record, firstName);

                // ⑥ 英雄真名
                bool renamed = hero != null && ApplyHeroName(hero, fullName, firstName);

                MeritModSubModule.LogInfo(string.Format(
                    "[赐名] {0} ⇒ 「{1}」（前名「{2}」｜原档案「{3}」）｜档案=已写 英雄真名={4}",
                    MeritCombatRoleService.DescribeVeteran(record), fullName, firstName,
                    string.IsNullOrEmpty(oldRecord) ? "无" : oldRecord,
                    hero == null ? "无绑定英雄(纯士兵)" : (renamed ? "已改" : "★改失败★")));

                if (onChanged != null) onChanged();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("赐名：改名异常", ex);
            }
        }

        /// <summary>
        /// 弹窗里的**预填内容**：有绑定英雄时取 `Hero.Name`（游戏里真正的显示名 = 全名），
        /// 没有英雄（纯士兵）才退回档案里的 `CustomName`。
        ///
        /// ⚠️ 这是  维护者点出的 bug：原来用 `record.CustomName` 预填 —— 那是**前缀/称谓**
        ///   （例：米占），不是全名。除了让人误以为那就是他的名字，更硬的问题是：
        ///   **不改动直接点确定**会把「米占 巴旦尼亚」写成「米占」，姓氏当场被抹掉。
        /// </summary>
        private static string ResolveCurrentInput(VeteranRecord record)
        {
            try
            {
                Hero hero = FindBoundHero(record);
                if (hero != null && hero.Name != null)
                {
                    string full = hero.Name.ToString();
                    if (!string.IsNullOrEmpty(full)) return full.Trim();
                }
            }
            catch { }
            return record != null && !string.IsNullOrEmpty(record.CustomName) ? record.CustomName : "";
        }

        /// <summary>档案 → 绑定英雄（没有就返回 null，纯士兵属于正常情况）</summary>
        private static Hero FindBoundHero(VeteranRecord record)
        {
            try
            {
                if (record == null || string.IsNullOrEmpty(record.BoundHeroStringId)) return null;
                return MeritDataManager.FindBoundHero(record.BoundHeroStringId);
            }
            catch (Exception ex)
            {
                MeritDebug.Log("赐名", "找绑定英雄异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 照原生 `ClanLordItemVM.OnNamingHeroOver` 改英雄真名。
        ///
        /// ⚠️ 与原生**唯一的差别**：原生把全名与名字**都塞同一个输入值**
        ///    （`CHARACTER_NAME` 和 `CHARACTER_FIRSTNAME` 都 = suggestedName），所以给「米占 巴旦尼亚」
        ///    改一次名，FirstName 会变成整串、姓氏被算进名字里。
        ///    ⇒ 这里由**调用方**（`OnDone`）先拆好：整串作全名、第一个空格前那段作前名，
        ///      有姓氏的英雄不会被抹掉。这也正是维护者说的"把两个前后名放一起"。
        /// </summary>
        private static bool ApplyHeroName(Hero hero, string fullName, string firstName)
        {
            try
            {
                if (hero == null || string.IsNullOrEmpty(fullName)) return false;
                if (string.IsNullOrEmpty(firstName)) firstName = fullName;

                int gender = hero.IsFemale ? 1 : 0;

                // 原生同款：用 GameTexts 的两个模板拼 TextObject，性别变量必须一起给
                TextObject full = GameTexts.FindText("str_generic_character_name");
                full.SetTextVariable("CHARACTER_NAME", new TextObject(fullName));
                full.SetTextVariable("CHARACTER_GENDER", gender);

                TextObject first = GameTexts.FindText("str_generic_character_firstname");
                first.SetTextVariable("CHARACTER_FIRSTNAME", new TextObject(firstName));
                first.SetTextVariable("CHARACTER_GENDER", gender);

                hero.SetName(full, first);

                // ① 百科页的链接文字缓存了旧名（原生 `CharacterData` 改名后同样刷这一步）
                try { Hero.SetHeroEncyclopediaTextAndLinks(hero); }
                catch (Exception ex) { MeritDebug.Log("赐名", "刷百科异常（不影响改名）: " + ex.Message); }

                // ② 地图部队牌 / 军团名缓存了旧名
                try
                {
                    if (hero.PartyBelongedTo != null)
                    {
                        if (hero.PartyBelongedTo.Party != null) hero.PartyBelongedTo.Party.SetVisualAsDirty();
                        if (hero.PartyBelongedTo.Army != null
                            && hero.PartyBelongedTo.Army.LeaderParty != null
                            && hero.PartyBelongedTo.Army.LeaderParty.Owner == hero)
                        {
                            hero.PartyBelongedTo.Army.UpdateName();
                        }
                    }
                }
                catch (Exception ex) { MeritDebug.Log("赐名", "刷显示异常（不影响改名）: " + ex.Message); }

                return true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("赐名", "★改英雄真名失败★: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 名字校验 —— **照抄原版 `CampaignUIHelper.GetIsStringApplicableForHeroName` 的五条规则**
        /// （反编译 v1.3 / v1.4 两版一致）：
        ///   ① 空 ⇒ 非法（原版原话 "Character name cannot be empty"）；
        ///   ② 长度 &lt;3 且不含亚洲字符，或 &gt;50 ⇒ 非法；
        ///   ③ 只允许 字母/数字/空白/标点，且不许 `{` `}` ⇒ 否则非法；
        ///   ④ 首尾空格 ⇒ 非法；
        ///   ⑤ 连续空格 ⇒ 非法。
        ///
        /// ⚠️ 第 ② 条的"亚洲字符豁免"是原版特意留的：中文两个字是合法名字（"米占"），英文至少 3 个字符。
        /// ⚠️ 没有直接调 `CampaignUIHelper`：它属于 UI 装配层，五个游戏版本不保证都在，
        ///    而这条规则本身极简 ⇒ 自己实现同样语义，跨版本零依赖。
        /// </summary>
        private static Tuple<bool, string> CheckName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return new Tuple<bool, string>(false, "名字不能为空");

            bool hasAsian = false;
            for (int i = 0; i < name.Length; i++)
            {
                if (IsAsianChar(name[i])) { hasAsian = true; break; }
            }
            if ((name.Length < 3 && !hasAsian) || name.Length > 50)
                return new Tuple<bool, string>(false, "名字长度需在 3~50 个字符之间（中文名可少于 3 个）");

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '{' || c == '}') return new Tuple<bool, string>(false, "名字不能包含 { 或 }");
                if (!(char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || char.IsPunctuation(c)))
                    return new Tuple<bool, string>(false, "名字不能包含特殊字符");
            }

            if (name.StartsWith(" ") || name.EndsWith(" "))
                return new Tuple<bool, string>(false, "名字不能以空格开头或结尾");
            if (name.Contains("  "))
                return new Tuple<bool, string>(false, "名字不能包含连续空格");

            return new Tuple<bool, string>(true, "");
        }

        /// <summary>亚洲字符判定（对应原生 `Common.IsCharAsian`）：CJK / 假名 / 韩文音节</summary>
        private static bool IsAsianChar(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF)     // CJK 统一表意文字
                || (c >= 0x3400 && c <= 0x4DBF)     // CJK 扩展 A
                || (c >= 0x3040 && c <= 0x30FF)     // 日文平假名 / 片假名
                || (c >= 0xAC00 && c <= 0xD7AF);    // 韩文音节
        }
    }
}
