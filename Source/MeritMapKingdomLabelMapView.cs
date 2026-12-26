using System;
using System.Collections.Generic;
using SandBox.View.Map;
using SandBox.GauntletUI.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using TaleWorlds.Engine.GauntletUI;

namespace MeritMod
{
    public sealed class MeritMapKingdomLabelMapView : MapView
    {
        private sealed class LabelTarget
        {
            public Kingdom Kingdom;
            public Vec2 Position;
            public MeritMapKingdomLabelItemVM Item;
        }

        private sealed class RegionSite
        {
            public Kingdom Kingdom;
            public Vec2 Position;
        }

        /// <summary>
        /// 锚点候选点与**本国定居点**的最小距离（平方）—— 避免名字压在城镇自己的名牌上。
        /// 5 个地图单位。
        /// </summary>
        private const float MinDistFromOwnSiteSq = 25f;

        private GauntletLayer _layer;
        private GauntletMovieIdentifier _movie;
        private MeritMapKingdomLabelVM _vm;
        private readonly List<LabelTarget> _targets = new List<LabelTarget>();
        private bool _built;
        private int _lastDisplayStage = -1;
        private float _ownershipCheckElapsed;
        private string _ownershipSnapshot;
        private int _buildRevision;
        private float _projectionLogElapsed;
        private bool _logProjection;

        protected override void CreateLayout()
        {
            _vm = new MeritMapKingdomLabelVM();
            GauntletMapBasicView basicView = MapScreen == null ? null : MapScreen.GetMapView<GauntletMapBasicView>();
            _layer = basicView == null ? null : basicView.GauntletNameplateLayer;
            if (_layer == null)
            {
                MeritModSubModule.LogWarn("[地图范围] 国家名称未能接入原生名称牌层，标签视图暂不显示");
                return;
            }
            _movie = _layer.LoadMovie("MeritMapKingdomLabel", _vm);
        }

        protected override void OnMapScreenUpdate(float dt)
        {
            if (Campaign.Current == null || _vm == null) return;
            _ownershipCheckElapsed += dt;
            // 每 3 秒至多检查一次：全定居点快照 + 字符串拼接，没必要每秒跑（地图标签不需要秒级响应）
            if (_ownershipSnapshot == null || _ownershipCheckElapsed >= 3f)
            {
                _ownershipCheckElapsed = 0f;
                string snapshot = SettlementPatrolRangeMapView.CaptureOwnershipSnapshot();
                if (!string.Equals(snapshot, _ownershipSnapshot, StringComparison.Ordinal))
                {
                    bool changed = _ownershipSnapshot != null;
                    _ownershipSnapshot = snapshot;
                    foreach (LabelTarget target in _targets) target.Item.OnFinalize();
                    _targets.Clear();
                    _vm.Labels.Clear();
                    _built = false;
                    _lastDisplayStage = -1;
                    _projectionLogElapsed = 5f;
                    if (changed)
                        MeritModSubModule.LogInfo("[地图范围] 归属快照变化：名称目标已清空，将按当前归属重建锚点");
                }
            }
            if (!_built)
                BuildTargets();
            _projectionLogElapsed += dt;
            _logProjection = _projectionLogElapsed >= 5f;
            UpdateLabels();
        }

        protected override void OnMapConversationStart()
        {
            base.OnMapConversationStart();
            if (_layer != null)
                ScreenManager.SetSuspendLayer(_layer, true);
        }

        protected override void OnMapConversationOver()
        {
            base.OnMapConversationOver();
            if (_layer != null)
                ScreenManager.SetSuspendLayer(_layer, false);
        }

        protected override void OnFinalize()
        {
            if (_layer != null && _movie != null)
            {
                _layer.ReleaseMovie(_movie);
                _movie = null;
            }
            _layer = null;
            if (_vm != null)
            {
                _vm.OnFinalize();
                _vm = null;
            }
            base.OnFinalize();
        }

