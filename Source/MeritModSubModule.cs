using System;
using System.Linq;
using System.Reflection;
using Bannerlord.UIExtenderEx;
using HarmonyLib;
using MeritMod.Core;
using MeritMod.UI;
using SandBox.ViewModelCollection.Missions.NameMarker;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod
{
    /// <summary>
    /// MeritMod 模组主入口类
    /// 士兵晋级系统 —— 管理模组全生命周期，负责 Harmony 补丁、UI 扩展与初始化、资源清理
    /// 适配《骑马与砍杀2：霸主》v1.4.6 正式版 API
    /// </summary>
    public class MeritModSubModule : MBSubModuleBase
    {
        #region 常量与静态属性
        /// <summary>
        /// Harmony 补丁唯一所有者ID，反向域名格式避免冲突
        /// </summary>
        public const string ModUniqueId = "com.meritmod.core";

        /// <summary>
        /// 模组模块名称，必须与 SubModule.xml 中 <Id value="MeritMod" /> 完全一致
        /// </summary>
        public const string ModName = "MeritMod";

        /// <summary>
        /// 模组版本号，用于日志追踪与问题排查
        /// </summary>
        public const string ModVersion = "0.7.0";

        /// <summary>
        /// Harmony 全局实例，供所有补丁类统一使用
        /// </summary>
        public static Harmony HarmonyInstance { get; private set; }

        /// <summary>
        /// 模组主入口单例，全局唯一访问点
        /// </summary>
        public static MeritModSubModule Instance { get; private set; }

        /// <summary>
        /// 模组是否已成功完成加载
        /// </summary>
        public static bool IsLoaded { get; private set; }
        #endregion

        #region 实例字段
        /// <summary>
        /// UI 扩展器实例，管理 Mixin、Prefab 扩展等 UI 注入逻辑
        /// </summary>
        private UIExtender _uiExtender;
        #endregion

        #region 核心生命周期
        /// <summary>
        /// 模组加载阶段触发，执行核心系统初始化
        /// </summary>
        /// <summary>
        /// 一次性初始化守卫。
        /// ⚠️ Bannerlord.ModuleLoader 的 SubModule 在 OnServiceRegistration 与 OnSubModuleLoad
        /// 两个阶段都会展开实现（OnServiceRegistration 侧没有去重），所以本方法可能被调用多次。
        /// 任何"只该做一次"的初始化都必须放在本守卫之后 —— 否则第二次执行时
        /// UIExtender.Register 被拒（不抛异常、只留 _runtime == null）⇒ Enable() ⇒ MessageUtils.Fail
        /// ⇒ Trace.Fail ⇒ Debugger.Break ⇒ 游戏崩溃（ 事故，详见 内部经验记录）。
        /// </summary>
        private static bool _oneTimeInitDone;

        /// <summary>进程级"主份"标记键（跨程序集共享 ⇒ 静态字段挡不住两个程序集各来一份）。</summary>
        private const string PrimaryGuardKey = "MeritMod.PrimaryInstanceOwner";

        /// <summary>本程序集的主份实例（⚠️ 必须按**实例**判身份：单靠 static bool 挡不住同程序集 new 出的第二个实例）。</summary>
        private static object _primaryOwner;

        /// <summary>本实例是不是主份（回调与卸载一律用它判，不用 static bool）。</summary>
        private bool IsPrimaryHere { get { return ReferenceEquals(_primaryOwner, this); } }

        /// <summary>
        /// 认领主份 —— 先到先得。把**入口实例**存进 AppDomain 当令牌：同一实例重入
        /// （ModuleLoader 把本实例展开多次）仍算主份；另一个程序集来抢 ⇒ 让位。
        /// ⚠️ 兜底必须是 true：AppDomain 万一出问题，宁可两份都跑，也绝不能两份都不干活（mod 全废）。
        /// </summary>
        private bool ClaimPrimary()
        {
            try
            {
                // ⚠️ 认领必须**原子**：锁要用跨程序集共享的对象（各 dll 自己的 static lock 互相不认），
                //    这里锁 AppDomain 域对象本身；否则两个程序集可能同时读到空键、各自认领成功。
                lock (AppDomain.CurrentDomain)
                {
                    object owner = AppDomain.CurrentDomain.GetData(PrimaryGuardKey);
                    if (owner != null) return ReferenceEquals(owner, this);
                    AppDomain.CurrentDomain.SetData(PrimaryGuardKey, this);
                    return true;
                }
            }
            catch { return true; }
        }

        /// <summary>
        /// 已处理过的 GameStarter 引用。OnGameStart 每次开战役/读档都要执行（不能用"只做一次"的守卫），
        /// 这里只挡"同一次会话被重复展开"，避免 Behavior / Model 注册两遍。
        /// </summary>
        private static object _lastGameStarter;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();

            // 【日志出口】本次运行清空重建（幂等；必须在任何一行日志之前）
            MeritModLogFile.Init();

            // 【诊断】本份程序集（loader 双加载排查的唯一判据；副份也要打）
            string asmLocation = "?";
            try { asmLocation = GetType().Assembly.Location; } catch { }
            LogInfo("OnSubModuleLoad：本份程序集 = " + asmLocation);

            // ⚠️ 幂等守卫：同程序集内重复展开（放最前，且**不碰任何状态** —— 重入时把 IsLoaded 捋回 false 会让模组永久报废）
            if (_oneTimeInitDone)
            {
                LogInfo("OnSubModuleLoad 被重复调用，跳过一次性初始化（ModuleLoader 多次展开）");
                return;
            }
            _oneTimeInitDone = true;

            // 【进程级】跨程序集"主份"判据 —— 静态字段看不见另一个程序集
            if (!ClaimPrimary())
            {
                // ⚠️ 让位必须留**永远可见**的日志：否则"没跑"与"跑了没用"在日志里同形
                LogWarn("本份不是主份（另一程序集已接管）⇒ 整体让位：不挂补丁、不注册 Behavior/Model/UI｜本份程序集 = " + asmLocation);
                return;
            }
            _primaryOwner = this;

            // 确认是主份之后才写实例状态
            Instance = this;
            IsLoaded = false;

            // CrashDiag : install global managed-exception hook + ownership verdict.
            //   Position matters: AFTER the idempotent guard (no double install), and as EARLY as possible.
            //   Only captures MANAGED (C#) exceptions; native (C++) crashes have no managed stack (dump only).
            //   Pass null -> auto-resolves to <this dll>/../../logs/ (= Modules\<Mod>\logs\).
            MeritModCrashDiag.Install(null);

            // ⭐【军务台贴图】自备贴图的 TextureProvider 必须**在引擎建表之后、任何 prefab 被解析之前**补登记：
            //   引擎那张「名字 → 类型」表只在模块加载期建一次（WidgetInfo.Refresh），而本 mod 的 dll 由加载器
            //   延后 Assembly.LoadFrom ⇒ 赶不上那一刻；不补登记的后果是**控件整个不画、且发布版零日志**
            //   （症状指纹与实证 ⇒ MeritTextureProviderRegistry 类注释、WorkshopMod 内部经验记录 §十七）。
            try { MeritMod.UI.MeritTextureProviderRegistry.Apply(); }
            catch (Exception exArt) { LogError("军务台贴图：TextureProvider 补登记失败（面板退回原生画布）", exArt); }

            // ⭐  新增：**原生崩溃取证**（顶层异常过滤器 + 小 dump）。
            //   ⚠️ 只装一次、并且**转发**给引擎原来的 filter（CrashDumper 照常工作，不独占）。
            //   ⚠️ 之所以需要它：`AppDomain.UnhandledException` 收不到原生崩溃，而游戏自己的 dump 是 691MB 上传包、玩家拿不到。
            //   ⚠️  全工作区铺开批：类名/文件名统一为 `MeritModNativeCrashGuard`（原 `MeritModNativeCrashGuard` 已删除，避免两套实现分叉）。
            try { MeritModNativeCrashGuard.Install(null); }
            catch (Exception exGuard) { LogError("MeritModNativeCrashGuard.Install 失败（仅少一层取证）", exGuard); }

            // ⭐  新增：崩溃诊断（全局托管异常钩子 + 归属判定）


            LogInfo("===== 模组开始加载 =====");

            // 0. 一次性全量迁移旧版本玩家数据（游戏安装目录 -> 我的文档），复制并删旧，幂等
            try { MeritPaths.MigrateAllLegacyData(); }
            catch (Exception ex) { LogError("旧数据全量迁移失败", ex); }

            // 0.5 战功横幅文案库：**加载期就确保文件存在**（不再等第一次触发战功才懒生成）
            //   ⚠️  维护者实测反馈「没找到文件夹内的修改位置」：原先 19:30 进游戏、19:31:29 首次斩将才生成文件。
            //   必须放在 MeritPaths 迁移之后（那时 NamesDir 才是最终位置）；文件已存在则直接返回，不覆盖玩家改动。
            try { MeritBannerLibrary.EnsureFileExists(); }
            catch (Exception ex) { LogError("战功横幅文案库初始化失败（战斗时仍用内置默认）", ex); }

            // 1. 初始化 Harmony 补丁系统
            try
            {
                HarmonyInstance = new Harmony(ModUniqueId);
                // ⚠️ 不用 `HarmonyInstance.PatchAll(...)`：它**一个补丁类失败就整批中断**。
                //    1.5.7 实测事故：`ClanPartyItemVM.UpdateProperties` 变抽象方法 ⇒ PatchAll 抛
                //    "Abstract methods cannot be prepared" ⇒ 同一批里后面的补丁类、以及后面全部手动
                //    Apply（家族界面切页 / 附庸外交 / 村庄守卫 …）**一起被跳过**，表现为"UI 功能大半静默消失"。
                PatchAllTolerant(HarmonyInstance, Assembly.GetExecutingAssembly());

                // : UI getter guard. Native Common.InvokeWithLog LOGS a throwing binding getter and then RETHROWS,
                // which takes down the whole Gauntlet screen. Guard only MeritMod.* view models; native VMs untouched.
                try { MeritViewModelGuard.Install(HarmonyInstance); }
                catch (Exception exVmGuard) { LogError("MeritViewModelGuard.Install failed (UI getters unguarded)", exVmGuard); }
                //  晚：村庄主权补丁（Village.get_MapFaction / Settlement.get_OwnerClan）**挂载自检**。
                //   只在真挂上时才打"已挂"；没挂上打 ★未挂上★（否则进村仍敌对时日志会误导排查）。
                try { VillageSovereigntyPatchProbe.VerifyMounted(); }
                catch (Exception exSov) { LogError("村庄主权补丁挂载自检失败", exSov); }
                //  晚·十二：大地图号牌刷新补丁（SettlementNameplatesVM.Initialize/OnFinalize）
                //   同样只在真挂上时才打"已挂"；没挂上打 ★未挂上★ 并说明后果（号牌停在红色，功能不受影响）。
                try { VillageNameplateRefresh.VerifyMounted(); }
                catch (Exception exNp) { LogError("号牌刷新补丁挂载自检失败", exNp); }
                // 调试：列出所有被补丁的方法，确认速度补丁是否挂载
                try
                {
                    var patchedMethods = HarmonyInstance.GetPatchedMethods().ToList();
                    var speedPatches = patchedMethods.Where(m => m.Name.Contains("Speed") || m.Name.Contains("CalculateFinal")).ToList();
                    MeritDebug.Log("补丁调试", string.Format("共补丁{0}个方法，速度相关: {1}", patchedMethods.Count,
                        speedPatches.Count > 0 ? string.Join(", ", speedPatches.Select(m => m.DeclaringType?.Name + "." + m.Name)) : "无"));
                    // 检查游戏实际使用的PartySpeedCalculatingModel类型
                    if (Campaign.Current != null && Campaign.Current.Models != null)
                    {
                        var speedModel = Campaign.Current.Models.PartySpeedCalculatingModel;
                        MeritDebug.Log("补丁调试", string.Format("实际速度模型类型: {0}", speedModel?.GetType()?.FullName ?? "null"));
                    }
                }
                catch (Exception ex) { LogError("补丁调试日志失败", ex); }
                // 手动注册家族界面侍从分类Patch（patch ViewModel基类方法）
                try { ClanMembersVMPatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("ClanMembersVMPatch注册失败", ex); }
                // 家族-部队页签“侍从部队”分类补丁
                try { ClanPartiesVMPatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("ClanPartiesVMPatch注册失败", ex); }
                // 家族界面「附庸家族」顶层标签页切页补丁（patch ClanManagementVM.SetSelectedCategory）
                try { ClanScreenVassalTabPatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("ClanScreenVassalTabPatch注册失败", ex); }
                // 附庸外交与生存守卫（拦加入他国 / 拦玩家与附庸遭遇 / 拦附庸家族被销毁）
                try { VassalDiplomacyGuard.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("VassalDiplomacyGuard注册失败", ex); }
                // ⭐ 村庄占领：拦下"占领中那次 Raid"的推进（否则引擎会先跑一帧劫掠再被我们改判）
                try { VillageCaptureBehavior.ApplyPatches(HarmonyInstance); }
                catch (Exception vce) { LogError("村庄归附：挂劫掠推进守卫失败", vce); }
                // 原生改名监听（ 维护者定）：玩家用**原生家族界面**改名时，把新名字回写进我们的档案。
                // ⚠️ 不挂 Hero.SetName 是因为它在**创建英雄**时也会被调（HeroCreator:314/318）——
                //    一次读档几千个英雄就几千次回调，每次都要在几千条档案里找绑定 ⇒ 读档卡顿。
                //    `OnNamingHeroOver` 只在玩家点改名弹窗确认时走，频率极低、范围精确（v1.3/v1.4 签名一致）。
                try { HeroNameWatchPatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("HeroNameWatchPatch注册失败", ex); }
                // 装备变更审计探针（**只读**：Hero.ResetEquipments + RemoveCompanionAction.ApplyInternal）
                // ⚠️  维护者拍板（方案 B）：查「角色透明」前先把"装备有没有被改、被谁改"钉死
                try { MeritHeroProbe.RegisterEquipmentAuditPatches(HarmonyInstance); }
                catch (Exception ex) { LogError("装备变更审计探针注册失败", ex); }
                // 装备守卫（检测 + 修正）：挂在场景 agent 装备的**唯一出口** `Equipment.GetRandomEquipmentElements` 上
                // ⚠️  维护者拍板（方案 A）—— 原生"逐槽随机抽套且无兜底"是"衣服透明偶尔出现"的机制来源
                try { MeritTavernSpawnEquipmentFix.Apply(HarmonyInstance); }
                catch (Exception exTavernFix) { LogError("Tavern spawn equipment fix failed", exTavernFix); }
                try { MeritTavernEquipmentProbe.Apply(HarmonyInstance); }
                catch (Exception exTavernProbe) { LogError("Tavern equipment probe failed", exTavernProbe); }
                try { MeritEquipmentGuard.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("MeritEquipmentGuard注册失败", ex); }
                // 生育兜底：把「孩子出生时装备数据不可用」的硬崩降级成空/默认装备 + 永久日志（不改变正常路径）
                try { MeritChildbirthGuard.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("MeritChildbirthGuard注册失败", ex); }
                // 手动注册海战DLC主线换兵冻结补丁（反射弱引用，未装NavalDLC时内部安全跳过）
                try { NavalStorylineFreezePatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("海战冻结补丁注册失败", ex); }

                // 天气越界守卫（维护者授权）：DefaultMapWeatherModel.GetNodePositionForWeather
                //   对传入坐标零 clamp，直接当数组下标用；任何部队 Position 越界/NaN、或地形尺寸瞬时为 0，
                //   都会让并行行军 tick 查天气时抛 IndexOutOfRangeException 直接崩（真机两处同栈，见 内部交接记录）。
                try { MeritWeatherBoundsGuard.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("天气越界守卫注册失败", ex); }
                // 【驻留英雄被外部路径带回队伍】的看守（ 维护者报的 bug）：挂在唯一官方出口
                // AddHeroToPartyAction.Apply 上（全游戏 11 处调用点全覆盖）⇒ 补做召回收尾，与「对话召回」口径一致
                try { HallStationExternalRecallPatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("驻留外部入队看守注册失败", ex); }
                // 【附庸约束·候选池】附庸家族不参与领地选举占位（ 补齐：旧方案只在最后一刻改派，候选名单上照样占位）
                try { VassalCandidateExcludePatch.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("附庸候选池剔除注册失败", ex); }
                // 【封臣总督】原生每日改派会换掉带队的封臣：只跳过玩家附庸家族，自己核
                try { VassalGovernorService.Apply(HarmonyInstance); }
                catch (Exception ex) { LogError("封臣总督补丁注册失败（带队总督退化为原生任命，其余不受影响）", ex); }
                // 方案A：主数据已写入游戏存档本身（随存档槽天然隔离），不再需要槽名捕获补丁
                // try { SaveSlotPatch.Apply(HarmonyInstance); }
                // catch (Exception ex) { LogError("存档槽补丁注册失败", ex); }
                // 旅行技能空引用防护：侍从独立部队销毁/重建瞬间 Hero.PartyBelongedTo 先变空，
                //   原生 DefaultSkillLevelingManager.OnTravelOnFoot 访问 hero.PartyBelongedTo.Speed 会空引用崩游戏
                try { TravelOnFootGuardPatch.Apply(HarmonyInstance); }
                catch (Exception exTravelGuard) { LogError("旅行技能空引用防护注册失败", exTravelGuard); }

                // 军饷兜底：原生 DefaultPartyWageModel.GetTotalWage 遇坏名册条目空引用时，Finalizer 拦截并安全计算
                try { PartyWageGuardPatch.Apply(HarmonyInstance); }
                catch (Exception exWageGuard) { LogError("军饷兜底补丁注册失败", exWageGuard); }

                LogInfo("Harmony 补丁全部注册完成");
            }
            catch (Exception ex)
            {
                LogError("Harmony 初始化失败", ex);
            }

            // 1.5 老兵头顶标记：**不再往原生名牌工厂注册 provider**（ 实测改道）
            //     ⚠️⚠️ 原因（反编译 + 实测双证）：原生的"个体名牌"层**只在城镇中心 / 酒馆 / 劫狱 / 村庄 /
            //       退隐 / 城镇商人 / 藏身处伏击 / 跟踪 / 伪装** 这些任务里被创建
            //       （`SandBoxMissionViews.cs` 里 `CreateMissionNameMarkerUIHandler` 的调用点），
            //       **野战（OpenBattleMission）与攻城系全都没有它** ⇒ 注册了也不会被收集，
            //       实测日志里连 provider 的初始化都没有、战斗里当然一个标记也没有。
            //     ⇒ 现在改为**自己建一层**：`MeritVeteranMarkerOverlay`（自己 AddLayer + 仍然复用原生
            //       的 `NameMarker` 母本与 `MissionNameMarkerVM`，只是不再依赖原生那层存在）。
            //       注册代码保留在下面供参考，**不要打开**（打开反而会在藏身处伏击这类任务里出现双份标记）。
            // try { MissionNameMarkerFactory.DefaultContext.AddProvider<MeritVeteranMarkerProvider>(); } catch { }

            // 2. 初始化 UI 扩展系统
            try
            {
                // DumpXML 调试已关闭（发布版不需要导出prefab XML）
                try
                {
                    var settings = UIExtenderExSettings.Instance;
                    settings.DumpXML = false;
                }
                catch { }

                // ⚠️ 双保险：Register 被拒时【不抛异常】，只会留下 _runtime == null，
                // 随后 Enable() 必然 MessageUtils.Fail ⇒ Trace.Fail ⇒ Debugger.Break（崩游戏）
                if (UIExtender.GetUIExtenderFor(ModName) != null)
                {
                    LogInfo("UIExtender 已存在同名实例，跳过重复注册（避免 Enable 失败导致崩溃）");
                }
                else
                {
                    _uiExtender = UIExtender.Create(ModName);
                    _uiExtender.Register(Assembly.GetExecutingAssembly());
                    _uiExtender.Enable();
                    LogInfo("UI 扩展系统初始化完成，Mixin与Prefab扩展已全部注册");
                }
            }
            catch (Exception ex)
            {
                LogError("UI 扩展初始化失败", ex);
            }

            IsLoaded = true;
            LogInfo("===== 模组加载流程结束 =====");
        }

        /// <summary>
        /// 进入存档/新游戏时触发
        /// </summary>
        /// <summary>
        /// 逐类挂载 `[HarmonyPatch]` 补丁：**一个类挂不上只丢它一个**，不再整批失败。
        /// ⚠️ 起因见调用处注释（1.5.7 抽象方法事故）；失败的类会逐个点名并说明后果，
        ///    绝不静默 —— 否则"补丁没挂"与"补丁挂了但没生效"在日志里同形。
        /// </summary>
        private static void PatchAllTolerant(Harmony harmony, Assembly assembly)
        {
            int ok = 0;
            int failed = 0;
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = (ex.Types != null) ? Array.FindAll(ex.Types, t => t != null) : new Type[0];
                LogError("读取补丁类时部分类型加载失败（已跳过加载失败的）", ex);
            }
            catch (Exception ex)
            {
                LogError("读取补丁类失败 ⇒ 特性补丁全部未挂", ex);
                return;
            }

            for (int i = 0; i < types.Length; i++)
            {
                Type type = types[i];
                if (type == null) continue;
                try
                {
                    object[] attrs = type.GetCustomAttributes(typeof(HarmonyPatch), true);
                    if (attrs == null || attrs.Length == 0) continue;
                    PatchClassProcessor processor = new PatchClassProcessor(harmony, type);
                    processor.Patch();
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    LogError("补丁类挂载失败（已跳过该类，其余继续）：" + type.FullName, ex);
                }
            }

            LogInfo(string.Format("逐类补丁挂载完成：成功 {0} 个类、失败 {1} 个{2}",
                ok, failed, failed > 0 ? "（失败的类已在上面逐个点名，对应功能不生效）" : ""));
        }

        protected override void OnGameStart(Game game, IGameStarter gameStarterObject)
        {
            base.OnGameStart(game, gameStarterObject);

            // 副份让位（OnSubModuleLoad 已打过让位日志）
            if (!IsPrimaryHere) return;

            if (!IsLoaded)
                return;

            // 【只读探针】地图通知的执行链（ 维护者报的「投票报错」）：
            // 打开王国界面时 KingdomVoteNotificationItemVM.ExecuteAction 抛空引用；这里只打印状态、不改行为
            // ⚠️ 放在 IsLoaded 之后：副份与"没加载成功"时都不该再注册一遍
            try { VoteNotificationProbe.TryApplyLazily(HarmonyInstance); }
            catch (Exception ex) { LogError("通知探针注册失败", ex); }

            // 同一次会话被重复展开时跳过（否则 Behavior / Model 会被注册两遍）
            if (ReferenceEquals(_lastGameStarter, gameStarterObject))
                return;
            _lastGameStarter = gameStarterObject;

            try
            {
                // 注册核心CampaignBehavior（事件监听+存档同步）
                if (gameStarterObject is CampaignGameStarter campaignStarter)
                {
                    campaignStarter.AddBehavior(new MeritCampaignBehavior());
                    campaignStarter.AddBehavior(new SquireDialogCampaignBehavior()); // 侍从专属对话
                    campaignStarter.AddBehavior(new IdentityConvertDialogBehavior()); // 身份转换对话（原生同伴/流浪者 ⇄ 侍从 ⇄ 领主 ⇄ 同伴）
                    campaignStarter.AddBehavior(new VassalEnfeoffDialogBehavior()); // 骑士领分封对话（见习骑士 → 受封建立附庸家族）
                    campaignStarter.AddBehavior(new VassalVillageMenuBehavior()); // 骑士领：村庄菜单标注 + 管理驻军入口（驻军放兵的唯一入口）
                    campaignStarter.AddBehavior(new VassalLordDialogBehavior()); // 附庸领袖对话：调整纳贡 / 查看封地 / 收回封地（「随我出征」已按维护者要求关闭）
                    campaignStarter.AddBehavior(new SquireFollowBehavior()); // 侍从跟随玩家
                    campaignStarter.AddBehavior(new MeritHallMenuBehavior()); // 荣军院：村庄菜单加「改造为荣军院」
                    campaignStarter.AddBehavior(new MeritHallIssueBlocker()); // 荣军院私人头人：禁止被发原生任务
                    campaignStarter.AddBehavior(new MeritIndustryMenuBehavior());
                    campaignStarter.AddBehavior(new MeritHallAdjustMenuBehavior()); // adjust submenu: rename / restore / move // 荣军院产业：村庄菜单加「建造/拆除产业」
                    campaignStarter.AddBehavior(new MeritHideoutHotkeyBehavior());  // 藏兵洞（作弊，MCM 默认关闭）：Alt+P 无限存取兵
                    campaignStarter.AddBehavior(new VillageAllegianceMenuBehavior());  // 村庄归附：武力接管（原生敌对行动）/ 解除归附
                    campaignStarter.AddBehavior(new VillageCaptureBehavior());         // 村庄归附：接管落账（劫掠完成 / 打完才算你的）
            campaignStarter.AddBehavior(new VillageGarrisonMenuBehavior());    // 普通村驻军的「管理村庄驻军（k/上限）」入口（ 晚·十四）
            campaignStarter.AddBehavior(new VillageEscortMenuBehavior());      // 普通村护民队的「管理护民队（k/上限）」入口
            campaignStarter.AddBehavior(new VillageRebuildMenuBehavior());     // 村庄扩展：被焚毁村庄的「重建」入口（花 1W 金币，走官方状态恢复）
                    campaignStarter.AddBehavior(new MeritHallVillageOutputCopyBehavior()); // 荣军院：村庄原生产出时往贮藏处再复制一份（村民那份照旧不动）
                    campaignStarter.AddBehavior(new MeritHallEscortDispatchBehavior()); // 护民队外派：村民队伍出村拨兵护航、回村回收（荣军院 + 普通村， 恢复）
            // 制式亲兵团：大地图行路成长（每 4 小时一次，只处理玩家主队亲兵）
            campaignStarter.AddBehavior(new MeritMod.Retainer.RetainerTravelCampaignBehavior());
                    // 侍从AI模型：用自定义模型替换原生 Campaign.Current.Models.MobilePartyAIModel，
                    // 使侍从接入原生决策链（导航能力过滤 / 真实战力评估 / 侵略性 / 逃跑仲裁 / 领地清剿）。
                    campaignStarter.AddModel<MobilePartyAIModel>(new MeritMobilePartyAIModel());
                    // 以下三个模型替换原先的 Harmony 补丁：部队上限 / 位阶规模 / 侍从军饷
                    campaignStarter.AddModel<ClanTierModel>(new MeritClanTierModel());
                    campaignStarter.AddModel<PartySizeLimitModel>(new MeritPartySizeLimitModel());
                    campaignStarter.AddModel<PartyWageModel>(new MeritPartyWageModel());
                    // 制式亲兵团：亲兵通用模板（merit_retainer）返回 7 级（原版 UI 图标已认到 7 级）；其余仍走链式转发。
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.CharacterStatsModel>(
                        new MeritMod.Retainer.MeritCharacterStatsModel());
                    // 制式亲兵团：坐镇强度（方案 20261228 §4.1 / §6 步 2）
                    // MilitaryPowerModel：merit_retainer 的 GetTroopPower 乘亲兵战力系数（非模拟上下文用池平均）。
                    // CombatSimulationModel：玩家坐镇每次命中按本次绑定档案乘 (C_att/C_def)^0.7。
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.MilitaryPowerModel>(
                        new MeritMod.Retainer.MeritMilitaryPowerModel());
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.CombatSimulationModel>(
                        new MeritMod.Retainer.MeritCombatSimulationModel());
                    // 荣军院贵族头人的军事增益（本村志愿兵产出概率）
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.VolunteerModel>(
                        new MeritVolunteerModel());
                    // 模块H：荣军院驻军的粮草由荣军院贮藏处统一扣，不让原生按「部队自己的背包」那套算。
                    // ⚠️ 原生 DoesPartyConsumeFood 的排除名单只有 garrison/caravan/bandit/militia/patrol，
                    //    **没有 IsCustomParty** ⇒ 不拦的话驻军会被判 IsStarving 而**每天饿伤减员**。
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.MobilePartyFoodConsumptionModel>(
                        new MeritMobilePartyFoodConsumptionModel());
                    // 酒馆收入：接进家族财务明细（大地图金额汇总），按村庄户数 + 驻留头人加成
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.ClanFinanceModel>(
                        new MeritClanFinanceModel());
                    // 忠诚度修正：荣军院的「驻军 + 护民队」每 100 人给所属城镇/城堡 +1 忠诚度（合计封顶 +6）。
                    // ⚠️ 走模型接管而非 Harmony：管理城镇 / 管理城堡面板共用 TownManagementVM，
                    //    它读的就是 SettlementLoyaltyModel.CalculateLoyaltyChange ⇒ 明细自动多一行。
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.SettlementLoyaltyModel>(
                        new MeritSettlementLoyaltyModel());
                    // 乐师岗位：荣军院所在村庄每天多长「2 户」（走 SettlementProsperityModel.CalculateHearthChange）。
                    // ⚠️ 走模型而非自己 `Hearth += 2`：原生每日就是 `Hearth += HearthChange`，且村庄界面读的是
                    //    `HearthChangeExplanation` ⇒ 模型里 Add 一行，数值真进结算、界面上也能看见这一行。
                    campaignStarter.AddModel<TaleWorlds.CampaignSystem.ComponentInterfaces.SettlementProsperityModel>(
                        new MeritVillageHearthModel());
                    // 注：荣军院**不再**替换遭遇菜单（原 MeritEncounterGameMenuModel 已归档到 _废弃功能\02_）。
                    //     现行走 B 方案——荣军院直接进原生 village 菜单，只在其上追加专属选项并改写文案，
                    //     这样原生村庄的招募 / 补给等功能全部天然保留（详见 MeritHallMenuBehavior.cs）。
                }

                // 战团大地图名牌补丁：延迟到 GameStart（GameTexts 已就绪）再挂，避免 OnSubModuleLoad 期触发 CampaignUIHelper..cctor() 崩溃
                try { WarbandNameplatePatch.Apply(HarmonyInstance); }
                catch (Exception wex) { LogError("WarbandNameplatePatch注册失败", wex); }

                InformationManager.DisplayMessage(
                    new InformationMessage(string.Format("[{0} v{1} ]荣誉系统已加载", ModName, ModVersion), Colors.Green)
                );
                LogInfo("游戏会话启动，模组已在游戏内生效");
            }
            catch (Exception ex)
            {
                LogError("游戏启动阶段模组初始化失败", ex);
            }
        }

        /// <summary>
        /// 注册自定义 MissionBehavior 的正确窗口。
        /// 引擎 Mission.AfterStart 时序：先对所有SubModule调 OnBeforeMissionBehaviorInitialize（此处注册）→
        /// 对【当时已注册】的behavior统一调 OnBehaviorInitialize → 之后才调 OnMissionBehaviorInitialize（太晚，其后加入的behavior收不到OnBehaviorInitialize）。
        /// 因此必须在 Before 阶段 AddMissionBehavior。
        /// </summary>
        public override void OnBeforeMissionBehaviorInitialize(Mission mission)
        {
            base.OnBeforeMissionBehaviorInitialize(mission);

            if (!IsPrimaryHere) return;   // 副份让位（否则 MissionBehavior 注册两套）

            try
            {
                if (mission == null) return;
                MeritDebug.Log("Mission挂载探针", string.Format("OnBeforeMissionBehaviorInitialize Add: Field={0}, Siege={1}, Sally={2}, Naval={3}",
                    mission.IsFieldBattle, mission.IsSiegeBattle, mission.IsSallyOutBattle, mission.IsNavalBattle));

                // 注册荣誉系统MissionBehavior（运行时事件自行判断战斗场景，初始化不再硬挡战斗类型）
                mission.AddMissionBehavior(new MeritMissionBehavior());
                // 战斗职位光环：老兵按战斗职位给半径内友军加成（属性写入走 Postfix Agent.UpdateAgentStats，
                // 由本行为在 OnBehaviorInitialize 挂、战后精确卸 —— 绝不在模块加载期挂引擎热方法）
                mission.AddMissionBehavior(new MeritCombatRoleAuraBehavior());
                // 制式亲兵团：实战命中涨熟练度 + OnAgentBuild 唤醒绑定（不替换原版技能管理器）
                mission.AddMissionBehavior(new MeritMod.Retainer.RetainerGrowthMissionBehavior());
            }
            catch (Exception ex)
            {
                LogError("注册MissionBehavior失败", ex);
            }
        }

        /// <summary>
        /// 保留空实现：注册已前移到 OnBeforeMissionBehaviorInitialize；此处不能再 Add，否则会重复注册且错过初始化。
        /// </summary>
        public override void OnMissionBehaviorInitialize(Mission mission)
        {
            base.OnMissionBehaviorInitialize(mission);
        }

        /// <summary>
        /// 每帧游戏主线程调用
        /// </summary>
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);

            if (!IsPrimaryHere) return;   // 副份不驱动面板与每帧服务

            // 亲兵模板“随机代表”装备预览（每 2 秒节流，只在装备/档案变化时刷新）
            try { MeritMod.Retainer.RetainerDisplayEquipmentService.Tick(dt); } catch (Exception exRetPreview) { LogError("亲兵预览 Tick 异常", exRetPreview); }

            // 批量服务：批量晋升队列（每帧只处理 1 个，见 MeritBatchService 类注释）
            try { MeritBatchService.Tick(); } catch (Exception ex) { LogError("批量服务 Tick 异常", ex); }

            TryAttachSettlementPatrolRangeView();
            TryAttachKingdomLabelView();

            try { MeritMod.UI.MeritHubHotkey.Tick(); } catch (Exception ex) { LogError("军务台热键 Tick 异常", ex); }
            try { MeritMod.UI.MeritPanelScreenHost.Tick(); } catch (Exception exFsHost) { LogError("全屏面板宿主 Tick 异常", exFsHost); }

            bool childWasOpen = MeritHubPanelManager.HasOpenChild();
            bool inquiry = TaleWorlds.Library.InformationManager.IsAnyInquiryActive();
            bool pref = SquireRecruitPrefPanelManager.IsOpen;
            bool picker = SquirePickerPanelManager.IsOpen;
            bool command = SquireCommandPanelManager.IsOpen;
            SquireCommandPanelManager.TickOverlay(inquiry || pref || picker);
            if (!inquiry)
            {
                if (picker)
                {
                    if (TaleWorlds.InputSystem.Input.IsKeyPressed(TaleWorlds.InputSystem.InputKey.Escape))
                        SquirePickerPanelManager.HandleEscape();
                }
                else if (pref)
                {
                    if (TaleWorlds.InputSystem.Input.IsKeyPressed(TaleWorlds.InputSystem.InputKey.Escape))
                    {
                        SquireRecruitPrefPanelManager.Close();
                        SquireCommandPanelManager.RefreshView();
                        SquireCommandPanelManager.RestoreFocus();
                    }
                }
                else if (command)
                {
                    if (TaleWorlds.InputSystem.Input.IsKeyPressed(TaleWorlds.InputSystem.InputKey.Escape))
                        SquireCommandPanelManager.HandleEscape();
                }
                else if (MeritCombatRolePanelManager.IsOpen) MeritCombatRolePanelManager.Tick(dt);
                else if (SquireArchivePanelManager.IsOpen) SquireArchivePanelManager.Tick(dt);
                else if (HeroMeritPanelManager.IsOpen) HeroMeritPanelManager.Tick(dt);
                else if (TerritoryPanelManager.IsOpen) TerritoryPanelManager.Tick(dt, !inquiry);
                else if (MeritPanelManager.IsOpen) MeritPanelManager.Tick(dt);
                else if (MeritArmoryPanelManager.IsOpen) MeritArmoryPanelManager.Tick(dt);
            }
            MeritHubPanelManager.Tick(dt, childWasOpen, !inquiry && !childWasOpen);

            // 【押送车队】状态机：每帧调用、内部节流 1 秒。
            // 负责「去程跟人 / 抵达交付 / 返航并队拆队」三件事；读档后靠它把 AI 指令补回去（自愈）。
            MeritMod.Core.MeritConvoyService.Tick(dt);

            // 【送兵队】状态机：每帧调用、内部节流 1 秒。
            // 负责「等玩家装兵 / 放行出发 / 到村并入目标部队并解散」；不依赖原生界面关闭回调。
            MeritMod.Core.MeritTroopDeliveryService.Tick(dt);
        }

        private static void TryAttachKingdomLabelView()
        {
            try
            {
                MapScreen screen = MapScreen.Instance;
                if (screen == null || screen.GetMapView<MeritMapKingdomLabelMapView>() != null)
                    return;
                screen.AddMapView<MeritMapKingdomLabelMapView>();
                LogInfo("[地图范围] 已挂载王国名称标签视图");
            }
            catch (Exception ex)
            {
                LogError("[地图范围] 挂载王国名称标签失败", ex);
            }
        }

        private static void TryAttachSettlementPatrolRangeView()
        {
            try
            {
                MapScreen screen = MapScreen.Instance;
                if (screen == null || screen.GetMapView<SettlementPatrolRangeMapView>() != null)
                    return;
                screen.AddMapView<SettlementPatrolRangeMapView>();
                LogInfo("[地图范围] 已挂载定居点名义巡逻范围视图");
            }
            catch (Exception ex)
            {
                LogError("[地图范围] 挂载视图失败", ex);
            }
        }

        /// <summary>
        /// 模组卸载时执行，按初始化反向顺序清理所有资源
        /// </summary>
        protected override void OnSubModuleUnloaded()
        {
            base.OnSubModuleUnloaded();

            // ⚠️ 副份不许卸：否则会 UnpatchAll 掉主份的补丁、Disable 掉主份的 UI 扩展
            if (!IsPrimaryHere) return;

            // 允许下次加载重新做一次性初始化
            _oneTimeInitDone = false;
            _lastGameStarter = null;

            // 侍从每帧驱动持有的实例引用（静态字段不随会话重置，必须清）
            try { SquireFollowBehavior.ClearInstance(); } catch { }

            LogInfo("开始卸载模组，清理所有资源");

            // 1. 先禁用并释放 UI 扩展资源
            if (_uiExtender != null)
            {
                try
                {
                    _uiExtender.Disable();
                    _uiExtender = null;
                    LogInfo("UI 扩展资源已释放");
                }
                catch (Exception ex)
                {
                    LogError("UI 扩展资源释放失败", ex);
                }
            }

            // 2. 清理 Harmony 所有补丁
            if (HarmonyInstance != null)
            {
                try
                {
                    HarmonyInstance.UnpatchAll(ModUniqueId);
                    HarmonyInstance = null;
                    LogInfo("Harmony 补丁已全部卸载");
                }
                catch (Exception ex)
                {
                    LogError("Harmony 补丁卸载失败", ex);
                }
            }

            // 3. 清理单例与全局状态
            IsLoaded = false;
            Instance = null;

            // ⚠️ 清键必须放最后：先清键会让另一份立刻认领并挂补丁，随后我们 Unpatch 就卸到它头上
            _primaryOwner = null;
            try { AppDomain.CurrentDomain.SetData(PrimaryGuardKey, null); } catch { }

            LogInfo("模组已完全卸载，所有资源已清理");
        }
        #endregion

        #region 公共日志工具
        /// <summary>
        /// 输出信息级日志，统一前缀与格式
        /// </summary>
        public static void LogInfo(string message)
        {
            MeritModLogFile.WriteInfo($"[{ModName} v{ModVersion}] {message}");
        }

        /// <summary>
        /// 调试档（受 MCM「基础功能/开发者选项 → 调试日志总开关」控制）：**只进本 mod 的日志文件**，
        /// **不进游戏运行日志**。`MeritDebug.Log` / `DumpState` 的调试输出都走这里
        /// ⇒ rgl_log 不再被调试日志刷屏（ 维护者定案）。
        /// </summary>
        public static void LogTrace(string message)
        {
            MeritModLogFile.WriteTrace($"[{ModName} v{ModVersion}] {message}");
        }

        /// <summary>
        /// 警告级：**永远输出**（本文件 + 游戏运行日志）。
        /// 用于降级 / 让位 / 被拦 / 失败路径等"值得注意但不致命"的情况。
        /// </summary>
        public static void LogWarn(string message)
        {
            MeritModLogFile.WriteWarn($"[{ModName} v{ModVersion}] {message}");
        }

        /// <summary>
        /// 输出错误级日志，自动打印完整异常链与堆栈
        /// </summary>
        public static void LogError(string message, Exception ex)
        {
            // ⚠️ ：**必须先判空**。玩家真机日志里出现过
            //   `NullReferenceException | at MeritMod.MeritModSubModule.LogError(String message, Exception ex)`
            //   —— 有调用点把 null 当异常传进来，于是「打错误日志」这一步自己炸了。
            //   错误日志是取证链的最后一环，**不许它自己成为事故**。
            if (ex == null)
            {
                MeritModLogFile.WriteError($"[{ModName} v{ModVersion}] [错误] {message}（异常对象为 null，调用方未提供堆栈）");
                return;
            }

            MeritModLogFile.WriteError($"[{ModName} v{ModVersion}] [错误] {message}: {ex.Message}");
            MeritModLogFile.WriteError($"异常堆栈: {ex.StackTrace}");

            if (ex.InnerException != null)
            {
                MeritModLogFile.WriteError($"内部异常: {ex.InnerException.Message}");
                MeritModLogFile.WriteError($"内部异常堆栈: {ex.InnerException.StackTrace}");
            }
        }
        #endregion
    }
}
