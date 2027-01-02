# MeritMod · 侍从功勋管理器（Bannerlord Mod）

给《骑马与砍杀2：霸主》加一整套「士兵有名有姓」的玩法。

## 这是什么

- **全士兵建档 + 战功**：每个兵一条档案，战功决定谁先死、谁先升级、谁先被遣散；受伤越多越容易死，战功越高越命硬。
- **侍从体系**：把功臣兵晋为侍从（可独立带队、听指令烧村 / 巡逻 / 驻守 / 斩首 / 募兵，回来会向你汇报）。
- **荣军院**：安置侍从、驻军、护民队、忠诚度、酒馆收入（驻军不吃粮草，只扣军饷）。
- **附庸家族 / 骑士领**：封出去的家族真正建队打仗，骑士领有独立驻军与调动。
- **村庄扩展**：武力占领村庄、村庄主权、大地图号牌刷新。
- **军务台**：从部队界面一键打开侍从档案 / 士兵功勋 / 战斗职位 / 调度台。

## 兼容的游戏版本

`v1.3.15` / `v1.4.5` / `v1.4.6` / `v1.4.7` / `v1.4.8` / `v1.5.7`。

同一份源码编译出**六个** dll，全部放在 `bin\Win64_Shipping_Client\`，由 `Bannerlord.ModuleLoader` 按你的游戏版本自动加载 —— **不要手动删其中任何一个**，删了会导致加载失败。

**界面面板模板**：`PrefabTemplates\Panels\*.v1.3.xml` / `*.v1.4.xml` 是两套母本，发布包取 v1.4 母本；**v1.4.5–v1.5.7 共用 v1.4 GUI**（v1.5.7 复用 v1.4 prefab，已对照 1.5.7 原生 prefab 锚点；`PrefabTemplates\参考_v1.5原生\` 为对照样本，不参与构建）。

## 前置 Mod

`Bannerlord.Harmony` · `Bannerlord.ButterLib` · `Bannerlord.UIExtenderEx` · `Bannerlord.MBOptionScreen`（MCM）

缺任何一个，游戏启动时会直接报缺模块。

## 安装

1. 把 `MeritMod` 文件夹放进 `Mount & Blade II Bannerlord\Modules\`。
2. 在启动器里确认上面四个前置都已启用（加载顺序由模块依赖声明决定，一般无需手动调整）。
3. ⚠️ **面板与 dll 只在游戏启动时读一次**：更新后必须**完全退出游戏再启动**（读档 / 重开面板都不算）。

## 编译

| 项 | 要求 |
|---|---|
| 语言 / 框架 | C# 12（`LangVersion 12.0`）/ .NET Framework 4.8 |
| 工具链 | .NET SDK 8.0.403（见 `global.json`）或 VS2022 的 MSBuild 17.x |
| 参考 DLL | **仓库不含游戏 DLL**；需自建 `..\..\版本参考DLL\v1.3`、`v1.4`、`v1.5` 三个目录（`RefDllDir` 以仓库根再向上一级为基准） |
| 工程 | `Projects\MeritMod_v1.3.15 / v1.4.5 / v1.4.6 / v1.4.7 / v1.4.8 / v1.5.7.csproj` |
| 产物 | `BuildOutput\ReleasePack\bin\Win64_Shipping_Client\MeritMod.v<版本>.dll` |

三个容易踩的点：

1. **参考目录名不带小版本**：v1.3.15 用 `版本参考DLL\v1.3`，v1.4.x 用 `v1.4`，**v1.5.7 用 `v1.5`**。
2. `RefDllDir` 写的是 `..\..\版本参考DLL\...`，MSBuild 按 csproj 所在目录 `Projects\` 解析 ⇒ 落在**仓库根的上一级**目录（与仓库同级）。
3. 「自备游戏安装」不等于能直接编：游戏 DLL 分散在 `bin\Win64_Shipping_Client`、`Modules\Native`、`Modules\SandBox` 等处，要按各 csproj 的 `<HintPath>` 补进上面三个参考目录。

命令示例：

```powershell
foreach ($v in 'v1.3.15','v1.4.5','v1.4.6','v1.4.7','v1.4.8','v1.5.7') {
  MSBuild "Projects\MeritMod_$v.csproj" /t:Rebuild /p:Configuration=Release /p:Platform=x64
}
```

> 可选：`build_pack.ps1` 的 [4/4] 会读回各 dll 的 `GameVersion`，需要 `ilspycmd`（`dotnet tool install --global ilspycmd`）；未安装时脚本会跳过该步并提示。

## 反馈问题

请用仓库的 **Issue** 模板（先搜一下有没有重复），务必带上：

- Mod 版本（启动器里显示的版本号）
- 日志：`Modules\MeritMod\logs\MeritMod.log`，以及 `C:\ProgramData\Mount and Blade II Bannerlord\logs\rgl_log_*.txt`
- 复现步骤：做了什么 → 看到什么 → 期望什么
- 你的 Mod 列表（尤其是同样改战斗 / 部队 / 上限的 Mod）

## 想参与开发

读 [`CONTRIBUTING.md`](CONTRIBUTING.md)。共创先选路——**子 Mod（以 MeritMod 为前置、与官方共存）**还是**衍生版（修改本体、与官方不共存）**；版本号写法、GitHub 仓库做法、Fork/PR 说明见 [`CO-CREATION.md`](CO-CREATION.md)。外部贡献者可以只改一小块而不碰全局 —— 文档里写清了哪些能改、哪些要先问。

## 技术文档

`技术文档/` 按功能收录实现说明（49 篇）：索引见 [`技术文档/_功能索引.md`](技术文档/_功能索引.md)，改动影响面见 [`技术文档/_功能树.md`](技术文档/_功能树.md)。文中提到的「内部交接记录 / 内部记录 / 内部开发规范 / 内部设计文档」等是维护者内部资料，未随仓库公开；相关技术结论已写在正文里。各篇开头的「最后核对版本/日期」是撰写时的快照，**当前版本以本 README 与源码为准**。

## 仓库里的二进制文件

`packages\Newtonsoft.Json*\`（csproj 用 HintPath 引用）与 `LoaderLib\Bannerlord.ModuleLoader.MeritMod.dll`（按游戏版本加载对应 dll 的 loader）是**编译 / 运行必需**，刻意留在仓库里以保证「clone 下来就能编、装上就能跑」。

它们不是本项目的原创代码，各自遵循原始许可（清单与版本见 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)）；游戏本体 DLL 与反编译源码**不在本仓库**。

## 许可

**MIT License** —— 允许使用、修改、分发、再分发与商用（保留署名、版权声明与许可文件）。

完整条款见 [`LICENSE`](LICENSE)，大白话说明见 [`LICENSE-FAQ.md`](LICENSE-FAQ.md)。

**署名与致谢**：二次发布 / 整合时请在 mod 简介与展示场合加一节「致谢」，注明原作者「巴旦尼亚费奥纳总冠军（xyuan61）」与原项目链接（社区约定，非 MIT 法律条件）；详见 [`NOTICE.md`](NOTICE.md)。


## 致谢

- TaleWorlds 与《骑马与砍杀2》本体 API
- Harmony / ButterLib / UIExtenderEx / MBOptionScreen 四个前置的作者
- 大地图区域划分：思路参考 Artem's Better UI Visuals（阿特姆 UI 焕新）用泰森多边形给王国上色；本项目自行实现，只借鉴思路，未使用对方的文件、代码或美术资源
- 所有反馈 Bug、帮忙测试、写攻略的玩家

## 链接

- 官网：https://xyuan61.top
- B 站：https://space.bilibili.com/3493265775003723
- 爱发电：https://ifdian.net/a/XYuan61
- QQ 群：https://qm.qq.com/q/MXOFWuPisI

## 元信息

| 项 | 内容 |
|---|---|
| 作者 | 巴旦尼亚费奥纳总冠军（xyuan61）、小轩、小烬、小辕、小汐 |
| 当前版本 | v0.7.0_c3（内测） |
| 下载 | 官网 / 网盘（提取码 `XYua`） |
| 许可 | MIT |