        private void BuildTargets()
        {
            if (Campaign.Current == null)
                return;
            var kingdomSites = new Dictionary<Kingdom, List<Vec2>>();
            var allSites = new List<RegionSite>();
            foreach (Settlement settlement in Settlement.All)
            {
                if (settlement == null || settlement.IsHideout || !settlement.Position.IsOnLand || (!settlement.IsTown && !settlement.IsCastle && !settlement.IsVillage))
                    continue;
                Kingdom kingdom = settlement.OwnerClan == null ? null : settlement.OwnerClan.Kingdom;
                Vec2 position = settlement.Position.ToVec2();
                // 边界/填色会给独立家族领地画中立区域；名称归属校验也必须计入这些站点。
                // 只是不为中立站点创建「王国名」，不能把它们从最近站点竞争里删掉。
                allSites.Add(new RegionSite { Kingdom = kingdom, Position = position });
                if (kingdom == null)
                    continue;
                List<Vec2> positions;
                if (!kingdomSites.TryGetValue(kingdom, out positions))
                {
                    positions = new List<Vec2>();
                    kingdomSites.Add(kingdom, positions);
                }
                positions.Add(position);
            }
            foreach (KeyValuePair<Kingdom, List<Vec2>> pair in kingdomSites)
            {
                Vec2 position = FindLargestRegionInteriorPoint(pair.Key, pair.Value, allSites);
                var item = new MeritMapKingdomLabelItemVM();
                item.LabelText = pair.Key.InformalName == null ? pair.Key.Name.ToString() : pair.Key.InformalName.ToString();
                item.LabelColor = ToLabelColor(pair.Key.PrimaryBannerColor);
                _vm.Labels.Add(item);
                _targets.Add(new LabelTarget { Kingdom = pair.Key, Position = position, Item = item });
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 国家名称锚点：王国={0}，坐标=({1:0.0},{2:0.0})，可通行={3}，本国王国最近定居点距离={4:0.0}，外部派系最近定居点距离={5:0.0}",
                    pair.Key.StringId, position.x, position.y, IsPassableLand(position),
                    Math.Sqrt(DistanceToNearestSite(position, pair.Value)),
                    Math.Sqrt(DistanceToForeignSite(position, pair.Key, allSites))));
            }
            _built = true;
            _buildRevision++;
            MeritModSubModule.LogInfo(string.Format(
                "[地图范围] 王国名称重建完成：修订={0}，标签={1}，定位=无夹紧像素覆盖层",
                _buildRevision, _targets.Count));
        }

        // ⛔ ：原来这里有一段「在地面上画 3D 亮黄圆盘 + 光柱」的 `CreateCenterMarker` / `AddPillar`，
        //   **已整体删除** —— 维护者实测「因为地形问题容易被遮盖」。
        //   3D 实体参与深度测试 ⇒ 斜视角下会被山体/丘陵挡住；改成在**标签 prefab** 里画一个
        //   亮黄十字准星（Gauntlet UI 覆盖层，渲染在 3D 场景**之后** ⇒ 永远不被地形遮挡）。
        //   ⚠️ 不要把 3D 版加回来，除非先解决"如何关闭该实体的深度测试"
        //     （已查证：`MBDebug.RenderDebugSphere(depthCheck:false)` 被 `[Conditional("_RGL_KEEP_ASSERTS")]`
        //      整个编译掉、本工程没定义该宏；`Material.AddMaterialShaderFlag` 在反编译源码里查不到"关深度测试"
        //      的标志名 ⇒ 按纪律不许猜名字）。

        /// <summary>
        /// 找王国的「名字锚点」。
        ///
        /// ⚠️⚠️  **重写**（由运行日志实证驱动，不是拍脑袋）：
        ///   旧算法 = **最大化「到外国最近定居点的距离」**（`DistanceToForeignSite`）——
        ///   它一路往国土最深处钻，而**没有任何一项把它拉向本国定居点** ⇒ 实测 9 个王国里 5 个出问题：
        ///     · 落点在**不可通行**地形上（日志 `可通行=False`）；
        ///     · 距本国最近定居点 **59～96** 个地图单位，而正常那 4 个只有 **6～19**。
        ///     正常：`empire` 12.7 / `khuzait` 6.1 / `empire_w` 7.3 / `nord` 19.1（全部 `可通行=True`）
        ///     异常：`empire_s` 59.4 / `vlandia` 67.7 / `aserai` 95.8 / `battania` 86.7（全部 `可通行=False`）
        ///
        ///   新算法 = **取本国定居点形心，再在"落在本国区域内"的格点里挑【离形心最近】的那个**，
        ///   并且**优先可通行陆地**（有可通行候选就绝不选不可通行的）。
        ///   形心 = 国土"重心"，这才是玩家直觉里的「国家中心」。
        /// </summary>
        private static Vec2 FindLargestRegionInteriorPoint(Kingdom kingdom, List<Vec2> sites, List<RegionSite> allSites)
        {
            // ① 本国定居点形心
            Vec2 centroid = Vec2.Zero;
            for (int i = 0; i < sites.Count; i++) centroid += sites[i];
            centroid = centroid / (float)sites.Count;

            Vec2 min = sites[0];
            Vec2 max = sites[0];
            for (int i = 1; i < sites.Count; i++)
            {
                min.x = Math.Min(min.x, sites[i].x);
                min.y = Math.Min(min.y, sites[i].y);
                max.x = Math.Max(max.x, sites[i].x);
                max.y = Math.Max(max.y, sites[i].y);
            }

            const int steps = 40;                    // 比旧版细（24 → 40），让"离形心最近"更精确
            Vec2 bestPassable = centroid;
            float bestPassableD = float.MaxValue;
            bool hasPassable = false;
            Vec2 bestAny = centroid;
            float bestAnyD = float.MaxValue;
            bool hasAny = false;

            // 两遍：第一遍避开"压在自家城镇名字上"的点；若一个可通行候选都没找到，第二遍放开该限制再找
            for (int pass = 0; pass < 2; pass++)
            {
                bool avoidOwnSettlement = (pass == 0);

                for (int y = 0; y <= steps; y++)
                {
                    for (int x = 0; x <= steps; x++)
                    {
                        Vec2 candidate = new Vec2(min.x + (max.x - min.x) * x / steps,
                                                  min.y + (max.y - min.y) * y / steps);

                        // 硬判据：必须落在**本国**区域内（最近的定居点属于本国）
                        if (!IsInsideKingdomCell(candidate, kingdom, allSites)) continue;

                        // 软判据：别贴着自家定居点（免得与城镇自己的名牌重叠）
                        if (avoidOwnSettlement && DistanceToNearestSite(candidate, sites) < MinDistFromOwnSiteSq)
                            continue;

                        float d = DistSq(candidate, centroid);

                        if (d < bestAnyD) { bestAnyD = d; bestAny = candidate; hasAny = true; }

                        if (IsPassableLand(candidate) && d < bestPassableD)
                        {
                            bestPassableD = d;
                            bestPassable = candidate;
                            hasPassable = true;
                        }
                    }
                }

                if (hasPassable) break;              // 已经找到可通行落点 ⇒ 不必放开限制
            }

            if (hasPassable)
            {
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 锚点选定：{0} → ({1:0.0},{2:0.0})，离形心 {3:0.0}，离本国最近定居点 {4:0.0}（可通行）",
                    kingdom.StringId, bestPassable.x, bestPassable.y,
                    Math.Sqrt(bestPassableD),
                    Math.Sqrt(DistanceToNearestSite(bestPassable, sites))));
                return bestPassable;
            }

            if (hasAny)
            {
                MeritModSubModule.LogWarn(string.Format(
                    "[地图范围] 锚点降级：{0} 区域内**找不到可通行落点** ⇒ 退回离形心最近的点 ({1:0.0},{2:0.0})",
                    kingdom.StringId, bestAny.x, bestAny.y));
                return bestAny;
            }

            MeritModSubModule.LogWarn(string.Format(
                "[地图范围] 国家名称无落在本王国区域内的候选点，已回退到本国定居点形心：{0}", kingdom.StringId));
            return centroid;
        }

        private static float DistSq(Vec2 a, Vec2 b)
        {
            float dx = a.x - b.x;
            float dy = a.y - b.y;
            return dx * dx + dy * dy;
        }

        private static bool IsInsideKingdomCell(Vec2 point, Kingdom kingdom, List<RegionSite> allSites)        {
            float own = float.MaxValue;
            float foreign = float.MaxValue;
            foreach (RegionSite site in allSites)
            {
                float dx = point.x - site.Position.x;
                float dy = point.y - site.Position.y;
                float distance = dx * dx + dy * dy;
                if (site.Kingdom == kingdom) own = Math.Min(own, distance);
                else foreign = Math.Min(foreign, distance);
            }
            return own <= foreign;
        }

        private static float DistanceToForeignSite(Vec2 point, Kingdom kingdom, List<RegionSite> allSites)
        {
            float nearest = float.MaxValue;
            foreach (RegionSite site in allSites)
            {
                if (site.Kingdom == kingdom) continue;
                float dx = point.x - site.Position.x;
                float dy = point.y - site.Position.y;
                float distance = dx * dx + dy * dy;
                if (distance < nearest) nearest = distance;
            }
            return nearest;
        }

        private static bool IsPassableLand(Vec2 position)
        {
            if (Campaign.Current == null || Campaign.Current.MapSceneWrapper == null)
                return false;
            CampaignVec2 point = new CampaignVec2(position, true);
            return point.IsValid();
        }

        private static float DistanceToNearestSite(Vec2 point, List<Vec2> sites)
        {
            float nearest = float.MaxValue;
            foreach (Vec2 site in sites)
            {
                float dx = point.x - site.x;
                float dy = point.y - site.y;
                float distance = dx * dx + dy * dy;
                if (distance < nearest) nearest = distance;
            }
            return nearest;
        }

        private static Color ToLabelColor(uint color)
        {
            return new Color(((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f, (color & 255) / 255f, 1f);
        }

        private void UpdateLabels()
        {
            MeritModSettings settings = MeritModSettings.Instance;
            // ⭐  维护者定案：MCM「大地图显示区域划分」= 整个视图的总开关（不再只管国家名称）。
            //   `settings == null` 暂时读不到配置时**保持显示**（与 `SettlementPatrolRangeMapView` 同口径）。
            bool masterOn = settings == null || settings.MapKingdomLabelsEnabled;
            if (!masterOn)
            {
                foreach (LabelTarget target in _targets)
                {
                    target.Item.IsVisible = false;
                    target.Item.PositionX = -5000f;
                    target.Item.PositionY = -5000f;
                    target.Item.PositionW = -1f;
                    target.Item.Alpha = 0f;
                }
                return;
            }
            MapScreen screen = MapScreen;
            if (screen == null || !screen.IsReady || screen.MapCameraView == null || screen.MapCameraView.Camera == null || _vm == null)
                return;
            float distance = screen.MapCameraView.CameraDistance;
            int stage = distance < 150f ? 0 : (distance < 350f ? 1 : 2);
            if (stage != _lastDisplayStage)
            {
                _lastDisplayStage = stage;
                MeritModSubModule.LogInfo(string.Format("[地图范围] 标签阶段切换：阶段={0}，距离={1:0.0}，目标数={2}", stage, distance, _targets.Count));
            }
            float alpha = stage >= 2 ? 1f : 0f;
            if (alpha <= 0.001f)
            {
                foreach (LabelTarget target in _targets)
                {
                    target.Item.IsVisible = false;
                    target.Item.PositionX = -5000f;
                    target.Item.PositionY = -5000f;
                    target.Item.PositionW = -1f;
                }
                return;
            }
            IMapScene mapScene = Campaign.Current == null ? null : Campaign.Current.MapSceneWrapper;
            if (mapScene == null) return;
            foreach (LabelTarget target in _targets)
            {
                float height = 0f;
                CampaignVec2 point = new CampaignVec2(target.Position, true);
                bool heightFound = mapScene.GetHeightAtPoint(in point, ref height);
                if (!heightFound)
                {
                    Vec3 normal;
                    mapScene.GetTerrainHeightAndNormal(target.Position, out height, out normal);
                }
                Vec3 world = new Vec3(target.Position.x, target.Position.y, Math.Max(height, 0f) + 0.5f);
                float x = -5000f;
                float y = -5000f;
                float w = -1f;
                MBWindowManager.WorldToScreenInsideUsableArea(screen.MapCameraView.Camera, world, ref x, ref y, ref w);
                float viewportWidth = TaleWorlds.Engine.Screen.RealScreenResolutionWidth * ScreenManager.UsableArea.X;
                float viewportHeight = TaleWorlds.Engine.Screen.RealScreenResolutionHeight * ScreenManager.UsableArea.Y;
                target.Item.IsVisible = w > 0f && !float.IsNaN(x) && !float.IsNaN(y)
                    && !float.IsInfinity(x) && !float.IsInfinity(y)
                    && x >= 0f && x <= viewportWidth && y >= 0f && y <= viewportHeight;
                if (_logProjection)
                    MeritModSubModule.LogInfo(string.Format(
                        "[地图范围] 名称投影：王国={0}，修订={1}，世界=({2:0.0},{3:0.0},{4:0.0})，屏幕=({5:0.0},{6:0.0})，W={7:0.0}，可用区=({8:0},{9:0})，显示={10}，取高成功={11}，夹紧=False",
                        target.Kingdom.StringId, _buildRevision, world.x, world.y, world.z,
                        x, y, w, viewportWidth, viewportHeight, target.Item.IsVisible, heightFound));
                target.Item.PositionX = target.Item.IsVisible ? x : -5000f;
                target.Item.PositionY = target.Item.IsVisible ? y : -5000f;
                target.Item.PositionW = target.Item.IsVisible ? w : -1f;
                target.Item.Alpha = alpha;
            }
            if (_logProjection) _projectionLogElapsed = 0f;
        }
    }
}
