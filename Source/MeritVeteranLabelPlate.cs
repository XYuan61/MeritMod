using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;

namespace MeritMod.Core
{
    /// <summary>
    /// ⛔ **当前已停用（ 维护者拍板）**：不再改原生那块"友军旗帜牌"的边框贴图（换 `DiffuseMap2` 试了两轮、黑边始终没变金）。
    ///   老兵标记现在走"**绿点/金点**"（`MeritVeteranMarkerProvider` + `MeritSpriteLoader` 的样式）。本文件**保留不删**：
    ///   里面的"原生贴图文字图诊断"（`LogAnalysis`）与"读原生贴图 → 改像素 → 造同尺寸贴图"这两套工具以后可能还用得上。
    /// <para>【老兵头顶"旗帜牌"的金边】—— **这才是维护者说的那个圆圈**（ 第五轮定位）。
    ///
    /// <para>⭐⭐ **真身**：战斗里"每个友军头顶一块带黑边的家族旗帜小牌"来自原生 **`MissionAgentLabelView`**
    /// （`TaleWorlds.MountAndBlade.View`）：
    /// · 每个兵生成时 `OnAgentBuild` → `InitAgentLabel(agent, banner)` 造一块牌 ——
    ///   `MetaMesh.GetCopy("troop_banner_selection")`（**牌子的网格**）+ 材质 `agent_label_with_tableau`，
    ///   `DiffuseMap` = 该兵所属**家族旗帜（banner）**渲染出来的 tableau、`DiffuseMap2` = `banner_top_of_head`（边框那张图，512×512）；
    /// · 挂在 `AgentVisuals` 的 `BodyMeshTypes.Label` 槽上、**头顶 +2 米**（`_meshOffset = (0,0,2f)`）；
    /// · 显示时机 = `IndicatorsActive = _alwaysShowFriendlyTroopBanners || Input.IsGameKeyDown(5)` ⇒ **按住 Alt**；
    /// · 尺寸/淡出由 `SetVectorArgument2(20f, 0.4f, 0.44f, α)` 每帧推给 shader（0.4 = 旗面宽、0.44 = 含黑边的整牌宽）。
    /// ⚠️ **别再拿我们那套 `MissionNameMarker*`（个体名牌）当"那个圆"** —— 那是另一套系统（战斗里压根不创建），
    /// 它现在**只画名字**（`IconType` 层已 `IsHidden`）。</para>
    ///
    /// <para>【本类做什么】**只把老兵那块牌子的"边框贴图"换成金色**：
    /// 读原材料材质 → `CreateCopy()` → `SetTexture(DiffuseMap2, 金框贴图)` → `MetaMesh.SetMaterial(...)`。
    /// 尺寸/位置/Alt 时机/淡出**全部保持原生**（我们一帧都不碰 mesh 的 vector 参数）。</para>
    ///
    /// <para>⭐⭐ 【金框贴图怎么来 —— 第六轮修正】**照原图改，不自己画**：
    /// 先 `Texture.GetFromResource("banner_top_of_head").GetPixelData()` 把**原生那张原图读出来**，
    /// 把**近黑像素重着色成金色**（其余字节、alpha、尺寸全保持原样），再用 `CreateFromByteArray` 造一张**同尺寸**的贴图。
    /// ⚠️ 第五轮我是自己画了一张 128×128 的"金边方框" ⇒ 尺寸不同**把旗面缩小了**、而且黑边没变金
    /// （说明那张图在 shader 里还兼作 alpha 遮罩）—— **同尺寸 + 只改颜色** 才安全。</para>
    ///
    /// <para>【一次性诊断】进第一场战斗时会把原图**打成文字图**写进日志（16×32 的 `#`=近黑 / `O`=不透明 / `.`=透明
    /// 示意图 + 像素统计 + 采样点原始字节）—— "那道黑边到底是不是这张贴图画出来的"，一眼可查。</para>
    /// </summary>
    public static class MeritVeteranLabelPlate
    {
        private const string AgentMeshesFieldName = "_agentMeshes";
        private const string LabelMaterialResource = "agent_label_with_tableau";
        private const string BorderTextureResource = "banner_top_of_head";

