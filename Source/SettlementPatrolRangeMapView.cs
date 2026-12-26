using System;
using System.Collections.Generic;
using SandBox;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// 大地图**王国区域划分**：王国边界使用双线 + Voronoi 纯色填色（MCM「大地图显示区域划分」总开关）。
    ///
    /// ⚠️ **（维护者授权）删除**：原来还有一层「鼠标悬停地面 ⇒ 高亮最近定居点的 Voronoi 区域」，
    ///   自  起**在游戏里根本没显示出来**、一直是无调用者的死代码。
    ///   已整块搬进 `_废弃功能\07_地图悬停高亮_UpdateHover.cs`（逐字留档，含恢复步骤），
    ///   本类现在**只剩边界与填色**。
    /// </summary>
    public sealed class SettlementPatrolRangeMapView : MapView
    {
        private sealed class Site
        {
            public Settlement Settlement;
            public Vec2 Position;
            public string FactionId;
            public uint Color;
        }

        private sealed class BoundarySegment
        {
            public Vec2 Start;
            public Vec2 End;
            public uint ColorA;
            public uint ColorB;
            public Vec2 SiteA;
            public Vec2 SiteB;
            public bool IsKingdomBoundary;
            public readonly List<GameEntity> Entities = new List<GameEntity>();
        }

        private readonly List<GameEntity> _boundaryEntities = new List<GameEntity>();
        private readonly List<GameEntity> _fillEntities = new List<GameEntity>();
        private readonly List<BoundarySegment> _boundarySegments = new List<BoundarySegment>();

        // ⭐  维护者定案：填色**高度与透明度改为代码常量**（原两个 MCM 滑块已删除 ——
        //   它们改了必须重启才生效，"没有便捷性"）。要调数值直接改这两个常量。
        /// <summary>第三阶段王国填色相对地面的高度（维护者  定：5）</summary>
        public const float FillHeight = 5f;

        /// <summary>第三阶段王国填色透明度（1 = 不透明纯色块）</summary>
        public const float FillAlpha = 1f;

        private float _lastMapAlpha = -1f;
        private float _lastFillAlpha = -1f;
        private List<Site> _sites;
        private Vec2 _mapMin;
        private Vec2 _mapMax;
        private bool _built;
        private bool _loggedFailure;
        private float _ownershipCheckElapsed;
        private string _ownershipSnapshot;
        private int _buildRevision;
 // （第二轮）：Delaunay 边/邻接表缓存（站点位置不变时复用，归属变化不重算几何）
        private string _cachedSiteKey;
        private List<int[]> _cachedPairs;
        private List<List<int>> _cachedNeighbors;

        // 读取实际归属而不只依赖夺城事件：分封、家族换国、王国颜色变化也必须触发重建。
        // 每 3 秒至多检查一次（全定居点快照 + 字符串拼接，没必要每秒跑）；不每帧重新计算 Voronoi，也不依赖游戏时间推进。
        public static string CaptureOwnershipSnapshot()
        {
            var snapshot = new System.Text.StringBuilder();
            foreach (Settlement settlement in Settlement.All)
            {
                if (settlement == null || settlement.IsHideout ||
                    (!settlement.IsTown && !settlement.IsCastle && !settlement.IsVillage)) continue;
                Clan clan = settlement.OwnerClan;
                Kingdom kingdom = clan == null ? null : clan.Kingdom;
                snapshot.Append(settlement.StringId).Append('|')
                    .Append(clan == null ? "" : clan.StringId).Append('|')
                    .Append(kingdom == null ? "" : kingdom.StringId).Append('|')
                    .Append(kingdom == null ? 0u : kingdom.PrimaryBannerColor).Append(';');
            }
            return snapshot.ToString();
        }

        protected override void CreateLayout() { }

        /// <summary>本帧是否允许显示区域划分（维护者 ：MCM 那一项改成**整个视图的总开关**）</summary>
        private static bool MasterSwitchOn
        {
            get
            {
                try
                {
                    MeritModSettings ms = MeritModSettings.Instance;
                    return ms == null || ms.MapKingdomLabelsEnabled;
                }
                catch { return true; }   // 读不到配置时不静默关掉玩家功能
            }
        }

        /// <summary>总开关被关掉时的一次性收尾：实体留着只压成全透明 —— 重新打开时不用重建网格。</summary>
        private void HideAllForMasterSwitchOff()
        {
            if (!_built) return;
            foreach (BoundarySegment segment in _boundarySegments)
            {
                foreach (GameEntity entity in segment.Entities)
                {
                    if (entity != null) entity.SetAlpha(0f);
                }
            }
            foreach (GameEntity entity in _fillEntities)
            {
                if (entity != null) entity.SetAlpha(0f);
            }
            _lastMapAlpha = 0f;
            _lastFillAlpha = 0f;
        }

        protected override void OnMapScreenUpdate(float dt)
        {
            if (Campaign.Current == null) return;

            // ⭐ 总开关（MCM「大地图显示区域划分」）在这里一次拦死：关闭时**不建网格、不刷显示**，
            //   连归属快照轮询都跳过。维护者在原版地图上要的是"完全无痕"，不是"画了再藏"。
            //   ⚠️ 放在本方法最前面：打开游戏时若配置就是关的，连 Voronoi 都不算（省一次建图开销）。
            if (!MasterSwitchOn)
            {
                HideAllForMasterSwitchOff();
                return;
            }

            _ownershipCheckElapsed += dt;
            if (_ownershipSnapshot == null || _ownershipCheckElapsed >= 3f)
            {
                _ownershipCheckElapsed = 0f;
                string snapshot = CaptureOwnershipSnapshot();
                if (!string.Equals(snapshot, _ownershipSnapshot, StringComparison.Ordinal))
                {
                    bool changed = _ownershipSnapshot != null;
                    _ownershipSnapshot = snapshot;
                    ClearBoundaries();
                    ClearFills();
                    _boundarySegments.Clear();
                    _built = false;
                    _loggedFailure = false;
                    _lastMapAlpha = -1f;
                    _lastFillAlpha = -1f;
                    if (changed)
                        MeritModSubModule.LogInfo("[地图范围] 归属快照变化：边界/填色已失效，等待地图就绪后重建");
                }
            }
            if (!_built)
                TryBuild();
            if (_built)
                UpdateMapDisplay();
        }

        protected override void OnFinalize()
        {
            ClearBoundaries();
            ClearFills();
            _boundarySegments.Clear();
        }

        private void TryBuild()
        {
            try
            {
                if (Campaign.Current == null || Campaign.Current.MapSceneWrapper == null)
                    return;
                MapScene mapScene = Campaign.Current.MapSceneWrapper as MapScene;
                if (mapScene == null || mapScene.Scene == null || !mapScene.Scene.IsLoadingFinished())
                    return;

                // 上次若在建网格中途失败，重试前清除半成品，避免每次重试叠加实体。
                ClearBoundaries();
                ClearFills();
                _boundarySegments.Clear();
                float maxHeight;
                mapScene.GetMapBorders(out _mapMin, out _mapMax, out maxHeight);
                _sites = BuildSites();
 // 性能修复 （第二轮）：几何只在站点集合变化时重算（归属/颜色变化不重算 Delaunay）；
                // 中垂线裁剪只遍历 a/b 的邻域站（Voronoi 边只会被相邻站裁到）。
                string siteKey = BuildSiteKey(_sites);
                if (_cachedPairs == null || !string.Equals(siteKey, _cachedSiteKey, StringComparison.Ordinal))
                {
                    _cachedSiteKey = siteKey;
                    _cachedPairs = BuildNeighborPairs(_sites);
                    _cachedNeighbors = BuildNeighborLists(_sites.Count, _cachedPairs);
                    MeritModSubModule.LogInfo("[地图范围] Delaunay/邻接表重建（站点集合变化）");
                }
                List<int[]> neighborPairs = _cachedPairs;
                List<List<int>> neighbors = _cachedNeighbors;
                List<BoundarySegment> segments = BuildBoundaries(_sites, neighborPairs, neighbors, _mapMin, _mapMax);
                foreach (BoundarySegment segment in segments)
                {
                    _boundarySegments.Add(segment);
                    CreateBoundaryEntities(mapScene, segment);
                }
                for (int si = 0; si < _sites.Count; si++)
                {
                    Site site = _sites[si];
                    List<Vec2> cell = BuildCell(site, _sites, neighbors[si], _mapMin, _mapMax);
                    if (cell.Count >= 3)
                    {
                        float fillHeight = FillHeight;
                        GameEntity fill = CreatePolygonEntity(mapScene, cell, WithAlpha(site.Color, 0xFF), fillHeight);
                        if (fill != null) _fillEntities.Add(fill);
                    }
                }

                _built = true;
                _buildRevision++;
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 边界填色重建完成：修订={0}，站点={1}，边界段={2}，填色实体={3}",
                    _buildRevision, _sites.Count, segments.Count, _fillEntities.Count));
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 已绘制王国直线边界：站点 {0} 个，边界段 {1} 段，实体 {2} 个；填色为完整纯色 Voronoi 区域，高度偏移={3:0.0}",
                    _sites.Count, segments.Count, _boundaryEntities.Count,
                    FillHeight));
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    MeritModSubModule.LogError("[地图范围] 王国边界绘制失败", ex);
                }
            }
        }

        private static List<Site> BuildSites()
        {
            var sites = new List<Site>();
            foreach (Settlement settlement in Settlement.All)
            {
                if (settlement == null || settlement.IsHideout || !settlement.Position.IsOnLand)
                    continue;
                if (!settlement.IsTown && !settlement.IsCastle && !settlement.IsVillage)
                    continue;
                Kingdom kingdom = settlement.OwnerClan == null ? null : settlement.OwnerClan.Kingdom;
                sites.Add(new Site
                {
                    Settlement = settlement,
                    Position = settlement.Position.ToVec2(),
                    FactionId = kingdom == null ? "neutral" : kingdom.StringId,
                    Color = kingdom == null ? 0xFFB0B0B0u : NormalizeColor(kingdom.PrimaryBannerColor)
                });
            }
            return sites;
        }

        /// <summary>
 /// 性能修复：Voronoi 边界只存在于相邻站点之间，只处理候选对（不再全配对）。
        /// 候选 = 网格同格/8 邻格 + 每站最近的 K 近邻（K 兜底，防极端空旷区漏边）。
 /// （Deep 实测：全配对 96,580 对里只有 1,203 段有效。）
        /// </summary>
        private const int NeighborCandidateCount = 16;

        private static List<BoundarySegment> BuildBoundaries(List<Site> sites, List<int[]> pairs,
            List<List<int>> neighbors, Vec2 min, Vec2 max)
        {
            var result = new List<BoundarySegment>();
            for (int p = 0; p < pairs.Count; p++)
            {
                int i = pairs[p][0];
                int j = pairs[p][1];
                Site a = sites[i];
                Site b = sites[j];
                bool isKingdomBoundary = a.FactionId != b.FactionId;
                Vec2 start;
                Vec2 end;
                if (!BuildBisectorSegment(a.Position, b.Position, sites, i, j, neighbors[i], neighbors[j],
                    min, max, out start, out end))
                    continue;
                if (DistanceSquared(start, end) < 9f)
                    continue;
                result.Add(new BoundarySegment { Start = start, End = end, ColorA = a.Color,
                    ColorB = b.Color, SiteA = a.Position, SiteB = b.Position,
                    IsKingdomBoundary = isKingdomBoundary });
            }
            return result;
        }

        /// <summary>站点集合键（StringId + 位置，排序后拼接）：用于 Delaunay/邻接表缓存。</summary>
        private static string BuildSiteKey(List<Site> sites)
        {
            var keys = new string[sites.Count];
            for (int i = 0; i < sites.Count; i++)
            {
                keys[i] = sites[i].Settlement.StringId + "|"
                    + sites[i].Position.x.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ","
                    + sites[i].Position.y.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            }
            Array.Sort(keys, StringComparer.Ordinal);
            return string.Join(";", keys);
        }

        /// <summary>
        /// 生成候选站点对：空间网格（同格 + 8 邻格）∪ 每站最近 K 个站。返回 [i,j]（i&lt;j，去重）。
        /// </summary>
        /// <summary>
        /// 生成候选站点对：Delaunay 边（Voronoi 边的严格来源）∪ 凸包边 ∪ 每站最近 K（兜底）。
 /// 离线对照：224 组随机数据（均匀/聚簇/近共线/贴边）与全配对结果完全一致。
        /// </summary>
        private static List<int[]> BuildNeighborPairs(List<Site> sites)
        {
            List<int[]> pairs = DelaunayEdges(sites);
            var seen = new HashSet<long>();
            for (int p = 0; p < pairs.Count; p++) seen.Add(PackEdge(pairs[p][0], pairs[p][1]));

            // 兜底 1：凸包边（Bowyer-Watson 在共线退化时可能丢凸包边；补上不会误算——多余边会被裁剪掉）
            List<int> hull = ConvexHull(sites);
            for (int h = 0; h < hull.Count; h++)
            {
                int a = hull[h];
                int b = hull[(h + 1) % hull.Count];
                if (a == b) continue;
                AddNeighborPair(seen, pairs, a, b);
            }

            // 兜底 2：每站最近 K 个（近邻兜底）
            int n = sites.Count;
            int k = Math.Min(NeighborCandidateCount, n - 1);
            var scratch = new List<KeyValuePair<float, int>>(n);
            for (int i = 0; i < n; i++)
            {
                scratch.Clear();
                for (int j2 = 0; j2 < n; j2++)
                {
                    if (j2 == i) continue;
                    scratch.Add(new KeyValuePair<float, int>(DistanceSquared(sites[i].Position, sites[j2].Position), j2));
                }
                scratch.Sort(delegate (KeyValuePair<float, int> x, KeyValuePair<float, int> y) { return x.Key.CompareTo(y.Key); });
                int take = Math.Min(k, scratch.Count);
                for (int t = 0; t < take; t++) AddNeighborPair(seen, pairs, i, scratch[t].Value);
            }
            return pairs;
        }

        private static long PackEdge(int a, int b)
        {
            if (a > b) { int t = a; a = b; b = t; }
            return ((long)a << 32) | (uint)b;
        }

        private static bool InCircle(Vec2 a, Vec2 b, Vec2 c, Vec2 p)
        {
            double ax = (double)a.x - p.x, ay = (double)a.y - p.y;
            double bx = (double)b.x - p.x, by = (double)b.y - p.y;
            double cx = (double)c.x - p.x, cy = (double)c.y - p.y;
            double det = (ax * ax + ay * ay) * (bx * cy - cx * by)
                       - (bx * bx + by * by) * (ax * cy - cx * ay)
                       + (cx * cx + cy * cy) * (ax * by - bx * ay);
            double orient = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
            if (orient < 0) det = -det;
            return det > 0.0;
        }

        private static List<int[]> DelaunayEdges(List<Site> sites)
        {
            int n = sites.Count;
            var edges = new List<int[]>();
            if (n < 2) return edges;

            var pts = new List<Vec2>(n + 3);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                Vec2 p = sites[i].Position;
                pts.Add(p);
                if (p.x < minX) minX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.x > maxX) maxX = p.x;
                if (p.y > maxY) maxY = p.y;
            }
            float dmax = Math.Max(Math.Max(maxX - minX, maxY - minY), 1f);
            float midX = (minX + maxX) * 0.5f;
            float midY = (minY + maxY) * 0.5f;
            pts.Add(new Vec2(midX - 20f * dmax, midY - dmax));
            pts.Add(new Vec2(midX, midY + 20f * dmax));
            pts.Add(new Vec2(midX + 20f * dmax, midY - dmax));

            var tris = new List<int[]>();
            tris.Add(new[] { n, n + 1, n + 2 });

            for (int i = 0; i < n; i++)
            {
                var bad = new List<int[]>();
                for (int t = 0; t < tris.Count; t++)
                {
                    int[] tri = tris[t];
                    if (InCircle(pts[tri[0]], pts[tri[1]], pts[tri[2]], pts[i])) bad.Add(tri);
                }
                if (bad.Count == 0) continue;

                var edgeUse = new Dictionary<long, int>();
                for (int b = 0; b < bad.Count; b++)
                {
                    int[] tri = bad[b];
                    AddEdgeUse(edgeUse, tri[0], tri[1]);
                    AddEdgeUse(edgeUse, tri[1], tri[2]);
                    AddEdgeUse(edgeUse, tri[2], tri[0]);
                }
                tris.RemoveAll(delegate (int[] t) { return bad.Contains(t); });

                foreach (KeyValuePair<long, int> kv in edgeUse)
                {
                    if (kv.Value != 1) continue;
                    int a = (int)(kv.Key >> 32);
                    int b = (int)(kv.Key & 0xffffffffL);
                    tris.Add(new[] { a, b, i });
                }
            }

            var seen = new HashSet<long>();
            for (int t = 0; t < tris.Count; t++)
            {
                int[] tri = tris[t];
                if (tri[0] >= n || tri[1] >= n || tri[2] >= n) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = tri[k];
                    int b = tri[(k + 1) % 3];
                    long key = PackEdge(a, b);
                    if (seen.Add(key)) edges.Add(new[] { Math.Min(a, b), Math.Max(a, b) });
                }
            }
            return edges;
        }

        private static void AddEdgeUse(Dictionary<long, int> edgeUse, int a, int b)
        {
            long key = PackEdge(a, b);
            int c;
            edgeUse.TryGetValue(key, out c);
            edgeUse[key] = c + 1;
        }

        private static double Cross(Vec2 a, Vec2 b, Vec2 c)
        {
            return ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
        }

        private static List<int> ConvexHull(List<Site> sites)
        {
            int n = sites.Count;
            var hull = new List<int>();
            if (n < 3)
            {
                for (int i = 0; i < n; i++) hull.Add(i);
                return hull;
            }
            var idx = new List<int>(n);
            for (int i = 0; i < n; i++) idx.Add(i);
            idx.Sort(delegate (int a, int b)
            {
                if (sites[a].Position.x != sites[b].Position.x) return sites[a].Position.x.CompareTo(sites[b].Position.x);
                return sites[a].Position.y.CompareTo(sites[b].Position.y);
            });
            var lower = new List<int>();
            for (int i = 0; i < idx.Count; i++)
            {
                int p = idx[i];
                while (lower.Count >= 2 && Cross(sites[lower[lower.Count - 2]].Position, sites[lower[lower.Count - 1]].Position, sites[p].Position) <= 0)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(p);
            }
            var upper = new List<int>();
            for (int i = idx.Count - 1; i >= 0; i--)
            {
                int p = idx[i];
                while (upper.Count >= 2 && Cross(sites[upper[upper.Count - 2]].Position, sites[upper[upper.Count - 1]].Position, sites[p].Position) <= 0)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(p);
            }
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }

        private static void AddNeighborPair(HashSet<long> seen, List<int[]> pairs, int i, int j)
        {
            if (i > j) { int tmp = i; i = j; j = tmp; }
            long key = ((long)i << 32) | (uint)j;
            if (!seen.Add(key)) return;
            pairs.Add(new[] { i, j });
        }

        /// <summary>把候选对展开成每站的邻居下标表（BuildCell 只用邻域站裁剪）。</summary>
        private static List<List<int>> BuildNeighborLists(int siteCount, List<int[]> pairs)
        {
            var neighbors = new List<List<int>>(siteCount);
            for (int i = 0; i < siteCount; i++) neighbors.Add(new List<int>());
            for (int p = 0; p < pairs.Count; p++)
            {
                int a = pairs[p][0];
                int b = pairs[p][1];
                neighbors[a].Add(b);
                neighbors[b].Add(a);
            }
            return neighbors;
        }

        private static List<Vec2> BuildCell(Site target, List<Site> sites, List<int> neighborIndices, Vec2 min, Vec2 max)
        {
            var polygon = new List<Vec2>
            {
                new Vec2(min.x, min.y), new Vec2(max.x, min.y),
                new Vec2(max.x, max.y), new Vec2(min.x, max.y)
            };
 // 性能修复：只对邻域站裁剪（远处站的半平面包含整个单元，裁剪无效）。
            for (int ni = 0; ni < neighborIndices.Count; ni++)
            {
                Site other = sites[neighborIndices[ni]];
                if (other == target) continue;
                Vec2 normal = other.Position - target.Position;
                float right = Dot(other.Position, other.Position) - Dot(target.Position, target.Position);
                polygon = ClipPolygon(polygon, normal, right);
                if (polygon.Count < 3) break;
            }
            return polygon;
        }

        private static List<Vec2> ClipPolygon(List<Vec2> polygon, Vec2 normal, float right)
        {
            var result = new List<Vec2>();
            if (polygon.Count == 0) return result;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vec2 a = polygon[i];
                Vec2 b = polygon[(i + 1) % polygon.Count];
                float da = 2f * Dot(normal, a) - right;
                float db = 2f * Dot(normal, b) - right;
                bool insideA = da <= 0f;
                bool insideB = db <= 0f;
                if (insideA) result.Add(a);
                if (insideA != insideB)
                {
                    float t = da / (da - db);
                    result.Add(a + (b - a) * t);
                }
            }
            return result;
        }

        /// <summary>
        /// 求站点 a、b 的中垂线段（Voronoi 边）落在「离 a 更近」半平面交内的可见部分。
        /// 实现路径：线段端点符号裁剪 —— 端点在外就沿线段插值把它移到交点（Liang–Barsky 式），
        /// 不按中垂线参数 t 做区间收缩。与参数区间法数学等价，但写法独立、不逐句对应。
        /// </summary>
        private static bool BuildBisectorSegment(Vec2 a, Vec2 b, List<Site> sites, int aIndex, int bIndex,
            List<int> aNeighbors, List<int> bNeighbors, Vec2 min, Vec2 max, out Vec2 start, out Vec2 end)
        {
            start = Vec2.Zero;
            end = Vec2.Zero;
            Vec2 delta = b - a;
            float lengthSquared = Dot(delta, delta);
            if (lengthSquared < 0.0001f) return false;

            float invLength = 1f / (float)Math.Sqrt(lengthSquared);
            Vec2 direction = new Vec2(-delta.y * invLength, delta.x * invLength);
            Vec2 midpoint = (a + b) * 0.5f;
            float reach = (float)Math.Sqrt((max.x - min.x) * (max.x - min.x) +
                (max.y - min.y) * (max.y - min.y)) * 2f;
            Vec2 p0 = midpoint - direction * reach;
            Vec2 p1 = midpoint + direction * reach;

            // 保留「到 a 比到 k 近」的一侧：|p-a|² - |p-k|² <= 0。
            // 只遍历 a/b 的邻域站：Voronoi 边端点只由共同邻居决定，远处站的半平面包含整条有效边。
            for (int pass = 0; pass < 2; pass++)
            {
                List<int> list = pass == 0 ? aNeighbors : bNeighbors;
                if (list == null) continue;
                for (int t = 0; t < list.Count; t++)
                {
                    int k = list[t];
                    if (k == aIndex || k == bIndex) continue;
                    Vec2 other = sites[k].Position;
                    Vec2 normal = other - a;
                    float right = Dot(other, other) - Dot(a, a);
                    if (!ClipSegmentToHalfPlane(ref p0, ref p1,
                        2f * Dot(normal, p0) - right,
                        2f * Dot(normal, p1) - right))
                        return false;
                }
            }

            // 裁到地图矩形：x>=min.x、x<=max.x、y>=min.y、y<=max.y。
            if (!ClipSegmentToHalfPlane(ref p0, ref p1, min.x - p0.x, min.x - p1.x)) return false;
            if (!ClipSegmentToHalfPlane(ref p0, ref p1, p0.x - max.x, p1.x - max.x)) return false;
            if (!ClipSegmentToHalfPlane(ref p0, ref p1, min.y - p0.y, min.y - p1.y)) return false;
            if (!ClipSegmentToHalfPlane(ref p0, ref p1, p0.y - max.y, p1.y - max.y)) return false;

            if (DistanceSquared(p0, p1) < 0.0001f) return false;
            start = p0;
            end = p1;
            return true;
        }

        /// <summary>
        /// 把线段裁到 s &lt;= 0 的半平面；s0 / s1 是两端点代入半平面表达式后的符号值。
        /// 端点在外时按线段插值移到交点（s0、s1 异号，交点必在线段上）；整段在外返回 false。
        /// </summary>
        private static bool ClipSegmentToHalfPlane(ref Vec2 p0, ref Vec2 p1, float s0, float s1)
        {
            if (s0 >= 0f && s1 >= 0f) return false;
            if (s0 < 0f && s1 < 0f) return true;
            Vec2 q0 = p0;
            Vec2 q1 = p1;
            if (s0 >= 0f) p0 = IntersectAtZero(q0, q1, s0, s1);
            if (s1 >= 0f) p1 = IntersectAtZero(q0, q1, s0, s1);
            return true;
        }

        /// <summary>线段 q0→q1 上 s = 0 的交点；s0 / s1 为两端符号值且异号。</summary>
        private static Vec2 IntersectAtZero(Vec2 q0, Vec2 q1, float s0, float s1)
        {
            float t = s0 / (s0 - s1);
            return q0 + (q1 - q0) * t;
        }

        private void CreateBoundaryEntities(MapScene mapScene, BoundarySegment segment)
        {
            const float offset = 0.9f;
            const float width = 0.28f;
            Vec2 line = segment.End - segment.Start;
            float length = (float)Math.Sqrt(Dot(line, line));
            if (length < 0.001f) return;
            Vec2 normal = new Vec2(-line.y / length, line.x / length);
            Vec2 midpoint = (segment.Start + segment.End) * 0.5f;
            if (Dot(segment.SiteA - midpoint, normal) < 0f) normal = normal * -1f;
            if (!segment.IsKingdomBoundary)
            {
                GameEntity single = CreateLineEntity(mapScene, segment.Start, segment.End, width, segment.ColorA);
                if (single != null)
                {
                    segment.Entities.Add(single);
                    _boundaryEntities.Add(single);
                }
                return;
            }

            GameEntity a = CreateLineEntity(mapScene, segment.Start + normal * offset,
                segment.End + normal * offset, width, segment.ColorA);
            GameEntity b = CreateLineEntity(mapScene, segment.Start - normal * offset,
                segment.End - normal * offset, width, segment.ColorB);
            if (a != null)
            {
                segment.Entities.Add(a);
                _boundaryEntities.Add(a);
            }
            if (b != null)
            {
                segment.Entities.Add(b);
                _boundaryEntities.Add(b);
            }
        }

        private void UpdateMapDisplay()
        {
            MapScreen screen = MapScreen;
            if (screen == null || screen.MapCameraView == null || screen.MapCameraView.Camera == null)
                return;
            float distance = screen.MapCameraView.CameraDistance;
            float alpha = distance < 150f ? 0f : 1f;
            float fillAlpha = distance >= 350f ? FillAlpha : 0f;
            if (Math.Abs(alpha - _lastMapAlpha) < 0.01f && Math.Abs(fillAlpha - _lastFillAlpha) < 0.01f)
                return;
            bool boundaryChanged = Math.Abs(alpha - _lastMapAlpha) >= 0.01f;
            _lastMapAlpha = alpha;
            _lastFillAlpha = fillAlpha;
            MeritModSubModule.LogInfo(string.Format(
                "[地图范围] 显示状态更新：相机距离={0:0.0}，边界透明度={1:0.0}，填色透明度={2:0.0}，填色实体={3}",
                distance, alpha, fillAlpha, _fillEntities.Count));
            if (boundaryChanged)
            {
                foreach (BoundarySegment segment in _boundarySegments)
                {
                    foreach (GameEntity entity in segment.Entities)
                    {
                        if (entity != null)
                            entity.SetAlpha(alpha);
                    }
                }
            }
            foreach (GameEntity entity in _fillEntities)
            {
                if (entity != null)
                    entity.SetAlpha(alpha * fillAlpha);
            }
        }

        /// <summary>
        /// 纯色 Voronoi 单元填充：整块三角形扇直接绘制，不做地形裁剪。
        /// 高度偏移只抬升顶点，用于把色块放到地面之上的观察高度。
        /// </summary>
        private static GameEntity CreatePolygonEntity(MapScene mapScene, List<Vec2> polygon, uint color, float heightOffset)
        {
            Mesh mesh = Mesh.CreateMesh(true);
            mesh.SetMaterial("vertex_color_blend_mat");
            UIntPtr handle = mesh.LockEditDataWrite();
            try
            {
                Vec2 origin = polygon[0];
                for (int i = 1; i < polygon.Count - 1; i++)
                {
                    Vec2 b = polygon[i];
                    Vec2 c = polygon[i + 1];
                    Vec3 p0 = GroundPoint(mapScene, origin, heightOffset);
                    Vec3 p1 = GroundPoint(mapScene, b, heightOffset);
                    Vec3 p2 = GroundPoint(mapScene, c, heightOffset);
                    mesh.AddTriangle(p0, p1, p2, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                }
            }
            finally { mesh.UnlockEditDataWrite(handle); }
            mesh.ComputeNormals();
            mesh.RecomputeBoundingBox();
            GameEntity entity = GameEntity.CreateEmpty(mapScene.Scene, false, true, true);
            entity.AddMesh(mesh, true);
            MatrixFrame identity = MatrixFrame.Identity;
            entity.SetGlobalFrame(in identity, true);
            entity.SetVisibilityExcludeParents(true);
            entity.SetReadyToRender(true);
            return entity;
        }

        private static GameEntity CreateLineEntity(MapScene mapScene, Vec2 start, Vec2 end, float width, uint color)
        {
            Vec3 p0 = GroundPoint(mapScene, start);
            Vec3 p1 = GroundPoint(mapScene, end);
            Vec2 line = end - start;
            float length = (float)Math.Sqrt(Dot(line, line));
            if (length < 0.001f) return null;
            Vec2 normal = new Vec2(-line.y / length * width, line.x / length * width);
            Vec3 a = new Vec3(p0.x - normal.x, p0.y - normal.y, p0.z);
            Vec3 b = new Vec3(p0.x + normal.x, p0.y + normal.y, p0.z);
            Vec3 c = new Vec3(p1.x + normal.x, p1.y + normal.y, p1.z);
            Vec3 d = new Vec3(p1.x - normal.x, p1.y - normal.y, p1.z);
            Mesh mesh = Mesh.CreateMesh(true);
            mesh.SetMaterial("vertex_color_blend_mat");
            UIntPtr handle = mesh.LockEditDataWrite();
            try
            {
                mesh.AddTriangle(a, b, c, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                mesh.AddTriangle(a, c, d, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                AddRoundCap(mesh, handle, p0, width, color);
                AddRoundCap(mesh, handle, p1, width, color);
            }
            finally { mesh.UnlockEditDataWrite(handle); }
            mesh.ComputeNormals();
            mesh.RecomputeBoundingBox();
            GameEntity entity = GameEntity.CreateEmpty(mapScene.Scene, false, true, true);
            entity.AddMesh(mesh, true);
            MatrixFrame identity = MatrixFrame.Identity;
            entity.SetGlobalFrame(in identity, true);
            entity.SetVisibilityExcludeParents(true);
            entity.SetReadyToRender(true);
            return entity;
        }

        private static void AddRoundCap(Mesh mesh, UIntPtr handle, Vec3 center, float radius, uint color)
        {
            const int steps = 8;
            Vec3 previous = new Vec3(center.x + radius, center.y, center.z);
            for (int i = 1; i <= steps; i++)
            {
                float angle = (float)(Math.PI * 2.0 * i / steps);
                Vec3 next = new Vec3(center.x + (float)Math.Cos(angle) * radius,
                    center.y + (float)Math.Sin(angle) * radius, center.z);
                mesh.AddTriangle(center, previous, next, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                previous = next;
            }
        }

        private static Vec3 GroundPoint(MapScene mapScene, Vec2 position)
        {
            return GroundPoint(mapScene, position, 0.8f);
        }

        private static Vec3 GroundPoint(MapScene mapScene, Vec2 position, float heightOffset)
        {
            CampaignVec2 point = new CampaignVec2(position, true);
            float height = 0f;
            mapScene.GetHeightAtPoint(in point, ref height);
            return new Vec3(position.x, position.y, height + heightOffset);
        }

        private void ClearFills()
        {
            foreach (GameEntity entity in _fillEntities)
            {
                try { if (entity != null) entity.Remove(0); }
                catch (Exception ex) { MeritModSubModule.LogError("[地图范围] 清理王国填充实体失败", ex); }
            }
            _fillEntities.Clear();
        }

        private void ClearBoundaries()
        {
            foreach (GameEntity entity in _boundaryEntities)
            {
                try { if (entity != null) entity.Remove(0); }
                catch (Exception ex) { MeritModSubModule.LogError("[地图范围] 清理王国边界实体失败", ex); }
            }
            _boundaryEntities.Clear();
        }

        private static uint NormalizeColor(uint color) { return (color & 0x00FFFFFFu) | 0xD0000000u; }
        private static uint WithAlpha(uint color, byte alpha) { return (color & 0x00FFFFFFu) | ((uint)alpha << 24); }
        private static float Dot(Vec2 a, Vec2 b) { return a.x * b.x + a.y * b.y; }
        private static float DistanceSquared(Vec2 a, Vec2 b)
        {
            float x = a.x - b.x;
            float y = a.y - b.y;
            return x * x + y * y;
        }
    }
}
