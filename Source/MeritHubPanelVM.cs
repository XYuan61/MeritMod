using System;
using Bannerlord.UIExtenderEx.Attributes;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台】总控面板（Hub）的 VM：只有 5 个"打开子面板"的命令 + 关闭。
    ///
    /// ⚠️ 设计纪律（维护者 定）：
    /// · Hub **不持有任何业务数据**、**不做任何结算** —— 它只负责"把玩家送到该去的子面板"，
    ///   所有功能仍在原来那 5 个 Manager 里（4 旧 + `SquireCommandPanelManager`），
    ///   所以"Hub 里的功能"与"以前的按钮/对话"**必然是同一套实现**，不会长出第二份口径。
    /// · 点卡片**不关 Hub** —— 子面板(100/101/102/103)叠在 Hub(90) 之上，关掉子面板就露出 Hub。
    /// · 显示文本一律纯中文（骑砍 UI 不解析 Markdown），标题/说明写在母本里，这里只给"数量"这类活数据。
    /// </summary>
    public class MeritHubPanelVM : ViewModel
    {
        public static MeritHubPanelVM Current { get; private set; }

        private string _headerText;
        private string _lastActionText;
        private int _refreshCount;

        /// <summary>顶部副标题：带队的侍从数量这类"一眼看清"的活数据</summary>
        [DataSourceProperty]
        public string HeaderText
        {
            get => _headerText;
            set { _headerText = value; OnPropertyChanged(); }
        }

        /// <summary>最近一次动作（给玩家和排查都留一条可见证据）</summary>
        [DataSourceProperty]
        public string LastActionText
        {
            get => _lastActionText;
            set { _lastActionText = value; OnPropertyChanged(); }
        }

        public MeritHubPanelVM()
        {
            Current = this;
            Refresh();
        }

        /// <summary>
        /// 刷新 Hub 上的活数据（打开时 / 从子面板回到 Hub 时由 Manager 调用）。
        /// ⚠️ 这里**只读**，绝不改任何游戏状态。
        /// </summary>
        public void Refresh()
        {
            try
            {
                _refreshCount++;

                int total = 0;
                int independent = 0;
                try
                {
                    var squires = MeritMod.Core.SquireManager.Squires;
                    if (squires != null)
                    {
                        foreach (MeritMod.Core.SquireInfo info in squires)
                        {
                            if (info == null) continue;
                            total++;
                            if (MeritMod.Core.SquireFollowBehavior.GetIndependentParty(info) != null) independent++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("[军务台] 统计带队侍从异常（副标题退化为占位）", ex);
                }

                HeaderText = total > 0
                    ? string.Format("部队界面功能总入口 · 带队侍从 {0}/{1}", independent, total)
                    : "部队界面功能总入口";

                if (string.IsNullOrEmpty(LastActionText))
                {
                    LastActionText = "点卡片打开对应面板；关掉子面板就会回到这里。";
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelVM.Refresh异常", ex);
            }
        }

        // ============================== 5 个卡片 ==============================

        /// <summary>英雄功勋（玩家 / 家族成员 / 同伴）</summary>
        [DataSourceMethod]
        public void ExecuteOpenHeroMerit()
        {
            OpenChild("英雄功勋", () => HeroMeritPanelManager.Open());
        }

        /// <summary>士兵功勋（全员军功档案）</summary>
        [DataSourceMethod]
        public void ExecuteOpenMeritPanel()
        {
            OpenChild("士兵功勋", () => MeritPanelManager.Open());
        }

        /// <summary>侍从档案（履历 / 阵亡名册）</summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireArchive()
        {
            OpenChild("侍从档案", () => SquireArchivePanelManager.Open());
        }

        /// <summary>侍从调度（指挥独立部队）—— 本期新做的子面板</summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireCommand()
        {
            OpenChild("侍从调度", () => SquireCommandPanelManager.Open());
        }

        /// <summary>战斗职位（职位增益 / 战绩）</summary>
        [DataSourceMethod]
        public void ExecuteOpenCombatRole()
        {
            OpenChild("战斗职位", () => MeritCombatRolePanelManager.Open());
        }

        /// <summary>领地管理（荣军院 + 骑士领）—— 新增的第六张卡</summary>
        [DataSourceMethod]
        public void ExecuteOpenTerritory()
        {
            OpenChild("领地管理", () => TerritoryPanelManager.Open());
        }

        /// <summary>军械库（左玩家背包 / 右军械库；配装与小组后续）</summary>
        [DataSourceMethod]
        public void ExecuteOpenArmory()
        {
            OpenChild("军械库", () => MeritArmoryPanelManager.Open());
        }

        /// <summary>关闭军务台（连同还开着的子面板）</summary>
        [DataSourceMethod]
        public void ExecuteClose()
        {
            try
            {
                MeritHubPanelManager.Close();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台] 关闭军务台异常", ex);
            }
        }

        public override void OnFinalize()
        {
            if (ReferenceEquals(Current, this)) Current = null;
            base.OnFinalize();
        }

        // ============================== 内部 ==============================

        /// <summary>
        /// 打开子面板的统一收口：**Hub 不关**（子面板叠在上面），失败必须留可见证据。
        /// ⚠️ 这一层只做"转调 + 记账"，没有第二份业务判据。
        /// </summary>
        private void OpenChild(string name, Action open)
        {
            try
            {
                open();

                LastActionText = string.Format("已打开：{0}（关掉它就会回到军务台）", name);
                MeritModSubModule.LogInfo(string.Format("[军务台] 点开子面板：{0}", name));
            }
            catch (Exception ex)
            {
                LastActionText = string.Format("打开「{0}」失败（详见日志）", name);
                MeritModSubModule.LogError("[军务台] 打开子面板异常：" + name, ex);
            }
        }
    }
}