        /// <summary>扫描间隔（毫秒）—— 认老兵/补新生成的兵用；不参与 Alt 时机</summary>
        private const int SweepIntervalMs = 1000;

        /// <summary>"近黑"判据（三个颜色通道都低于它 ⇒ 认为是那道黑边）</summary>
        private const byte DarkThreshold = 64;

        private static Texture _goldFrame;
        private static bool _goldFrameTried;
        private static string _goldFrameSource;
        private static bool _analysisLogged;

        private static FieldInfo _agentMeshesField;
        private static bool _fieldSearched;

        private static readonly Dictionary<Agent, MetaMesh> _gilded = new Dictionary<Agent, MetaMesh>();
        private static long _lastSweepTick;
        private static int _gildedCount;
        private static bool _loggedReady;

        /// <summary>每场战斗开始/结束时清账</summary>
        public static void Reset(string reason)
        {
            _goldFrame = null;
            _goldFrameTried = false;
            _goldFrameSource = null;
            _analysisLogged = false;
            _fieldSearched = false;
            _agentMeshesField = null;
            _gilded.Clear();
            _lastSweepTick = 0;
            _gildedCount = 0;
            _loggedReady = false;
            MeritDebug.Log("职位", "[职位] 老兵金框：已复位（" + reason + "）");
        }

        /// <summary>本场已换成金框的老兵数（日志/自检用）</summary>
        public static int GildedCount
        {
            get { return _gildedCount; }
        }

        /// <summary>
        /// 有 Agent 生成时立刻试一次（原生 `MissionAgentLabelView.OnAgentBuild` 会给它造牌，
        /// 但两个行为的回调先后顺序不保证 ⇒ 这里试一次、每秒扫描再兜底）。
        /// </summary>
        public static void TryGildOnSpawn(Agent agent)
        {
            try
            {
                if (agent == null) return;
                if (!IsEnabled()) return;
                if (!IsVeteran(agent)) return;

                MissionAgentLabelView view = GetLabelView();
                if (view == null) return;

                IDictionary meshes = GetAgentMeshes(view);
                if (meshes == null || !meshes.Contains(agent)) return;

                Gild(agent, meshes[agent] as MetaMesh);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 老兵金框：单兵上框异常", ex);
            }
        }

        /// <summary>每帧调用（内部按秒节流）</summary>
        public static void Tick()
        {
            try
            {
                if (!IsEnabled()) return;

                long now = Environment.TickCount;
                if (_lastSweepTick != 0 && now - _lastSweepTick < SweepIntervalMs) return;
                _lastSweepTick = now;

                MissionAgentLabelView view = GetLabelView();
                if (view == null) return;

                IDictionary meshes = GetAgentMeshes(view);
                if (meshes == null) return;

                var toGild = new List<KeyValuePair<Agent, MetaMesh>>();
                foreach (DictionaryEntry entry in meshes)
                {
                    Agent agent = entry.Key as Agent;
                    MetaMesh mesh = entry.Value as MetaMesh;
                    if (agent == null || mesh == null) continue;
                    if (!IsVeteran(agent)) continue;
                    toGild.Add(new KeyValuePair<Agent, MetaMesh>(agent, mesh));
                }

                for (int i = 0; i < toGild.Count; i++)
                {
                    Agent a = toGild[i].Key;
                    MetaMesh m = toGild[i].Value;
                    MetaMesh done;
                    if (_gilded.TryGetValue(a, out done) && ReferenceEquals(done, m)) continue;   // 同一块牌子已换过 ⇒ 跳过
                    Gild(a, m);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 老兵金框：扫描异常", ex);
            }
        }

        // ---------------------------------------------------------------- 内部

        /// <summary>把一名老兵的牌子换成"金框贴图"（幂等）</summary>
        private static void Gild(Agent agent, MetaMesh mesh)
        {
            try
            {
                if (agent == null || mesh == null) return;

                Texture frame = GetGoldFrame();
                if (frame == null) return;   // 拿不到金框贴图 ⇒ 一个字节都不改，牌子保持原生（原因在 GetGoldFrame 里已打日志）

                Material baseMaterial = null;
                try
                {
                    Mesh first = mesh.GetMeshAtIndex(0);
                    if (first != null) baseMaterial = first.GetMaterial();
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("职位", "[职位] 老兵金框：读原材质失败，改用资源材质（" + ex.Message + "）");
                }

                if (baseMaterial == null) baseMaterial = Material.GetFromResource(LabelMaterialResource);
                if (baseMaterial == null)
                {
                    MeritModSubModule.LogError("[职位] 老兵金框：材质取不到，本兵跳过",
                        new Exception("agent_label_with_tableau 与原地材质都是 null"));
                    return;
                }

                Material copy = baseMaterial.CreateCopy();
                if (copy == null)
                {
                    MeritModSubModule.LogError("[职位] 老兵金框：材质复制失败，本兵跳过", new Exception("CreateCopy 返回 null"));
                    return;
                }

                copy.SetTexture(Material.MBTextureType.DiffuseMap2, frame);
                mesh.SetMaterial(copy);

                _gilded[agent] = mesh;   // 登记：这块牌子已经是金框了（原生重建牌子时会自动重换）

                _gildedCount++;
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    MeritModSubModule.LogInfo("[职位] 老兵金框已生效：" + _goldFrameSource
                        + "；尺寸/位置/按住 Alt 的时机全部保持原生");
                }
                else if (_gildedCount % 5 == 0)
                {
                    MeritDebug.Log("职位", "[职位] 老兵金框：本场已换 " + _gildedCount + " 位老兵的牌子");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 老兵金框：换贴图失败（本兵跳过）", ex);
            }
        }

        /// <summary>
        /// 造"金框贴图"：**读原生那张原图 → 近黑像素改金 → 同尺寸造一张新的**（不新增资源文件）。
        /// 取不到就返回 null（调用方保持原生贴图；每一步失败都打日志，不静默）。
        /// </summary>
        private static Texture GetGoldFrame()
        {
            if (_goldFrameTried) return _goldFrame;
            _goldFrameTried = true;

            try
            {
                Texture original = Texture.GetFromResource(BorderTextureResource);
                if (original == null)
                {
                    MeritModSubModule.LogError("[职位] 老兵金框：取不到原生边框贴图 " + BorderTextureResource + "，本场不改贴图",
                        new Exception("Texture.GetFromResource 返回 null"));
                    return null;
                }

                int w = original.Width;
                int h = original.Height;
                if (w <= 0 || h <= 0)
                {
                    MeritModSubModule.LogError("[职位] 老兵金框：原生贴图尺寸异常 " + w + "×" + h, new Exception("尺寸非法"));
                    return null;
                }

                byte[] pixels = new byte[w * h * 4];
                original.GetPixelData(pixels);

                LogAnalysis(pixels, w, h);   // 一次性诊断（文字图 + 统计 + 采样字节）

                int dark = 0;
                for (int i = 0; i + 3 < pixels.Length; i += 4)
                {
                    byte a = pixels[i + 3];
                    if (a <= 8) continue;
                    if (pixels[i] < DarkThreshold && pixels[i + 1] < DarkThreshold && pixels[i + 2] < DarkThreshold)
                    {
                        // ⚠️ 按 BGRA 写入（若游戏里金边变蓝 ⇒ 实际是 RGBA，把这两行顺序换一下即可）
                        pixels[i] = 64;        // B
                        pixels[i + 1] = 205;   // G
                        pixels[i + 2] = 255;   // R
                        dark++;
                    }
                }

                if (dark == 0)
                {
                    MeritModSubModule.LogInfo("[职位] 老兵金框：原图里一个近黑像素都没有 ⇒ **那道黑边不是这张贴图画出来的**，"
                        + "本次不改贴图（请看上面的文字图诊断）");
                    return null;
                }

                Texture gold = Texture.CreateFromByteArray(pixels, w, h);
                if (gold != null && gold.IsLoaded())
                {
                    _goldFrame = gold;
                    _goldFrameSource = "原生边框贴图重着色（近黑→金 " + dark + " 像素，" + w + "×" + h + "，CreateFromByteArray）";
                    return _goldFrame;
                }

                MeritDebug.Log("职位", "[职位] 老兵金框：CreateFromByteArray 不可用，改试 CreateFromMemory(DDS)");
                Texture gold2 = Texture.CreateFromMemory(BuildDds(pixels, w, h));
                if (gold2 != null && gold2.IsLoaded())
                {
                    _goldFrame = gold2;
                    _goldFrameSource = "原生边框贴图重着色（近黑→金 " + dark + " 像素，" + w + "×" + h + "，CreateFromMemory/DDS）";
                    return _goldFrame;
                }

                MeritModSubModule.LogError("[职位] 老兵金框：两种运行时造贴图都失败 ⇒ 牌子仍是原生黑边",
                    new Exception("CreateFromByteArray 与 CreateFromMemory 都不可用"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 老兵金框：造贴图异常（本场不改贴图）", ex);
            }
            return _goldFrame;
        }

        /// <summary>
        /// 一次性诊断：把原生边框贴图打成**文字图**（我看不了图片，只能这样看）+ 像素统计 + 采样点原始字节。
        /// `#` = 近黑不透明、`O` = 其它不透明、`.` = 透明。
        /// </summary>
        private static void LogAnalysis(byte[] px, int w, int h)
        {
            if (_analysisLogged) return;
            _analysisLogged = true;

            try
            {
                int dark = 0, opaque = 0, clear = 0;
                for (int i = 0; i + 3 < px.Length; i += 4)
                {
                    byte a = px[i + 3];
                    if (a <= 8) { clear++; continue; }
                    opaque++;
                    if (px[i] < DarkThreshold && px[i + 1] < DarkThreshold && px[i + 2] < DarkThreshold) dark++;
                }

                MeritModSubModule.LogInfo("[职位] 边框贴图诊断（一次性）：" + w + "×" + h
                    + "，近黑 " + dark + " px、不透明 " + opaque + " px、全透明 " + clear + " px"
                    + "（下面 16×32 文字图：# = 近黑、O = 不透明、. = 透明）");

                const int rows = 16;
                const int cols = 32;
                for (int r = 0; r < rows; r++)
                {
                    StringBuilder line = new StringBuilder(cols + 24);
                    line.Append("[职位] 边框贴图#").Append(r.ToString("00")).Append('|');
                    for (int c = 0; c < cols; c++)
                    {
                        int x = (int)((c + 0.5) * w / cols);
                        int y = (int)((r + 0.5) * h / rows);
                        int i = (y * w + x) * 4;
                        if (i + 3 >= px.Length) { line.Append('?'); continue; }
                        byte a = px[i + 3];
                        if (a <= 8) line.Append('.');
                        else if (px[i] < DarkThreshold && px[i + 1] < DarkThreshold && px[i + 2] < DarkThreshold) line.Append('#');
                        else line.Append('O');
                    }
                    line.Append('|');
                    MeritModSubModule.LogInfo(line.ToString());
                }

                MeritModSubModule.LogInfo("[职位] 边框贴图采样字节：正上=" + SampleBytes(px, w, h, w / 2, 2)
                    + " 左上1/8=" + SampleBytes(px, w, h, w / 8, h / 8)
                    + " 中心=" + SampleBytes(px, w, h, w / 2, h / 2));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("职位", "[职位] 边框贴图诊断失败（不影响功能）：" + ex.Message);
            }
        }

        private static string SampleBytes(byte[] px, int w, int h, int x, int y)
        {
            try
            {
                if (x < 0 || y < 0 || x >= w || y >= h) return "越界";
                int i = (y * w + x) * 4;
                if (i + 3 >= px.Length) return "越界";
                return "(" + px[i] + "," + px[i + 1] + "," + px[i + 2] + "," + px[i + 3] + ")";
            }
            catch { return "err"; }
        }

        /// <summary>把 BGRA 像素包成未压缩 DDS（`CreateFromMemory` 的兜底格式）</summary>
        private static byte[] BuildDds(byte[] pixels, int width, int height)
        {
            int headerSize = 128;
            byte[] dds = new byte[headerSize + pixels.Length];

            WriteAscii(dds, 0, "DDS ");
            WriteInt(dds, 4, 124);                       // dwSize
            WriteInt(dds, 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);  // CAPS|HEIGHT|WIDTH|PIXELFORMAT|LINEARSIZE
            WriteInt(dds, 12, height);
            WriteInt(dds, 16, width);
            WriteInt(dds, 20, width * 4);                // pitch
            WriteInt(dds, 24, 0);                        // depth
            WriteInt(dds, 28, 0);                        // mipmaps
            WriteInt(dds, 76, 32);                       // ddspf.dwSize
            WriteInt(dds, 80, 0x1 | 0x40);               // DDPF_ALPHAPIXELS | DDPF_RGB
            WriteInt(dds, 84, 0);                        // fourCC
            WriteInt(dds, 88, 32);                       // bitcount
            WriteInt(dds, 92, 0x00FF0000);               // R mask
            WriteInt(dds, 96, 0x0000FF00);               // G mask
            WriteInt(dds, 100, 0x000000FF);              // B mask
            WriteInt(dds, 104, unchecked((int)0xFF000000));   // A mask
            WriteInt(dds, 108, 0x1000);                  // DDSCAPS_TEXTURE

            Buffer.BlockCopy(pixels, 0, dds, headerSize, pixels.Length);
            return dds;
        }

        private static void WriteAscii(byte[] buffer, int offset, string text)
        {
            for (int i = 0; i < text.Length; i++) buffer[offset + i] = (byte)text[i];
        }

        private static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static MissionAgentLabelView GetLabelView()
        {
            Mission mission = Mission.Current;
            if (mission == null) return null;
            return mission.GetMissionBehavior<MissionAgentLabelView>();
        }

        /// <summary>反射拿原生那块 `_agentMeshes`（`Dictionary&lt;Agent, MetaMesh&gt;`；用 `IDictionary` 免泛型转换坑）</summary>
        private static IDictionary GetAgentMeshes(MissionAgentLabelView view)
        {
            try
            {
                if (!_fieldSearched)
                {
                    _fieldSearched = true;
                    _agentMeshesField = typeof(MissionAgentLabelView).GetField(AgentMeshesFieldName,
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_agentMeshesField == null)
                    {
                        MeritModSubModule.LogError("[职位] 老兵金框：找不到原生字段 " + AgentMeshesFieldName
                            + "（原生改过？⇒ 金框不可用，其余功能不受影响）", new Exception("反射字段为 null"));
                    }
                }
                if (_agentMeshesField == null || view == null) return null;
                return _agentMeshesField.GetValue(view) as IDictionary;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[职位] 老兵金框：读原生牌子表异常", ex);
                return null;
            }
        }

        private static bool IsVeteran(Agent agent)
        {
            try
            {
                return MeritVeteranBinder.IsBoundVeteran(agent);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsEnabled()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            return cfg == null || cfg.MeritCombatRoleSystemEnabled;
        }
    }
}
