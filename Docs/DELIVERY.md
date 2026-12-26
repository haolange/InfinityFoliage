# Infinity Foliage 交付记录

本文件按日期记录编译、运行和画面验收。系统定义见 [ARCHITECTURE.md](../ARCHITECTURE.md)，使用步骤见 [README.md](../README.md)，修改约束见 [AGENTS.md](../AGENTS.md)。

各日期小节保留当时的观察、范围和未验收项。后文里的接口说明或当次结论，不自动成为当前规格；当前行为以源码和架构说明为准。结构化记录位于 `Docs/Evidence/`；仓库不保存截图，正文提到的画面只留文字结论。

## 2026-12-26 macOS Metal 本地验收

MacBook Pro，Apple M3 Max，64 GB，macOS 27.2.1，Unity 6000.7.1f1，URP/Core 17.7.0。使用已打开的 LandscapeExample Editor。分支 `claude/determined-noether-kzodad`，基线 `388f96e`，交接点 `f1c8c87`，修复至 `25c6d74`。

### 编译与加载

Unity 使用宿主 Managed DLL 完成脚本编译和重载。最终运行中本包 C#、Burst、Metal Shader 编译错误均为 0。`FoliageLogicAsserts.Evaluate` 无异常，三个 Shader 各 5 个 Pass，ShaderUtil 均报告支持且无错误。12 个计算核均支持。基线与交接点都复现过主光初始化异常和三个 Shader 的 `VertexPositionInputs` 错误。修复并重载后，`MissingMethodException` 和连续的 Blitter 异常均未再出现。宿主另有 `VTPhysicalNormal` 跨原生 Pass 使用 memoryless 资源的日志。

### 运行与画面

已备份场景和生成资产，按 BuildTerrainTree、BuildTerrainGrass 顺序重建并保存 Scene_PBR，删除其旧 index 及 meta。宿主原场景已保存 Soft 主光和 CPU 覆盖，URP 资产为 3 级联。验收在 Play 临时切换后端和级联，退出后核实场景与设置。以下均为 Metal，另列设备限制。

| 项目 | 结论与证据 |
|---|---|
| A | 通过。请求 GPU 后实际后端 GPU。软阴影开关与无附加数据、管线设置、低中高质量共 10 组，结果与 URP 17.7 一致。 |
| B | 通过。Terrain 遮挡开、HZB 关，三个机位 × Temporal 和 Distance × 92 段。Temporal 等待至少 1 秒。可见 3,604 / 1,768 / 2,670，逐段数量、实例顺序、淡化侧和权重差均为 0，非法权重与可见遗漏均为 0。单采样深度开启 HZB 后六次快照均为子集，Distance 剩 2,764 / 1,515 / 2,303。冻结时间并隐藏草，三机位 CPU、GPU、GPU+HZB 的 RGB 逐像素相同。转开 175° 再转回，首帧至第三帧均无可见缺树。 |
| C | 通过。四级联，CPU/GPU × 两种模式各 75 帧，每帧 0.35 m，含中途转向和转回。逐帧核对颜色和四级联的候选、成对权重与投射，错误 0，画外投射非零。停下及瞬移时 Temporal 过渡对均归零，Distance 直接使用新位置的权重。双相机同帧分别可见 3,604 / 441，两个 renderId 各自匹配 packedRender。 |
| D | 通过。逐种、逐页比对 71,829 株，XZ 最大误差 5.53 mm，64 m 内 10,363 株最大 5.36 mm。参考机位两版 Forward 均为 9,695 株。行走和转向抽帧未见整格跳变。 |
| E | 通过。60° / 15° × 1 / 2 / 4 级联，混合与纯草各 6 组。纯草关闭内置 Terrain 树草和其余投射体，确认进入自建图路径。60° 四级依次 1,130 / 3,732 / 9,695 / 8,565 株，15° 为 1,130 / 4,738 / 9,695 / 9,695。前 N 级连续，超出 N 的列表为空。 |
| F | 通过。16 株/㎡ 场景在 256 / 64 / 8 / 0 MiB 下的峰值分别为 11,534,296 / 11,534,296 / 8,388,568 / 4,194,256 B。0 预算仅基础层，细节页 0。走动、瞬移、密度 1→0.45→1 各 120 帧，最高帧间隔 17.66 ms。实景每档另做 5 轮启停，停用后 0 B，切场景、退出 Play 无 Native 或 ComputeBuffer 泄漏日志。实景截图与启停混测曾出现长帧，独立密度复测未复现。 |
| G | 通过。Frame Debugger 实景 1,160 个事件，树计算在 1–11，接着 12–648 为连续绘制。开启 HZB 后增加帧尾 2 次计算。计数器确认绑定阴影图前已完成全部 11 次，10 万、100 万树为 13 次，符合 7 + 2L。 |
| H | 骁龙 8 Gen 1 顶点对照未验收：无设备。 |
| I | 六个场景完成。各阶段至少 128 个有效样本。10 万树的 GPU 活跃时间均值上升，分项见下。 |

Windows DX12、Windows Vulkan、骁龙 8 Gen 1 Android Vulkan 均未验收：无设备。三平台需复验 A、B，并补各自适用项。

### 性能

固定机位 (406.5, 16.4, 229.5)，Euler (0, 309.37, 0)，1566×881，4× MSAA，树距离 512 m，阴影 128 m、4 级联，草影设置按各版执行，改后为默认前 2 级。树用 Terrain 遮挡、GPU Temporal，关闭 HZB 和快照。合成场景复用 512 m Terrain，树用 15 种、种子 7821，草用 7 种、分辨率 512。基线临时套用与正式修复相同的主光及 Shader 入口适配才能在本机运行，采后撤销。

表内时间为均值 / P95，单位 ms。CPU 为主线程录制区间，Batch 合并 PreZ 与 Forward。基线逐级联的额外 Cull、Pack 计入阴影列。总计逐帧相加，P95 取排序后第 ⌈0.95N⌉ 个样本。

| 场景 | 版本 | 帧 | Cull | Pack | Batch | 主光 | CPU 合计 |
|---|---|---:|---:|---:|---:|---:|---:|
| 实景 | 前 | 130 | 0.118/0.130 | 0.100/0.112 | 0.288/0.306 | 1.175/1.245 | 1.681/1.762 |
| 实景 | 后 | 200 | 0.045/0.061 | 0.085/0.105 | 0.119/0.160 | 0.157/0.206 | 0.406/0.519 |
| 1 万树 | 前 | 130 | 0.104/0.128 | 0.101/0.118 | 0.248/0.281 | 0.983/1.102 | 1.436/1.608 |
| 1 万树 | 后 | 130 | 0.025/0.029 | 0.006/0.007 | 0.066/0.081 | 0.136/0.157 | 0.233/0.265 |
| 10 万树 | 前 | 130 | 0.108/0.119 | 0.133/0.140 | 0.271/0.285 | 1.170/1.210 | 1.683/1.747 |
| 10 万树 | 后 | 130 | 0.028/0.040 | 0.007/0.009 | 0.067/0.082 | 0.146/0.172 | 0.248/0.296 |
| 100 万树 | 前 | 130 | 0.109/0.135 | 0.122/0.150 | 0.238/0.286 | 1.086/1.306 | 1.555/1.872 |
| 100 万树 | 后 | 130 | 0.026/0.031 | 0.007/0.008 | 0.068/0.089 | 0.146/0.178 | 0.247/0.307 |
| 草 4 株/㎡ | 前 | 130 | 0.032/0.053 | 0.003/0.004 | 0.092/0.107 | 0.406/0.463 | 0.533/0.617 |
| 草 4 株/㎡ | 后 | 200 | 0.033/0.057 | 0.074/0.130 | 0.078/0.165 | 0.048/0.094 | 0.233/0.417 |
| 草 16 株/㎡ | 前 | 130 | 0.024/0.036 | 0.003/0.004 | 0.056/0.081 | 0.265/0.319 | 0.348/0.418 |
| 草 16 株/㎡ | 后 | 200 | 0.046/0.061 | 0.069/0.089 | 0.072/0.086 | 0.044/0.054 | 0.231/0.429 |

Unity GPU 计时器返回零，改用 Instruments Metal System Trace。按帧归集植被编码器的活动区间，分项累加对应的计算或顶点、片元时间，包含分片执行。GPU 活跃取这些时间区间的并集，重叠部分只计一次，范围仅含植被。CPU 和 GPU 分轮采样。实景、10 万树和两档草采用移除计时代码后的复采。最终 HZB 修复复验了 A、B，性能场景关闭 HZB。

| 场景 | 版本 | 帧 | 树 Compute | PreZ | Forward | 阴影 | GPU 活跃 |
|---|---|---:|---:|---:|---:|---:|---:|
| 实景 | 前 | 138 | 4.277/6.427 | 0.957/1.573 | 1.266/1.837 | 2.906/4.433 | 6.860/10.967 |
| 实景 | 后 | 164 | 0.130/0.171 | 1.385/2.016 | 1.935/2.747 | 2.755/3.650 | 5.152/7.113 |
| 1 万树 | 前 | 128 | 4.159/6.765 | 0.796/1.090 | 1.063/1.482 | 3.227/5.616 | 6.842/11.244 |
| 1 万树 | 后 | 138 | 0.105/0.163 | 1.073/1.794 | 1.384/2.139 | 3.906/6.425 | 5.947/9.466 |
| 10 万树 | 前 | 128 | 4.421/4.874 | 2.775/3.033 | 3.250/3.420 | 15.021/15.861 | 15.529/18.703 |
| 10 万树 | 后 | 174 | 0.191/0.565 | 2.688/2.760 | 3.017/3.088 | 13.187/13.320 | 16.701/17.223 |
| 100 万树 | 前 | 157 | 9.472/9.769 | 32.721/33.770 | 49.290/51.129 | 157.259/159.003 | 158.620/160.618 |
| 100 万树 | 后 | 157 | 1.021/1.033 | 21.843/22.577 | 41.519/46.572 | 164.073/167.273 | 150.953/156.878 |
| 草 4 株/㎡ | 前 | 135 | 0.000/0.000 | 1.640/2.865 | 2.079/3.500 | 4.401/5.829 | 6.570/9.716 |
| 草 4 株/㎡ | 后 | 152 | 0.000/0.000 | 2.688/4.524 | 3.027/4.620 | 1.754/2.500 | 5.420/8.796 |
| 草 16 株/㎡ | 前 | 152 | 0.000/0.000 | 5.381/5.968 | 5.231/5.553 | 14.039/14.577 | 19.350/19.933 |
| 草 16 株/㎡ | 后 | 165 | 0.000/0.000 | 6.168/7.097 | 5.292/5.645 | 3.508/3.485 | 10.043/11.054 |

| 场景 | Dispatch 前→后 | 草 Draw 前→后 | 树 Draw 前→后 | 树 ComputeBuffer 合计 B 前→后 | 草实例缓冲 B 前→后 |
|---|---:|---:|---:|---:|---:|
| 实景 | 1010→11 | 360→321 | 1219→805 | 4,693,920→857,408 | 4,597,056→574,632 |
| 1 万树 | 1010→11 | 0 | 1219→805 | 6,344,456→1,142,208 | 0 |
| 10 万树 | 1470→13 | 0 | 1219→805 | 50,190,780→10,193,328 | 0 |
| 100 万树 | 1485→13 | 0 | 1219→805 | 724,173,028→100,632,288 | 0 |
| 草 4 株/㎡ | 0 | 378→350 | 0 | 0 | 23,067,328→2,883,416 |
| 草 16 株/㎡ | 0 | 378→350 | 0 | 0 | 92,269,056→11,533,632 |

Draw 包含深度、颜色和阴影。缓冲按驻留组件持有的 ComputeBuffer 去重，草按实例缓冲实际容量统计。`SystemInfo.maxGraphicsBufferSize` 为 41,747,087,360 B。

10 万树 GPU 活跃均值从 15.529 增至 16.701 ms，首次测得 16.810 ms，复采 P95 从 18.703 降至 17.223 ms。各阶段用时合计从 25.467 降至 19.083 ms，重叠量从 9.938 降至 2.382 ms。按提交二分派发顺序，`d0e5830` 首次在绑定阴影图前合并全部 View 的准备，轨迹由级联间穿插计算变为集中计算。此处保留 C5。二分依据为代码中的派发顺序，中间提交未逐版跑 GPU 计时。百万树阴影分项也有上升，GPU 活跃均值下降。

### 修复与收尾

| 提交 | 类型 | 现象、原因与改法 |
|---|---|---|
| `92fc132` | 实现 | URP 17.7 移除旧内部方法导致主光静态初始化失败。按灯光和管线的质量设置计算软阴影参数。 |
| `ca61dac` | 实现 | 三个着色器在定义顶点输入前引入依赖，统一从 URP Core 引入。 |
| `43925d2` | 资产 | 重存 LFS Mesh Asset，只移除空的 numLOD、numSections 并更新两处空 LOD 数组拼写。 |
| `c134135` | 实现 | 首机位 Temporal 可见 3,604，旧写法漏 1,790。Compact 的高半区排名单独加低字前缀，复测遗漏 0。 |
| `b4b3b47` | 参数 | 向下量化后取区间起点，近处 13 株超过 1 cm。页原点内移半步，同步解码说明及断言，超限 0。 |
| `c0484dc` | 实现 | 按提交二分定位 `a9144b0` 引入分层逐格除法。密集草 CPU 合计回退，改为按层及页内行列顺序合并 run。16 株/㎡ 各 200 帧复测 Pack 均值 0.372→0.069 ms，Draw 仍为 350。 |
| `25c6d74` | 实现 | Metal 底部原点深度的首末行平均眼距为 31 / 1,024 m，旧投影 Y 系数为负。第三机位 HZB 开关对比有 96,151 个像素的 RGB 平均绝对差超过 20/255。直接按纹理原点定向后差异为零。 |

未启用平台降级。相对 `f1c8c87`，源文件、程序集和依赖新增 0，核 12，运行完成点 Prepare / TreeField / GrassPage 为 3 / 2 / 1，草页先检查 IsCompleted。原有 Runtime 断言 5 处和 Editor Bake 1 处另计。绘制调用 3 处。无 GraphicsBuffer、资产版本、平台绘制分支或默认值变化。公开字段、菜单、着色器名、材质属性与架构章节保持原样。临时场景、脚本、采样代码和媒体已清理。

## 2026-12-25 性能收敛

基线 `388f96e`。范围为树的可见性与打包、草的编码、驻留与绘制、资产布局和残留清理。结构见 `ARCHITECTURE.md` 第 4 至 9 节。

本轮环境没有 Unity。**真实 Editor 编译、Burst 编译、画面、Frame Debugger、真机与性能全部未验收。** 下面的离线结果只说明逻辑成立。

### 行为变化

- 树和草都要重新执行 Build 命令并保存场景。旧资产与旧序列化字段不再读取。
- Distance 淡化在视点跳变的当帧就按该位置给出权重，之前会硬切一帧。
- 草的消退层在撒点时选定。消退比例仍为 `1 - _ScaleDensity`，具体哪一株先消退与之前不同。
- 草投影默认只到前两级级联，由 `grassShadowCascades` 控制。
- 草的高度与格盒计入 Terrain 的 Y 位置。Terrain 的 Y 不为 0 时，之前的草会停在错误高度。
- 关闭 `drawGrass` 后不再剔除和打包草。
- 单个 Terrain 最多约 419 万棵树，并受设备单个缓冲上限约束。超出的树种报错并跳过，其余照常绘制。

### 修正的既有问题

- Terrain 尺寸不等于 `heightmapResolution - 1` 米时，草的格盒、距离和高度都会错位，超出部分的树会挤进最后一格。现在统一按 `TerrainData.size` 计算。
- 树的格按顶面中心判断距离，格较大或绘制距离较短时，会剔掉相机附近的树。现在按最近点判断。
- 相机站在凹地里时，所在格会被地形遮挡误剔。
- 树离开画面后保留旧 LOD，走近再转回来会先显示粗模。
- 草的视锥测试不含草叶伸出格盒的部分，屏幕下沿的草尖会提前消失。

### 离线编译

| 项目 | 结果 |
|---|---|
| Runtime 与 Editor，C# 9，Unity API 替身 | 零错误 |
| 12 个 kernel，DXC 输出 DXIL 与 SPIR-V | 通过，SPIR-V 经校验 |
| 320 个 Pass 变体的顶点与片元 | 通过。`TreeBrak` 的 Stable 变体不含 `discard` |

### 离线执行

kernel 在软件 Vulkan（lavapipe）上执行，C# 为普通 .NET 执行，不经过 Burst。

| 项目 | 结果 |
|---|---|
| `FoliageLogicAsserts` | 通过，无 Native 与缓冲泄漏 |
| 树，改前与改后，1 万棵 6 树种 60 帧 | 可见集合一致。权重只在 Distance 的首帧与视点跳变帧不同，原因见上。Temporal 有 1 棵重新入画的树不再从旧 LOD 淡入 |
| 树，GPU 与 CPU，1 万、10 万、100 万棵 | 数量与索引一致。10 万棵 Distance 的 397 万条里有 18 条权重相差 1/255 |
| 草，改前与改后逐株对应 | 240 万株一致。最大位置误差 7.8 毫米 |
| 草，被跳过的实例 | 全部为零面积 |
| 草，级联归属 | 级联数 1、2、3、4，太阳高度角 20 至 80 度，可见草的影子都落在采样到它的级联 |
| 草，随机启停、改密度与预算、Job 延迟完成 | 无泄漏，最终结果与重新加载一致 |
| 实例解码的 HLSL | 与参考矩阵一致 |
| 可见性真值，树 | Terrain 512 与 1000 米，CPU 与 GPU：视线内的树无遗漏。修正前 1000 米漏 401 棵次 |
| 可见性真值，草 | Terrain 300 至 1000 米：可见草叶无遗漏 |
| 设备缓冲上限调低 | 只丢超限的树种与草页，其余照常绘制，无泄漏 |

### 离线计数

| 项目 | 改前 | 改后 |
|---|---|---|
| Dispatch 每帧，1 万棵 6 树种 4 级联 | 约 320 | 约 11 |
| 树的 GPU 缓冲，同上 | 6.07 MiB，约 497 个 | 0.98 MiB，24 个 |
| 树的 GPU 绘制次数每帧，同上 | 387 | 255 |
| 草的实例缓冲，3 种草 | 23.59 MiB | 2.95 MiB |

### 清理

删除只被断言引用的旧实现、空头文件和资产版本号，修正公开 API 拼写，移除 `Docs/Evidence` 的截图。Nature Renderer 入口与风参数别名按用户要求保留。

## 2026-10-28 修改约束

在 `AGENTS.md` 补上完整交付、歧义处理和迭代后的文档回写。`ARCHITECTURE.md` 本轮没有结构变化。仓库中没有 `DESIGN.md`，本次也没有新增。

本轮没有修改运行时、着色器或烘焙代码，没有启动 Editor，也没有新的画面或 Frame Debugger 记录。

## 2026-10-27 文档

依据现行 Runtime、Editor 与 Shader 重写根目录 `ARCHITECTURE.md`、`AGENTS.md` 和 `README.md`。仓库中没有 `DESIGN.md`，本次也没有新增。

本轮没有修改运行时、着色器或烘焙代码，没有启动 Editor，也没有新的画面或 Frame Debugger 记录。文档与源码的对应关系来自阅读现行实现，不构成新的渲染验收。

## 2026-10-23 Alpha clip 零阈值修复与阴影覆盖状态

场景草、树叶及 cross 材质普遍保存 `_AlphaThreshold=0`。原片元 `clip(alpha - threshold)` 在 alpha=0 / threshold=0 时不会丢弃，因为 `clip` 只拒绝负值；无 MSAA 的颜色、PreZ 和单采样阴影均可能保留透明背景。4× MSAA 的颜色 AlphaToMask 会掩盖该边界问题。首轮只检查阈值 0.5，并补三处阴影 `AlphaToMask Off`，没有覆盖场景实际零阈值，不能据其“无 MSAA 未复现”结论认定场景已修好。

正式修复在 TreeLeave、Grass 的普通 / 实例 Forward、FoliageDepth、普通 ShadowCaster 和 FoliageShadow 统一使用 `clip(alpha > 0.0 ? alpha - _AlphaThreshold : -1.0)`。仅新增完全透明 texel 的拒绝，正 alpha 的阈值比较保持原样；没有替用户把零阈值改为 0.5，没有改材质、纹理或新增 MSAA 变体。Grass Nature Renderer procedural Forward / ShadowCaster 共用相同片元。保留颜色 / PreZ 的 AlphaToMask，并显式关闭两种树叶阴影和普通草阴影的 AlphaToMask，避免零输出 alpha 清空覆盖；草实例阴影已有正确状态。

目标 Editor / Metal 的正式 pass GPU 验证覆盖 alpha `0 / 0.25 / 0.75 / 1`、阈值 `0 / 0.5`、1× / 4× MSAA、普通 / 实例及 Grass Nature Renderer 压缩实例变体，共 40 例：修复前 15 例失败，修复后全部通过。使用原场景 `M_Poplar_leaves`、`M_grass_meadow_03` 的材质副本和原纹理、保留阈值 0，在完全相同视图下各画 Forward / ShadowCaster；216² 内部区域的背景像素从修前 0，变为树叶 25,540、草 28,629，颜色与阴影相同，证明透明背景实际被拒绝。紫色是被拒绝后露出的 clear color。该对照是正式材质 / 纹理在受控 quad 的绘制，不冒充整场景同帧截图或 depth-only atlas 读回。

证据：[像素与编译记录](Evidence/alpha-clip-verification.json)、原场景材质修前 / 修后对照。原 Scene_PBR 也已进入 Play，实际 CPU 树和草可绘制；场景仍有暗部，本项不宣称修复所有树冠亮度问题。PreZ 另用其深度结果遮挡深度测试后方的不透明 quad，8 例验证透明处不挡住背景、全不透明处保持遮挡；4× MSAA 的中间 alpha 保留部分样本覆盖。最终原生编译、日志与清理结果见证据 JSON。宿主 readonly database / TLS 等基础设施日志单列，不能计作渲染错误修复。

Todo：源码与场景材质核对、零 alpha 边界修复、原材质 GPU A/B、PreZ 深度、正式编译和临时文件清理逐项记录于证据 JSON。未保存宿主场景或测试设置；无 Bake、材质、设置或资产格式迁移。D3D11 / D3D12 / Vulkan 仍待相同矩阵复验。

## 2026-10-23 主光树 LOD / fade 同步与草投影

基线 `main / 68e3862`。本轮在原分支实现，无 Bake / 资产格式迁移。目标为 LandscapeExample 的 Scene_PBR，Unity 6000.6.0f1 / URP 17.6 / macOS Metal；未操作 InfinityExample 的场景、编译或运行状态。

### 行为与根因

旧树阴影已经使用所属渲染相机的位置和投影，但每级联独立维护 LOD 滞回，并在分配、Compute、Draw 三层限制为 stable 单桶。颜色正在淡化时，阴影仍会独立硬切。本轮用每相机一份 LOD / fade 状态替代级联历史：先计算颜色与各级联 caster 候选的并集，再计算一次 LOD；颜色和级联分别过滤三桶，并各自 compact index / count（GPU 为 args）。Temporal 共享档位和 alpha，Distance 按各自 index 顺序 compact 同源权重。画外树仍投影，caster 不受颜色 HZB 拒绝结果限制。首次初始化、关闭 fade、传送和投影不连续仍硬切。

相机准备以 ContextItem 的 renderId 隔离，同一次渲染只做一次。有效阴影在首个级联前准备，否则由 PreZ / Forward 准备。草页只在准备阶段非阻塞换入已完成的 scatter 结果；后续级联 / PreZ / Forward 使用相同页 buffer、offset / count 和可见格，不等待未完成的新页。草可见结果同时绑定相机及 renderId，替代组件级 frame 判据。

草新增 `castGrassMainShadows`，默认关；GrassComponent 的 `overrideMainShadows / castMainShadowsOverride` 可覆盖本 Terrain。`drawGrass` 关闭时颜色和投影均关闭。正式实例 `FoliageShadow` 复用高度、风和缩放淡出函数并执行 alpha clip、URP shadow bias / clamping。只草启用仍能自建 atlas；已有 URP atlas 时追加绘制。草仅复用所属相机可见页 / run，画外草不投影。

GPU 同机位检查还发现颜色 frustum helper 的逐步 uint 位累积路径会在本机把全部候选保留。将其改为显式平面提前拒绝后，15 个树种的 GPU 颜色位与 CPU 平面复算全部一致，同路径 CPU / GPU Distance 数量一致；没有通过加密度或回读修正结果。该观测仅限本机 Metal，不推断其他驱动也存在相同问题。

### 逐项验收

| 任务 | 结果 |
|---|---|
| T1 契约 / 基线 | main、源码、宿主资产哈希与目标日志路径已记录 |
| T2 相机准备 | 同相机各 pass 复用本次结果；两相机不同视向不串 run；阴影关闭时正常准备 |
| T3 树阴影 | CPU / GPU × Temporal / Distance 均采到非空阴影 fade；级联独立 index，无 CPU args；画外 caster 保留 |
| T4 草阴影 | 全局关、组件覆盖开、再次关、只草、已有 / 自建 atlas 均进入真实路径 |
| T5 验证 | 现有 Runtime 断言、离线编译、Editor 原生编译、真实 Game / draw / GPU 按需快照及 Frame Debugger 抽查；末次正式源码检查见证据 JSON |
| T6 文档 / 清理 | AGENTS / README 同步；临时探针和 hooks 移除，测试配置恢复，宿主资产哈希复核 |

受控路径为相机每渲染帧前进 0.35 米，75 帧后停止，每例 100 帧；50 / 75 / 95 帧按需采样。主矩阵及已有 atlas 补验合计 **48 份样本、44,417 个颜色 / 阴影共同候选配对**；LOD / 桶 / Distance 权重不一致、非空桶缺失真实 Draw、草 run 不一致、颜色 / 级联 index 资源混用、CPU args 均为 **0**。GPU 只在这些验收快照读回，正式帧没有数量读回。

| 场景 | 代表性实测 |
|---|---|
| CPU / GPU Distance，75 帧 | 两者颜色均 1,897、级联提交合计 3,460；独立级联中有颜色视锥外 caster，数量按级联合计，不等于唯一实例数 |
| Temporal / Distance 阴影淡化 | 四种 backend / 模式均有非空 FadeOut / FadeIn，实际提交匹配；阴影和颜色共享候选的桶 / 权重完全一致 |
| 草关闭 / 组件覆盖 / 再次关闭 | 代表性颜色 64 run，4 级联分别为 0 / 256 / 0 run |
| 只草与自建 atlas | 树颜色 / 阴影提交为 0，草 64 / 256 run，ownsShadowAtlas=true；Game 地面可见草投影 |
| URP 已有 atlas | 原生 caster 跟随相机，ownsShadowAtlas=false，继续追加草树阴影，配对 / run 检查通过 |
| 1 / 2 / 4 级联、双相机 | 级联独立 index，草分别复用各自相机 run；双相机不同视向均通过 |
| 默认 Terrain + HZB、切换和重启用 | 实际 GPU 运行、帧推进，无新 foliage 生产异常；本轮不宣称完成独立 HZB 单遮挡体精度 / 性能验收 |

Frame Debugger 捕获 2,354 事件。零基事件 666 为 `Landscape/Grass / FoliageShadow`，**138 instances / 1 draw**，目标 `_FoliageMainLightShadowmapTexture_4096x4096_Shadowmap`；事件 460 为 `Landscape/TreeBrak / FoliageShadow`，目标相同。Unity 将 indirect 显示为 Mesh / 0 instances，不能把该值当 args 数量或非空 fade 证据；后者由同帧提交钩子及请求时的 args / index / weight 快照验证。

证据：[结构化样本、Frame Debugger 与收尾记录](Evidence/main-shadow-verification.json)、CPU Game、GPU Game、只草 Game。图片为各独立运行的当前画面，不作时间 / 风相位完全对齐的像素比较。

### 工程检查、恢复与平台边界

离线编译直接使用宿主现有 Bee response file、Managed 引用和 Unity 自带 Roslyn，输出在临时目录；未使用失败的 NuGet / MSBuild Temp 路径。正式源码仍以目标 Editor 的原生编译和运行检查收口，具体 DLL 哈希及最终日志摘要保存在证据 JSON。没有新增测试 asmdef 或正常帧读回。 移除 Runtime 验收钩子后另以临时 Editor 控制器完成 CPU 与 GPU / HZB 正式绘制 smoke，两者 Game 相机均从第 7 帧推进到第 37 帧；控制器随后删除，最终原生编译成功（0.81 秒），新 C# / Shader error 与 Exception 均为 0。最后同步冻结快照的颜色可见性位读取，避免将画外 caster 显示为颜色可见实例。

目标原 Editor 有文件描述符耗尽 / Burst gRPC 故障，需要重启；启动还复现 DataStore 的 AppleDouble `._UDSData_0.bin` 解析崩溃，只清理了已核验 `00051607` 文件头的该伪文件，没有删除真实 UDS / Library / 缓存。一次强制关闭被自动审批拒绝，补充新启动进程、无恢复文件、未运行测试和资产哈希证据后获准；用户随后也明确授权指定目标重启。TLS、readonly database 与 OnDemand worker 连接超时作为 Editor 基础设施日志单独记录，不计作 foliage 编译或渲染通过证据。

收尾已删除临时源码、`.meta`、编译产物、探针数据与本轮生成的 AppleDouble sidecar。活动 Editor 日志移至正常日志目录 `~/Library/Logs/Unity/LandscapeExample-FoliageShadow-2026-10-23.log`，保留当前会话继续写入；仅保留本节链接的小型正式证据。宿主场景、Renderer 和 URP 资产哈希均未变化，目标 Editor 保持非 Play 状态。

本机功能通过以上限定验收；Windows D3D11 / D3D12 和 Vulkan 仍待对应平台实测。继续验证时使用相同已 Bake 场景：启用主光阴影 / 4 级联，CPU 与 GPU 各跑 Temporal / Distance 移动与停止；抽查非空阴影 fade、画外 caster、草全局关 / 组件覆盖开 / 再关，以及只草、双相机、PreZ 开关。核对同帧共同候选桶 / 权重、草 run、独立级联资源和新日志，再做 1 / 2 级联短程检查。未测平台、全场景 GPU 性能及所有机位的视觉质量不扩展为本轮通过结论。

## 2026-10-22 CPU 树 Procedural 与 Instance Bounds LOD 色

基线 `main / 349a70c`，Unity 6000.6.0f1 / URP 17.6 / Metal，使用现有 Scene_PBR。范围仅为 CPU 树提交 API、CPU args 清理和实例 Bounds 配色；保留 VisibleIndex、fade、Cull／Pack／Draw 相位和独立级联视图。不改 Shader、材质、密度、Bake 或依赖。

### 改动

CPU 的 PreZ、Forward、Shadow 共用桶提交改为 `DrawMeshInstancedProcedural(..., pack.counts[bucket], ...)`，仍先按原有规则跳过空桶；GPU 继续 `DrawMeshInstancedIndirect`。删除 CPU `WriteCounts`、args 数组副本与每帧 args 上传；静态 mesh args 模板及各视图的 indirect args buffer 均延迟到 GPU Pack 首次使用才创建。backend 切换仍销毁旧视图，释放相应 GPU args；CPU 冻结快照直接记录桶 count，不再读 args，GPU 快照按需从原 args 读取 count。

Instance Bounds 原先直接读取 TreeSector 共享的 `m_LodNow/m_ChunkMasks`，随后 SceneView 等相机 Cull 会覆盖它们；显式 Debug Camera 与“最后一次 Cull 相机”不匹配时还会跳过整组线框。现在仅在开启 Instance Bounds、所选颜色相机完成 CPU Pack 后保存该视点配套的 LOD/mask，绘制按此缓存取色；未设 Debug Camera 时明确使用 Main Camera。缓存只存在 Editor 调试路径，未开该调试时不拷贝，Release 清理，backend 切换使旧缓存失效。LOD0 原本就是白色；GPU 未冻结时仍灰色，冻结快照才显示真实 GPU LOD 色，不用 CPU 估计伪装 GPU 结果。

### 有限本机验收

每个完整用例只推进 95 个 Game 相机帧；CPU PreZ 开＋Bounds、CPU PreZ 关＋Distance、CPU PreZ 开＋Temporal、GPU PreZ 开＋Temporal。主光 Soft Shadows 仅在 Play 内开启，退出后不保存；遮挡关闭以隔离本轮提交变更，不扩展 HZB、平台或性能测试。中途一次源码重载打断 Frame Debugger 后的 Temporal 采集，停用调试器后重新完成该用例；被打断的启动不计通过。

| 检查 | 实测结果 |
|---|---|
| CPU 无 indirect args | 所有采样的颜色及级联视图 `cpuArgs=0`；源码不再有 CPU args 分配／模板生成／数量上传／快照 args 读取 |
| CPU PreZ / Forward | Frame Debugger 261 事件；事件索引 68 为 TreeLeave / FoliageDepth、164 为 ForwardLit-Instance，均 **318 instances / 1 draw**。另一次 PreZ 关颜色事件为 **325 instances / 1 draw**；这些是调试器实际返回的实例数 |
| CPU Distance fade | 稳定桶 3,237，FadeOut / FadeIn 为 **10 / 10**；按需快照的距离权重 invalid weights=0 |
| CPU Temporal fade | 采样得到 **6 / 6、11 / 11、12 / 12** 两桶；Play 画面草树可见，帧持续推进，无新生产 foliage 异常 |
| CPU 级联阴影 | 运行中的各级联 view 保持独立 index；**138 个级联 LOD pack** 的 index buffer 与同相机颜色 pack 不同（此计数包含空 pack，不等于 draw 数）。级联桶实例总计采到 5,594～5,771，颜色/阴影 CPU args 均为 0；Game 可见地面接影。没有为本次 API 替换重做逐级联 atlas 全矩阵 |
| GPU 保持 indirect | 实际 backend=GPU，颜色＋阴影 **184 个 args buffer**，对应独立级联 index 检查仍为 138；按需 GPU 快照完成。Frame Debugger 的 PreZ / Forward 仍返回 Mesh／0 instances 的既有显示，不能将 CPU counts 数组中的零或该 UI 字段当 GPU 绘制数量 |
| Bounds 配色 | CPU 实例线框画面已见绿色、蓝色等 LOD 色，拒绝项红色，保留真实深度；显示取指定 Game 相机缓存，不再以最后一次 SceneView Cull 决定 |

保留小型CPU 画面与 LOD Bounds及[运行、快照、资源身份和 Frame Debugger 记录](Evidence/cpu-tree-procedural-verification.json)。数量用于证明本次实际执行，不是跨不同采集时刻的 CPU/GPU 可见性一致性或性能结论。Frame Debugger 只抽查必要的 PreZ／颜色事件，没有额外逐项重跑历史大矩阵。

### 收尾

已退出 Play、关闭目标 Frame Debugger；临时入口及 `.meta` 删除。随后正式源码 Editor 终编为 `Tundra build success (1.58 seconds), 14 items updated, 995 evaluated`，Scene_PBR 加载成功；新日志 C# error=0、Shader error=0。最终 Runtime DLL 和源码哈希记录在证据 JSON。临时目录已精确删除，仅保留两份小型正式证据。定向旧 CPU args／临时钩子扫描及源码文档差异检查通过；Unity 自动生成的 `.meta` 空值尾空格保留原样。临时入口退出 Play 后曾因已销毁的 TreeComponent 引用记录 MissingReferenceException，属于探针收尾而非正式渲染错误，已随入口移除；不把它隐去或算成生产路径通过。宿主 Scene_PBR、UniversalRenderer、UniversalAsset 的 SHA-256 全部与测试前一致。正式 Editor 重新加载这些磁盘资产以恢复原设置与相机，不保存测试配置；其他 session 的 InfinityExample 未操作。

## 2026-10-21 草空间分布、色调与快速移动树 fade 修复

本节接续下方调查，基线 `main / 6888132`。用户已批准更新 Scene_PBR 的草 Bake 和必要的目标 Editor 重启。本轮操作自行打开的 LandscapeExample / Unity 6000.6.0f1 / Metal，不操作其他 session 的 InfinityExample；没有提高密度、改架构、重 Bake 树、改材质或依赖。下方“当时未验收”的记录保留为历史事实。

### 根因与正式修复

- 草分布：`GetDetailLayer` 的 `[y,x]` 被按 `[x,y]` 读取，每张方形页内部密度转置。修正生产 Bake 读取轴序，通过原有 `UpdateTerrainGrass` 更新 Scene_PBR 的七种草基础层、细节页及组件格计数。此缺陷来自 `d04898c`，早于 d47；下方实际运行父提交／d47／688 的同机位对照仍有效。
- 草色调：原生 Forward 与自定义实例 pass 的 tint／Perlin／albedo 公式一致，当前七种材质均启用 ColorMap。两条路径都不消费 Terrain healthyColor/dryColor 或顶点色，它们不是本场景两路径差色的依据。实例 pass 将地形法线混入 mesh normal，而原生混入世界向上法线；材质 normalStrength=0.125 时前者占 87.5%，坡面明暗偏移明显。实例 pass 改为相同世界向上基准；保留原有逆转置法线变换、SH、材质与风。
- 树快速移动：Temporal 原先根据旧 hold 视点重新求 LOD，再与窗口结束后的目标比较，连续移动也可能跨两档，Classify／EmitMasks 随即硬切。CPU Job 与 GPU CullInstances 现在从实际已提交的 stable 档开始，每个时间窗最多推进相邻一档，淡化完成后再追赶目标。CPU／GPU 对称；传送／投影不连续、禁用 fade、Distance 和阴影语义保持原样。屏占比迟滞、IR、Compact、args 与 Draw 路径没有更换。

### 已取得的本机证据

同一原相机 `(406.5,16.4,229.5)`、Euler `(0,309.37,0)`、1566×881、4× MSAA，density=1。所有 GPU 数据读取均由已有按需冻结快照明确触发，正常帧没有新增读回。

| 项目 | 本轮结果 |
|---|---|
| Bake 对原始 Terrain | 解码基础层与全部 16 张细节页后相加，与七种 `GetDetailLayer[y,x]` 的全部 512×512 密度逐点对照，各种 mismatch=0 |
| 实际草 Forward 提交 | 同机位由 8,075 恢复为 **9,695** 株；逐种 **6315 / 238 / 435 / 1493 / 913 / 243 / 58**，与原生引擎在相同空间格生成的计数相等。原生值不是原生最终视锥 draw 数，不作此扩张 |
| PreZ 开／关 | 两次均 **60 次 procedural run、9,695 株**；34 张实际上传页（7 基础＋27 细节）。旧分布为 35 张，不同分布会改变可见细节页需求；不能把少一张驻留页直接解释为少密度 |
| 快速移动旧／新 A/B | 相同 GPU、每渲染帧 2 米前进 60 帧再后退 60 帧；15 树种×5 个采样，共 75 快照。旧逻辑可见状态 `abs(hold-now)>1` 合计 24，新逻辑为 0；非空颜色桶均匹配同帧实际 Forward 调用，missingForwardDraw=0 |
| CPU 与正反向 | 相同 2 米路径 CPU 各采样跨档数 0，FadeOut／FadeIn 均有非空样本。现有 Runtime 新增实际 Job 链断言覆盖 0→1→2→1→0、stable 延迟提交及 discontinuity 硬切，Editor 显式执行通过 |
| 连续／不连续 | GPU 0.16 米／帧仍淡化；9 米／帧超过既有不连续阈值，reset=1、alpha=1，按约定硬切。此修复不承诺传送时仍淡化 |
| 固定位置继续过渡 | 快速移动后冻结相机，Tree 3 alpha 为 **0.2341368 → 0.5326295 → 0.7991679**，同一对桶保持非空，画面 dither 推进；随后下一时间窗 alpha 重新从低值开始，不能误读为同一窗口回退 |
| 正式 Runtime／Shader Play | 移除生产 Draw／upload 探针后，Auto（实际 GPU）PreZ 开／关、CPU 和强制 GPU PreZ 关的 Play 帧继续推进；PreZ 开的 CPU／GPU 快速路径已在前述采样验证。未出现本轮 foliage C#、Shader 或 Play 异常 |
| Frame Debugger | 实际捕获 PreZ 与 Forward foliage 事件。草 ForwardLit-Instance 与 FoliageDepth 均绑定 `_GrassElementBuffer`；树 FoliageDepth stable 绑定 Element／Index，fade 事件 LODFactor=1、LodFadeEnable=1，绑定 `_TreeFadeState`。Unity 将 indirect 显示为 Mesh／0 instance，不能将该字段当 args 实例数；实际非空 Draw 由同帧钩子和冻结快照佐证 |

草 normal 的受控 A/B 使用同一实例、材质和时间，只切换混合基准。前景区域 RGB 均值：原生 `[123.84649,115.79637,67.12291]`，旧地形 normal `[128.96039,120.48064,68.87077]`，修复世界向上 `[122.84503,114.80688,65.73359]`；两种自定义结果前景 RGB 平均绝对差约 4.9754/255，天空差为 0。该结果说明坡面光照差异的来源；自定义 jitter／旋转／尺度随机算法仍不同于原生，分布修复不要求逐株或逐像素相同。

证据：原生与正式修复画面、法线受控对照、固定机位树过渡、[采样与 Frame Debugger 数据](Evidence/grass-tree-repair-verification.json)。历史草直方图 JSON 的数组数值未改，本轮更正其坐标说明为 X-major `x*16+z` 和对应世界页坐标；避免将标签错误延续为证据。

### 验收边界与清理

本轮快速移动测试关闭遮挡以隔离 LOD，不据此新增 HZB 验收结论。Scene_PBR 保存的主光 shadows=None，因此本轮 Frame Debugger 未包含 CSM；此前 CSM／HZB 证据和各自限制仍见历史记录。Frame Debugger 的 shader buffer 信息只有名字，没有资源身份，不能用本轮事件替代颜色／级联 index 独立性的历史资源检查。这里验收的是本轮三项修复，不宣布整个渲染系统所有机位、平台或遮挡行为均已通过。

目标 Editor 曾遇到文件描述符耗尽；按批准重启后，启动还暴露 DataStore 的 AppleDouble `._UDSData_*` 解析异常和上次测试的场景恢复提示。只隔离了经文件头核验的 sidecar，并丢弃本次测试恢复文件／空恢复目录；没有删除真实 UDS 数据、Library 或 Unity 缓存。临时探针的反射／Frame Debugger 调用错误已修正并移除，不作为正式源码缺陷。最终日志另有 TLS 和 OnDemand 导入 worker 连接超时，未归入 foliage 编译通过证据。

已退出 Play、关闭 Frame Debugger，恢复 renderer 设置、相机与时间倍率。宿主保存只涉及批准的草 Bake 和 Scene_PBR 计数；UniversalRenderer、UniversalAsset 及 15 个 tree bytes 的测试前后 SHA-256 全部一致。宿主草 bytes／Scene_PBR 在本包 Git 之外，推送本包不会携带它们；其他已 Bake 场景仍须以修复后的工具执行草 Update，不能继续沿用错误轴序资产。

最终删除临时入口及 `.meta` 后，目标 Editor 原生编译为 `Tundra build success (1.45 seconds), 13 items updated, 995 evaluated`，随后成功重载程序集并加载 Scene_PBR；新日志 C# error=0、Shader error=0。当前正式 Runtime DLL SHA-256 记录在证据 JSON；不以独立 Roslyn 或旧 DLL 代替 Editor 结果。独立 Runtime／Editor 编译也通过。定向旧路径／临时钩子复查和源码／文档 `git diff --check` 通过；Unity 自动生成 `.meta` 的空值尾空格保留原样，差异检查单独排除这些 importer 文件。Git 完整性检查发现 AppleDouble 伪 ref／object，核验文件头后仅删除 29 份元数据，`git fsck --full --no-dangling` 通过，远端 main 与本轮基线相同。临时目录、场景恢复副本和探针已精确删除，只保留本节的小型图像／结构化证据；没有清 Unity 缓存。本轮三项修复通过以上限定验收，提交当前 main；CSM／HZB 等未重测项不因此升级为新一轮通过。

## 2026-10-21 草原生／历史对照与快速移动 fade 调查

基线 `main / 6888132`。本节更正上一节仅复现本包 Bake 规则得到的草结论：该检查证明了加载与 Bake 自洽，没有证明 Bake 与 Unity 原生地形分布相同。用户提供的原生／Play 差异在现有 `Scene_PBR` 同机位实际复现；本轮没有改密度、重 Bake 或保存宿主资产。

### 草：空间密度转置，早于 d47c6bd

`FoliageActorAction.BuildTerrainGrass` 取得 `GetDetailLayer` 后用 `source[x, y]` 读取，随后按 `y * width + x` 写页。现有 Unity 6000.6 的非方形查询 `GetDetailLayer(0,0,2,3,0)` 返回数组维度 **[3,2]**，即应按 `[y,x]` 读取。当前 128×128 方形页让错误没有越界，而是每页内部 X/Z 密度转置；基础层与细节层从同一错误读取产生。`git blame` 定位到更早的 `d04898c`；该 Bake 代码和资产 codec 在 `f9856b0 → d47c6bd` 间没有改变。

本轮使用引擎的 `TerrainData.ComputeDetailInstanceTransforms` 取得原生真实实例变换，按世界 X/Z 的 32 米格统计。当前 Terrain 为 InstanceCountMode、512 分辨率、每 patch 8、density=1。完整驻留的四张页覆盖 64 格／草种；7 种共 448 格，同位置有 **320 格**计数不同。只把原生数据在各页内转置，全部 **448 格计数一致，0 个 mismatch**。这直接佐证空间分布错误，不依赖重写本包 Bake 算法作“期望值”。自定义 jitter／尺度随机算法也不等同 Unity 原生，因此不能要求逐实例位置完全相同；随机差异不能解释整页密度的精确转置。

原相机 `(406.5,16.4,229.5)`、Euler `(0,309.37,0)`、Game 1566×881、4× MSAA，取自定义当前 10 个可见空间格：

| 草种 | 本包实际 Forward 提交实例 | 原生引擎在相同格内生成实例 |
|---|---:|---:|
| PF_GrassB | 5,223 | 6,315 |
| PF_GrassC | 347 | 238 |
| PF_GrassD | 416 | 435 |
| Poppy | 1,135 | 1,493 |
| Chamomile | 636 | 913 |
| Brownray knapweed | 211 | 243 |
| Saint John's wort | 107 | 58 |
| 合计 | **8,075** | **9,695** |

右列为引擎变换在同一空间范围的实例数，**不是原生 Frame Debugger 的最终提交数**；原生还可能执行更细的距离／视锥处理。左列通过实际 `DrawMeshInstancedProcedural` 调用后的临时钩子按目标相机、Forward pass 统计，没有用上传总量替代 Draw 数。此机位花和草被搬到别处，局部少 1,620 株；有的种类反而增加，不能概括成全地形统一降低密度。

### 草：真正运行提交前后版本

只复用已打开的 LandscapeExample Editor，在同一宿主、已 Bake 资产与机位，顺序编译／Play `d47c6bd` 的父提交 `f9856b0`、`d47c6bd` 和当前 `6888132`；不切 Git 分支。统一 CPU、tree fade 关、PreZ 关，避开原始 d47 已知深度覆盖错误。d47 的原始源码无法直接编译，测试仅套用当前阴影断言 API 修复和 Grass discardedNormal 初始化，不改 scatter、页、位置或 Forward 颜色公式。

三个版本均实际提交 **59 次 procedural run、8,075 株**，逐草种数与上表左列相同。三者 35 张驻留页（7 基础＋28 细节）的完整上传矩阵哈希、实例数、可见格 byte map 全部相同。由此，在该机位不能把空间稀疏归为 d47 的撒点或数量回归；父提交已存在同一错误分布。各 Play 会话风动画相位未完全对齐，画面对照不作逐像素相等证明。

原生与三个版本的同机位画面对照及[数值、页矩阵哈希和空间格数据](Evidence/grass-native-history-verification.json)保留。当前版原生草通过仅在 Play 内关闭 GrassComponent 恢复 Terrain 绘制采集，没有修改 TerrainData。

本场景七个原型均为单 submesh／单材质，且自定义引用相同 mesh，因此不是只绘制 submesh 0 漏了花瓣。Forward 草颜色公式在 f985→d47→当前间没有实际改变；ColorVariation 删除的是无调用函数。当前自定义 shader 使用材质 tint／Perlin，不接入 Terrain prototype 的 healthyColor/dryColor；它是原生与自定义的另一处实现差异，尚未用材质／光照隔离量测其视觉贡献。截图中的彩色花丛减少已有位置与计数依据；**剩余色调差异仍未完全归因**，不能宣称改轴序即可与原生逐像素一致。既有 PreZ 开关对照只排除了当前深度 pass 对该机位覆盖的新增影响。

### 树：高速移动会触发明确的硬切条件

当前 CPU／GPU Temporal 路径均保留以下规则，f985→d47 没有改变：

- `FoliageLogic.ViewDiscontinuous`：单帧位移严格大于 `clamp(cullDistance * 0.25, 1, 8)` 米，或投影矩阵分量变化超过 0.1，当前过渡重置，首帧硬切。这也解释了此前 9 米单步测试不能作连续 fade 验收。
- LOD 只允许相邻两档淡化；`abs(holdLod - nowLod) > 1` 直接 stable 当前档。CPU Classify 和 GPU EmitMasks 均执行该规则。
- Temporal 过渡期间 hold／now 两个视点保持固定，直到过渡完成才采新的目标视点。高速移动即便每帧不足 8 米，半秒窗口内也可能累积较大位移，下次目标跨两档时仍会硬切。该项是源码推导，尚没有本轮同实例逐帧状态证据证明用户看到的每次 popping 都由它触发。

本轮计划以 GPU、遮挡关闭分别采 0.16／2／9 米每帧，分离 HZB 和 fade；恢复当前源码时 Editor 编译基础设施失败，因此这些高速路径的 GPU 快照／画面均标为 **未验收**。不能用历史 d47 DLL（含已知 fade 状态缺失）采样当前行为，也没有为消除 popping 擅自放宽传送或跨档语义。

### 编译阻塞、恢复与交付状态

历史版本编译和草 Play 数据已取得；原始 d47 的最后一次成功为 `Tundra build success (1.85 seconds), 23 items updated, 995 evaluated`。恢复当前正式源码时先出现 `Tundra build interrupted`，随后构建和 Burst gRPC 都报 `System.NotSupportedException: Could not register to wait for file descriptor 1271`（后续 1273）。在同一个 Editor 多次刷新，删除临时入口后的正式源码终编仍被同源 IOSelector 错误阻塞。该堆栈属于 Editor／编译服务故障，没有成功的新 DLL，**终编与高速树 Play 未验收**；不记为 foliage C# 编译通过，也不以旧 DLL 代替。

已恢复 17 个参与历史对照文件为 HEAD 原始字节并核对 SHA-256，删除临时 Editor 入口、.meta 与 Grass Draw／upload 钩子；Runtime、Shader、Editor 正式源码无差异。退出 Play，Frame Debugger 停用并关闭，恢复相机／测试设置／时间倍率；未重启 Editor、启动 Hub／batchmode、改宿主配置、清 Unity 缓存或操作其他 Editor。本轮只保留两份小型证据，约 244 KB；临时原图／报告删除。宿主资产哈希与测试前一致。

本轮只形成调查证据，未修改 Bake 轴序或重新生成资产。修复轴序将涉及现有错误 Bake 产物的更新，须在后续明确范围内处理；当前不通过增加密度掩盖。由于终编与树高速路径未过门，**保持未提交、未上传**。

## 2026-10-21 GPU fade 回归修复与草数量对照

基线 `5ac2e03`。只复用已打开的 LandscapeExample / Unity `6000.6.0f1` / Metal，在现有已 Bake 的 Scene_PBR 验证；依赖保持本机实际版本。正式代码仅补齐 `TreeSector.CullGpu` 到 Draw 的两项视图状态，不改 scatter、密度、驻留预算、Shader、Bake 格式或架构。

### 根因与前次验收更正

`d47c6bd` 将共享绘制状态迁入 TreeView 时，`allowFade / fadeMode` 只在 CPU ScheduleColorCull 赋值。GPU Cull 与 Pack 使用 settings 和自身 TreeGpuView，外层 TreeView.allowFade 却一直为 false；Draw 因此只提交 stable，跳过已生成的 FadeOut / FadeIn。过渡实例可能临时缺失，而非正常渐变。修复在 CullGpu 同步当前视图的淡化开关与模式；阴影视图保持关闭淡化、Temporal 硬切口径，GPU 内部仍负责重置和推进。

下方“本机闭环”中的 GPU alpha 采样只能证明状态推进，不能证明两个桶实际绘制。前次据此把 fade 判为通过，证据不足；本节以非空桶、同帧 Draw、Shader 状态及 Game 画面补验并替代该项结论，保留此前采样的历史事实。

### 本机验证

临时入口只在内存中切设置和相机，沿原相机前方每个渲染帧 0.16 米移动 70 帧，再冻结时间采样。既有冻结快照只在明确验收请求时读回；临时 Draw 钩子在正式 DrawMeshInstancedIndirect 调用后记录帧、树种、LOD、桶及 args。将快照的每个非空颜色桶与同帧 Forward 调用匹配，所有配置 missingForwardDraw 均为 0，不用空桶事件数代替实际实例数。

| 配置 | 结果 |
|---|---|
| GPU Temporal，PreZ 开／关 | 两种配置均有 FadeOut 4 / FadeIn 4 个实例，非空桶均实际提交 Forward，实际 backend 为 GPU |
| GPU Distance，PreZ 开／关 | 两种配置均有 FadeOut 49 / FadeIn 49，非空桶均提交；距离桶 weighted=true，快照 invalidWeights=0 |
| CPU Temporal 对照 | FadeOut 1 / FadeIn 1，非空桶均提交 |
| Auto Temporal，PreZ 开 | 实际为 GPU，FadeOut 4 / FadeIn 4，非空桶均提交 |
| Temporal 画面推进 | PreZ 关、固定位置继续推进，Tree 3 alpha 为 0.365126 / 0.5314024 / 0.6985164；前两次仍为 4 对，第三次其余树种一对已结束，剩 3 对。Game 树冠 dither 随过渡变化，未见原来因跳过两桶造成的整树缺失 |
| Frame Debugger | 当前捕获 826 事件，PreZ 529，Forward foliage 278。颜色事件 #600 为 TreeLeave / ForwardLit-Instance stable，LODFactor=0、LodFadeEnable=0；#602 为淡化 Draw，LODFactor=1、LodFadeEnable=1，FOLIAGE_GPU_TEMPORAL 关键词及 _TreeFadeState / _TreeIndexBuffer 均存在。该版将 indirect 显示为 Mesh 且顶点为 0，不能据此判定零实例；非空计数由冻结快照佐证 |

画面保留小型过渡阶段对照，每幅是固定机位 Game 截图的相同裁剪，标注 alpha 属于 Tree 3；图内其他树种各有自身状态。本轮未逐一隔离所有树种的像素，也不将几幅画面扩展为所有机位无 popping 的保证。

### 草是否变稀疏

固定 PlayerCamera `(406.5,16.4,229.5)`、yaw `309.37°`、1566×881、原 4× MSAA、Terrain density=1。PreZ 开／关／再开各采样一次，随后固定风动画时间再做一次同样对照：每次均为 7 个已上传基础页、28 个细节页、71,804 个上传实例、8,075 个可见格内实例，pending=0；同轮每页 buffer 身份和实例数保持一致。按 MergeVisibleRuns 的可见格规则计算提交量，零计数桥不增加实例。

逐草种读取当前 Terrain detail 数据，按现有 Bake 的页坐标和 BaseDensity 规则重建期望值，与驻留 Bake 页逐像素比对：7 种的 bakedPixelMismatch 和 uploadedPageMismatch 均为 0。原始全密度在当前可见格内的期望实例数为 `5223 / 347 / 416 / 1135 / 636 / 211 / 107`，逐种与加载页实际可见数相等，总计 8,075。因此当前机位没有因为细节页缺失或预算只剩约 1/8 基础层；这不是通过加密度得到的结果。

固定时间的 PreZ 开／关原始 PNG，RGB 通道平均绝对差为 0.003053/255，最大通道差 9；开／再开平均差 0.0001585/255。Game 覆盖没有明显稀疏变化，保留同机位开关对照。JPG 仅用于小型画面留证，统计在编码前的原始 PNG 上计算，原图 SHA-256 和精简数值记录见[验收数据](Evidence/gpu-fade-grass-verification.json)。

结论：当前版本在此机位**未复现草数量或覆盖减少**，已有密度资产足量进入可见绘制。`d47c6bd` 的 scatter、ScaleGrassCount、StartBuild 代码块与父版本逐字相同，FoliageResidency / FoliageAssetCodec 整文件相同；原始 PreZ 的透明卡片覆盖错误已由 `5ac2e03` 修复。本轮没有同条件旧版本画面，不能给用户此前的稀疏观感指定唯一历史原因，也不能把当前机位结果推广到整张 Terrain；没有调整密度、重 Bake 或改宿主资产。

### 清理与终编

临时 Editor 入口最初因现有 Editor asmdef 未引用 URP 而编译失败，改为反射获取 Renderer 后完成采样；首次 CaptureScreenshotAsTexture 调用时机不正确，改用延迟截图请求。Frame Debugger 会暂停 Play，暂停期间的推进尝试不计入 alpha 验证。这些临时采集问题不作为 Runtime 回归。临时入口、.meta 和 Draw 钩子已删除。CSM / HZB 完整矩阵、其他平台及全场景草覆盖不属于本次两行状态传递修复的新增验收；宿主 VT 缺资产、只读数据库及 TLS 问题独立保留。

收尾：删除临时源码后的 Editor.log 第 3488 行为 `Tundra build success (1.13 seconds), 23 items updated, 995 evaluated`；Runtime / Editor 正式程序集重编通过。随后正式源码默认 Auto / Temporal / PreZ 开再次进入 Play，草树可见、Inspector 显示实际 GPU，退出 Play。第 3410–3792 行新增日志的 C# 编译错误、Shader 错误和异常均为 0，仍有一条独立 VT 缺资产错误，不宣称 Console 总错误为零。Frame Debugger 已停用并关闭，原相机、设置和时间倍率恢复；Scene_PBR、UniversalRenderer、UniversalAsset 的 SHA-256 与测试前一致。定向子 agent 复查临时符号和禁止入口零残留，`git diff --check` 通过。永久保留的 JSON 与两张小型 JPG 共 391,366 bytes，其余本轮临时帧和报告精确删除，不清理 Unity 缓存。

## 2026-10-21 Cull / Pack / Draw 本机闭环

基线 `main / d47c6bd`（PR #3 已合入），本轮仅复用 `LandscapeExample` 已打开的 Unity `6000.6.0f1` / Metal 和现有已 Bake 的 `Scene_PBR`。未启动 Editor、Hub 或 batchmode，未操作其他 session 的 Editor。实际依赖为 URP / Core `17.6.0`、Burst `2.0.0`、Collections `6.6.0`、Mathematics `1.4.0`；不调整包依赖。10 月 13 日的未验收记录保留为当时事实。

### 根因与修复

- 编译失败：`TreeShadowCullJob` 已改为平面指针、`planeCount` 和 bucket mask，`AssertShadowJob` 仍使用 NativeArray 平面及旧 `indices/counts`。断言迁移到正式 Cull → mask → 依赖 Compact → index/ranges，检查候选顺序 `[0,2]`、不可见候选不算 LOD、仅 stable 桶、整格剔除后 mask/ranges 清零；完成 Job 后再释放资源，没有跳过中间状态。
- Play 首次编译草 Shader：共用 `GrassInstancePosition` 把未初始化的 `discardedNormal` 传给 `Wind` 的 inout 参数，Metal 拒绝 FoliageDepth 和 ForwardLit-Instance。调用前从 `windInput.normalWS` 初始化，不改 Wind 或位置算法。
- PreZ 画面：宿主为 4× MSAA，现有草／树叶材质 `_AlphaThreshold=0`，颜色依赖 AlphaToMask；深度原为 AlphaToMask Off，`clip(0)` 保留透明区域，导致整张卡片先占深度，出现蓝色卡片。经用户明确授权，草与 TreeLeave 的 FoliageDepth 改为 AlphaToMask On，并返回相同 albedo alpha；ColorMask 0、LEqual、ZWrite、clip/dither 和树干深度状态保留。恢复原 4× MSAA 后草叶／树叶轮廓恢复；没有修改材质或保存管线资产。AGENTS 同步这项覆盖率约定。
- HZB 边界：本机调用检查证明旧条件还接受同帧深度。`Previous` 收紧为帧差必须等于 1，拒绝同帧和过期帧，不改投影或 UV 口径。

### 本机结果

| 检查 | 当前结果与证据 |
|---|---|
| Runtime / Editor 编译 | 修复后多次 Editor Tundra 成功，正式 DLL 重新生成；删除临时入口后的终编结果见本节收尾记录。没有借用旧 DLL 作为通过证据 |
| CPU，PreZ 开／关 | 各 120 个 PlayerCamera 渲染帧，帧号各推进 120；草树颜色可见，修复后无蓝色整卡片 |
| GPU，PreZ 开／关 | 各 120 帧，15 个树种实际 backend 均为 GPU，未发生 CPU 回退；草树颜色可见 |
| Auto，PreZ 开／关 | 各 120 帧，实际选择 GPU，草树颜色可见 |
| 相机／级联资源 | 每种配置采到 15 个颜色视图、45 个阴影视图（原 3 级联）、184 个 LOD packs；颜色 3 桶、阴影 1 桶，桶数错误、过期 Cull/Pack 和各视图 index/args 对象共用均为 0 |
| CPU 单 Pass fade | 沿原相机前方每帧 0.16 米推进至 19.2 米，共观察 210 帧，81 帧存在 fade；逐渲染帧 alpha 增量与 deltaTime / fadeDuration 相符，0 次增量错误 |
| GPU 单 Pass fade | 同路径，正常帧不读回，仅对一个树种请求 3 次已有冻结快照。帧 263 / 273 / 283 的 alpha 为 0.100 / 0.434 / 0.769；两段实测增量 0.3337756 / 0.3346304，对应经过时间 / fadeDuration 为 0.3337755 / 0.3346300，0 次增量错误，未出现双算 fade |
| HZB 首帧／连续帧 | GPU 首次没有历史深度时为 0/15 启用，连续下一帧为 15/15；Auto / GPU 稳定运行同样为 15/15 |
| HZB 传送／关闭 | 移动 150 米的不连续帧为 0/15，下一帧恢复 15/15；关闭后 0/15，理由为 HZB disabled |
| HZB 帧龄／缺深度 | 修后针对当前相机缓存验证：age 0 拒绝、age 1 接受、age 2 拒绝；以 null depth 调用正式 Build 后 Previous 拒绝，理由为 Camera depth unavailable。这是缓存边界检查，不冒充真实深度纹理丢失的画面故障注入 |
| Frame Debugger | CPU PreZ 开的捕获为 294 事件：Foliage Main Light Shadows 108、Foliage PreZ 78、Forward foliage 82；PreZ 有树叶与草 FoliageDepth。GPU PreZ 关的捕获为 1455 事件：阴影 822 Compute + 207 Mesh，颜色 274 Compute + 70 Mesh + 58 InstancedMesh，无 PreZ 阶段 |
| Draw 与阴影绑定 | 草抽查为 instanced 事件，FoliageDepth、_GrassElementBuffer、LEqual / ZWrite On，源码对应页内 run 的 DrawMeshInstancedProcedural。树事件抽查为 FoliageDepth / FoliageShadow，绑定 _TreeElementBuffer 与 _TreeIndexBuffer；源码对应 DrawMeshInstancedIndirect，运行时资源身份检查确认各相机／级联的 index/args 独立。该版 Frame Debugger 把 indirect 记为 Mesh，不能把其零顶点／横线解读为实际零实例 |

画面与资源证据仅保留四张：PreZ 开及最终草树画面、PreZ 关及最终草树画面、树叶 FoliageDepth 与 index 绑定、树干 FoliageShadow 与 index 绑定。事件计数是该帧的提交事件，包含 GPU 空桶，不能当作非空 Draw 数或性能成绩。阴影只对树执行正式级联路径，未添加草阴影；未扩展测试其他级联数量。

### 独立问题、未验收范围与收尾

当前场景仍有 `VirtualTextureVolume` 缺少 VirtualTextureAsset／地形材质／烘焙数据的错误，另有 `attempt to write a readonly database`、TLS 证书失败及第三方序列化提示，未扩展修复。临时探针曾有类型枚举编译错误、FrameDebuggerUtility 命名空间定位错误，以及 GPU 模式误读未创建 CPU NativeArray 的错误；修正后完成上述采样，临时入口最终删除。这些探针错误不能计作正式 Runtime 回归，也不能把 Console 总数宣称为零。

本轮没有重烘焙、保存宿主资产、创建场景或测试 asmdef，没有修改 ProceduralInstance.hlsl、WindComponent、Gust 别名、DummyFoliageShaders、包名和 Shader 路径。Scene_PBR、UniversalRenderer、UniversalAsset 的 SHA-256 与测试前一致，原相机、组件覆盖、Renderer 设置和 4× MSAA 已恢复，Frame Debugger 与 Play 已退出。正常帧没有新增 GPU 读回。已有非本轮回归、性能、完整遮挡准确率、Windows / Vulkan / 非 MSAA 画面均不纳入通过结论。

收尾记录：临时 Editor 验收入口及其 .meta 已删除；删除后本项目 Editor.log 第 79922 行记录 `Tundra build success (0.85 seconds), 13 items updated, 995 evaluated`，Runtime / Editor 正式程序集编译通过。随后用正式源码再次进入默认配置 Play，草树可见并退出。第 79812–80167 行新日志的 C# 编译错误、Shader 编译错误和异常均为 0；第三方弃用警告与 VT 缺资产错误独立保留。最终宿主三份资产哈希一致，`git diff --check` 通过；定向子 agent 复查旧符号与旧运行路径无残留。四张证据 PNG 合计 1,322,426 bytes；本轮 AppleDouble、临时入口与小型临时哈希清单精确清理，不删除 Unity 缓存。上述本轮本机修复门通过，不扩大为其他平台或旧问题的验收。

## 2026-10-13 Cull / Pack / Draw

草和树的运行时入口收成每个视点一次 `Cull`、一次 `Pack`、若干次 `Draw`（PreZ、Forward、Shadow）。CPU 格剔除、格地形、实例 LOD、emit、compact 用 `dependsOn` 串成一条链，每个视点只 `CompleteAll` 一次。GPU 每个 LOD 一次写出三个桶的 mask、扫描、compact 和 args。`treePreZ` 默认开启，在 `AfterRenderingPrePasses` 写 `activeDepth`；`TreeLeave` 以 `TransparentCutout` 全部进 PreZ，`TreeBrak` 只进淡化桶，草全部进。HZB 改为按相机保存的上一帧深度，视点不连续则跳过。`package.json` 对齐 Unity `6000.6` / URP `17.6.0`。

| 项 | 结果 |
|---|---|
| 静态对照 | 已按 AGENTS 相位、PreZ 过滤、上一帧 HZB、草页私有 scatter 和 `ComputeBuffer` 约束核对当前源码。旧相位名、`F` 类型、`DESIGN.md`、全图草缓冲和死 shader 注释没有残留 |
| 托管编译 | **未验收**。本环境没有 Unity、csc 或 dotnet，不能用 6000.6 Managed DLL 编译 |
| Editor Game / Frame Debugger / 日志 | **未验收**。没有已打开的 Editor，不能观察 PreZ、主绘制、阴影和 HZB |
| Nature Renderer | 兼容层保留，未改 API。Nature Renderer 6 的自定义 shader 文档仍要求 `NatureRendererInstancing` 和 `procedural:SetupNatureRenderer`；厂商 include 是 `Nature Renderer.templatex`，本包继续用本地 `ProceduralInstance.hlsl`，否则没有该资产时编不过。缓冲名和压缩矩阵格式没有公开文档，不改写。`_NatureRendererDistanceControl` 不是文档里的 Shader Graph 属性 `_NatureRendererInstancing`，不改名 |

## 2026-09-30 Tree CPU／GPU 双 Backend

基线 `29e3273`，工作树干净；Unity 6000.6.0f1／URP 17.6。仅扩展树颜色与主光 CSM，草保持 CPU 格剔除与连续 run；候选资产和矩阵格式不变，不 rebake。CPU compact 与 GPU 64 位 mask→计数→前缀→compact 为两条正式路径，退役旧混合搬运选择器。任务按阶段集中记录，正常帧不读回 GPU。

| 任务 | 依赖 | 代码 | 编译／断言 | Play／GPU | 结论 |
|---|---|---|---|---|---|
| B0 基线与控制契约 | 无 | Auto／CPU／GPU、组件覆盖、实际状态与独立遮挡控制 | Unity 6.6 Runtime／Editor 编译通过 | CPU／GPU／Auto、组件覆盖与 HZB 关开通过 | 本机功能通过 |
| B1 CPU 路径收敛 | B0 | Burst 剔除与 compact；CPU CSM 独立 compact；旧搬运链删除 | 正式断言随 Renderer Create 执行，无异常 | 3,604 可见；Distance 10 权重槽；Temporal 目标 5/303 起中末通过 | 通过 |
| B2 GPU 颜色 | B1 | GPU 格／实例、LOD、fade、64 位 mask／分层 prefix／compact | 当前 Metal 导入无目标 Shader 错误或警告 | 7,622 候选下 CPU／GPU 逐桶 index 相等；Distance index／weight 相等；HZB 3,533 为关闭时 3,604 的子集 | 核心与开关通过；已知遮挡者的单目标画面证据未关闭 |
| B3 GPU CSM | B2 | 每相机／级联独立最终 index／args | 托管编译通过 | 1／2／4 级联 CPU／GPU 完整索引相等；计数 5390、426/5271、20/79/495/5273；1／4 级联 Game 地面受影已观察 | 索引与当前画面通过；单独隔离镜头外 caster 未完成 |
| B4 切换与生命周期 | B2、B3 | 状态重置、失败回退、资源释放与相机清理 | 独立源码复核通过 | 两相机 3604/2292、10/8 权重槽相等；tree0 GPU 故障回退 CPU、361 index、仅一次提示；停用后释放、重入恢复 GPU | 本机功能通过 |
| B5 集中验收与交付 | B1–B4 | AGENTS／README 同步；临时入口与定位读回清除 | 最终源码终编与 Git 检查见发布记录 | 23 项诊断 PASS、0 FAIL；三路径各 120 帧；原设置已恢复 | 按用户最新要求直接提交；未测范围保留 |

本轮修复了 GPU compact 的 Metal 排名错误：高 32 位线程曾把整个位掩码的计数作为自身排名，覆盖同一槽位；原始 mask／count／offset 与候选 LOD 都正确。改为合法右移范围构造低位掩码后，CPU／GPU 最终 index 逐槽一致。临时原始 mask、rank 与 slot 读回已删除，正式冻结快照仍只按需执行。

Temporal 在现有 Tree 5／candidate 303 的 LOD 1→0 上实测：CPU alpha 起点 0.0040、中段 0.4560、终点 1；GPU 起点 0.0054、中段 0.4520、终点 1。实际目标从两个 fade 桶进入细档 stable；GPU 中段 Game 已观察。双相机、组件覆盖、关闭 fade、GPU 不可用回退和卸载重入均在同一 Editor 的收尾会话验证。自动验收结束恢复相机、组件、Renderer、原 URP 3 级联／128 米，销毁临时 Camera／RT，没有保存宿主资产。

性能为当前 Mac／Metal、原机位、1566×881、4 级联下单次顺序采样；每配置 120 个有效 FrameTiming 样本，读回关闭，不能直接与旧 1569×1874 基线比较，也不据此宣称 GPU 在所有设备更快。

| 配置 | CPU mean／P95 ms | GPU mean／P95 ms | 树 ComputeBuffer 容量 |
|---|---:|---:|---:|
| CPU | 16.677／17.709 | 27.056／47.327 | 3,001,680 bytes |
| GPU，HZB 关闭 | 16.668／17.356 | 16.486／24.569 | 3,001,680 bytes |
| GPU，HZB 开启 | 16.663／17.276 | 13.891／16.711 | 3,155,280 bytes |

DrawCalls recorder 全为 0，属于不可用数据，不能报告为零 Draw。容量是已分配 ComputeBuffer 的 count×stride，不是 VRAM 实测。最后 Frame Debugger 取得 263 个事件与最终树／地面画面，但未完成单事件资源和 atlas 隔离对照；已关闭 Frame Debugger。

发布边界：用户在上述功能与性能结果后明确要求「直接提交，不要查看 Unity」。据此停止继续 UI 验收并发布当前实现，保留 HZB 已知无遮挡／真实遮挡单目标、镜头外 caster 隔离及完整 Frame Debugger 资源对照的证据限制；提交不把这些项写成通过。旧 C4 转镜头突隐仍独立待办。草、VT、SH 不属于本轮新验收结论。

跨平台：Windows D3D11／D3D12、可选 Vulkan 未实测。对应平台用已有 Bake 场景对照 CPU／GPU、HZB 关闭的最终 index／LOD／Distance 权重；验证 GPU Temporal 起中末、切模式与开关重置、双相机、GPU 不可用回退、1／2／4 级联独立阴影索引及实际受影。重点检查 shader 编译变体资源、compute scan／compact 顺序与容量；Mac 证据不能替代该平台运行。本轮资产布局不变，无需 rebake。

发布记录：删除临时验收入口及其 `.meta`、全部临时 Compact 读回代码和本轮 18 个 AppleDouble 后，最终 Runtime／Editor Unity 6000.6.0f1 Managed 编译 **0 warning／0 error**，`git diff --check` 通过。宿主生成的 csproj 尚保留已删除入口条目，终编仅用 `/private/tmp` 的一次性 Remove target 排除该条目，未修改宿主项目文件；编译输出与 target 已精确删除。本节与正式实现按用户最新授权提交至 `main`。

## 2026-09-29 树 LOD 双模式回归收尾

基线：`main` 的 `ca4778cd`，本工程 Unity `6000.6.0f1`；进入本轮时工作树无未提交改动。现有 `Scene_PBR` 的 TreeComponent 有资产键和 15 个树种槽位。当前 Editor 日志第 1361、1364、1493、1494 行记录 Metal 因 `TreeLeave` / `TreeBrak` 缺 ComputeBuffer 而跳过 Draw；本轮须以修后新日志和 Game 画面重新判定。旧 C4 转镜头突隐仍是独立待办。

| 任务 | 依赖 | 代码 | 编译／断言 | Play／GPU | 结论 |
|---|---|---|---|---|---|
| R0 基线与复现 | 无 | 已核对提交、场景资产键与 Shader 缓冲绑定链 | 本工程 6000.6.0f1 | 修前 Play：资源载入后树消失，Metal 缺缓冲警告与代码对应 | 通过 |
| R1 默认树绘制恢复 | R0 | 实例 Forward 仅 Distance fade 变体声明权重；命令缓冲按桶开启并关闭关键词 | Unity 6.6 托管编译 0 警告／错误，Editor Tundra 和 ShaderImporter 成功 | 修后原相机 Temporal 与 fade 关闭树叶、树干可见；新日志无目标缺缓冲警告 | 通过 |
| R2 双模式运行安全 | R1 | 距离 emit Job 按依赖串联；模式状态由每相机持有；快照按最终 index 槽读权重 | 托管编译与 Editor Tundra 成功；真实 Job 安全断言修后导入无异常 | 单相机 Play 中 Temporal→Distance→关闭 fade 树均可见；Distance 的 HZB 关／开各读到 2 条有效配对、0 条无效权重 | 本轮直接回归通过；两相机和卸载重入未实测 |
| R3 画面与 GPU | R2 | 原 LOD 公式、三桶、独立阴影索引保留；仅距离 fade 桶要求权重 Shader 变体 | TreeLeave／TreeBrak 实例变体已在当前 Metal Editor 导入 | 默认 Temporal、fade 关闭、Distance 的 Game 画面均有树；宽度临时设 0.8 后 Tree 7 同机位 HZB off（frame 60833）与 on（frame 69045）均为 2 条配对、0 条无效权重；后者 15 树种均有 GPU 结果 | 无树回归与权重绑定通过；慢推拉连续像素、双相机、阴影单档与成本未取得本轮新证据，不能宣称完整 R3 通过 |
| R4 交付与平台 | R3 | AGENTS／README 已补资源与状态不变式 | Unity 6000.6.0f1 工程 Editor csproj 托管终编 0 warning、0 error；`git diff --check` 通过 | Mac 仅确认本轮目标画面和读回；外平台见下 | 待完整 R3；不以本轮局部通过冒充全量交付 |

首轮刷新后，新增断言在给 `lodDither` 赋值的循环中交替调度 Job，Unity 安全检查正确拒绝对正在读取的数组继续写入；把全部 dither 数据在调度前初始化后，第二次 Tundra 成功。首次 Play 仍使用旧 Shader，曾复现缺缓冲；执行 `Assets / Refresh` 后再次 Play，树叶和树干恢复，目标警告未在新日志重现。Unity 的 Component 菜单占用截图通道，取消菜单后截图恢复。最终 Play 已退出：组件覆盖回到 Temporal、fadeWidth 0.2、Terrain 遮挡，未保存临时设置。Console 中 `attempt to write a readonly database` 于退出 Play 后出现 29 次，是宿主既有错误，单列而不计入本包通过。

跨平台交接：Windows D3D11／D3D12 尚未运行；若项目启用 Vulkan，也尚未运行。在对应平台用同一已 Bake 场景检查默认 Temporal 树叶与树干 Draw、关闭 fade、Distance 带内两桶的 index／weight 同序与有效范围、HZB 开关、Metal 等价的 Compute／Shader 资源告警，以及切模式后的画面。Mac 的托管编译和 Metal Play 不能替代这些平台的实测。用户要求加速并跳过不相关测试，因此本轮未扩展旧 C4、VT、草、性能基准；旧 C4「转镜头突隐」仍独立待办，本轮没有把它判为已修复。

发布边界：按用户 2026-09-29 的明确要求，将已经通过 Mac 直接回归的修复提交到 `main`，同时保留上表中 R3／R4 未关闭的验收项。提交与推送只交付当前修复，不代表距离淡化全动作、跨平台或旧 C4 已验收。包内本轮 AppleDouble、临时脚本与 `/private/tmp/foliage-lod-repair` 编译输出已精确清理；没有删除 Unity 正在使用的 Library／ShaderCache 或宿主 Scene 资产。

## 2026-09-28 树 LOD 双模式

颜色视口增加两种正式淡化。默认 `Temporal`，保持原来的双视点、共享 `alpha` 和 `fadeDuration`。`Distance` 按当前屏占比过渡带逐实例混合。`treeLodFade == false` 时两种都只画 stable。阴影仍硬切，不读主视口权重。

| 项 | 结果 |
|---|---|
| 距离互补第 8 节与 `k = 2` 的 `rsqrt`、compact 对齐 | 用 Hub `6000.5.8f1` 的 Mono 跑 `AssertDistanceFade`，打印 `AssertDistanceFade passed`，退出码 0。本机没有 `6000.6.0f1` 编辑器，源码树的 Debug Editor 没有 URP / Mathematics 程序集 |
| Runtime 编译 | 同一套 Hub 管理 DLL，`csc /unsafe`，退出码 0。唯一警告是未改动的 `WindComponent.m_selectedPreset`（CS0169） |
| Shader / Play / GPU | **未验收**。没有启动 Unity Hub 或 Editor。`TreeLeave` / `TreeBrak` 的程序化 Forward 和 `TreeVisibility.compute` 需要已打开的 Editor 重新导入 |

画面留到已打开的 Editor，按这些动作看，不要只看截图：

- 停：过渡带中间的树，颗粒不动，两档互补，没有洞。
- 慢推：过硬切换距离之前，粗档像素从少变多，细档变少。没有先整棵换成粗模再溶解。
- 慢拉：同一条带反向，细档像素变多。
- 来回：覆盖率跟着距离走，不重开一段固定时长。
- 两棵距离不同：更近的细档像素更多。
- 停在带外：只有 stable，不 dither。
- 最后一档：不和更粗的档重叠，到绘制距离才按原规则消失。
- 阴影：主视口正在过渡时，阴影只有一档。
- 传送：第一帧就是新距离的 stable 或带内 `x`，没有 0.5 秒尾巴。
- 未开 dither：仍然一档硬切。
- 切回时间窗：共享 0.5 秒仍在，差两档仍硬切。

## 2026-09-28 渲染控制与遮挡诊断任务板

本轮沿用现有 `main` 与原 `Scene_PBR`，不新建 Terrain、分支或 Editor。旧 T0–T7 结论是上一交付版本的证据；本轮的设置切换和突隐原因另行验收。以下为本轮实际结果，不能把可切换等同于误剔修复。

| 任务 | 依赖 | 代码验收 | 编译验收 | Play / GPU 验收 | 结论 |
|---|---|---|---|---|---|
| C1 设置权威与预算 | 无 | Renderer Feature 全局默认、组件局部覆盖；Terrain 密度和 URP 阴影仍为原真源；运行预算可调整 | Runtime / Editor Managed 编译 0 warning、0 error | 原场景 Play：预算 0 时 0 细节页，预算 9 时全草种合计 28 页；默认 2/8/12 Inspector 已核 | 代码和预算切换通过；2 Terrain 上限仍只具逻辑证据，未建新 Terrain |
| C2 树可见性开关 | C1 | 地形与 HZB 四模式独立，关闭 HZB 清旧状态；fade、迟滞、距离和主光开关传递 | 同上；本次 Editor Tundra 成功，未见目标 Metal warning | 同一候选 187、两机位四模式：机位 0 均 24/24；机位 1 两种 HZB 模式 39→33、两种非 HZB 模式 39→39；运行中切换正常 | 四模式通过；新 fade / 主光开关的独立画面 A/B 尚未完成，沿用旧 T4/T5 默认效果证据 |
| C3 Bound 与冻结快照 | C2 | 组件 / 格 / 实例或页三层线框；树颜色注明 CPU 与最终 GPU 阶段；指定相机一次异步读回 GPU 格、VisibleIndex、args | 同上 | 原 Play 对 `PlayerCamera` 快照：Tree 0 在 frame 3627 CPU 候选 228、最终 GPU index 217、HZB on；15 个树种均返回；旧 T6 的真实深度遮挡证据有效 | 冻结快照实测通过；本轮未新增 Frame Debugger 同帧截图，不能以线框单独判 GPU 可见 |
| C4 突隐根因 | C3 | 快照可列 GPU 剔除的 CPU 候选及世界盒位置 | 同上 | 山脊同机位 Y=160° 在 Both 与 Terrain-only 下树线无明显变化；另机位 HZB 剔除 6 个候选，但尚未证明误剔或真遮挡 | **未关闭**：三张图的具体树木未锁定候选 ID，同帧深度对照不足，不能宣称根因已修 |
| C5 总门与交付 | C1–C4 | AGENTS / README 已同步；临时验收入口和其 `.meta` 已删，包内 AppleDouble 已清 | 临时入口移除后 Unity Tundra 再次成功（日志 9738 行，1.93 秒）；Unity 6.6 Managed DLL 编译 0 warning、0 error；`git diff --check` 通过 | 宿主 Scene 与 Renderer 资产 SHA-256 与测试前一致；现有 Editor 后段无法取得截图，最终 UI 恢复状态未确认 | **验收未关闭**；按用户最新要求将已核验代码与本待办一同提交 `main`，不把提交当作 C4 / C5 通过 |

集中验收入口仅在 Play 内改变相机与 Feature 值并按结束逻辑恢复；运行中切换后，Unity UI 截图服务失效，未能确认最后一次山脊 hold 的恢复命令及 Play 退出。用户确认桌面已解锁后，UI 截图仍返回 `Screenshot unavailable`，系统 `screencapture` 也返回 `could not create image from display`。磁盘上 `Scene_PBR.unity` 和 `UniversalRenderer.asset` 的 SHA-256 与测试前相同，故没有保存临时相机或 Feature 值；再次操作 Editor 时应先退出 Play 或重新载入磁盘场景。临时入口已删，宿主 `.csproj` 最初尚保留旧编译条目，离线终编曾用一次性 `/private/tmp` MSBuild Remove target 排除；随后 Editor 自动刷新项目文件并完成 Tundra 成功导入，旧条目已消失，临时 target 和编译输出均已删。最终 UI 状态限制不记为验收通过。

## 2026-09-27 当前验收结论

此节是当前任务板；下方按日期保留的阶段记录只解释发现与修复过程，其中「待验」和「FD 阻塞」均为当时状态。唯一现有 `Scene_PBR` Editor 已完成集中 Play，Frame Debugger 已关闭。没有建立分支、新增 Terrain、启动第二个 Editor、batchmode 或 Player build。

| 任务 | 代码 | 编译 / 逻辑 | Play / GPU | 当前结论 |
|---|---|---|---|---|
| T0 七文档收敛与基线 | 同义项去重；被后续方案替代和明确排除项不计欠账 | 下方矩阵列出归属 | 原相机、1569×1874、300 帧基线：CPU Total P95 17.884 ms，GPU P95 44.522 ms | 通过 |
| T1 Bake 与迁移 | 草基础层及 `4×4` 细节页、独立树候选流；整批校验、变化文件暂存、失败回滚后才提交索引；重复 Mesh 仍保留独立 LOD 槽 | 故障注入与重复 Mesh 定向断言通过；最终 Runtime / Editor Unity 6.6 Managed 编译各 0 diagnostics | 原 `Scene_PBR`、`Scene_NPR` 已 rebake 并 Play；原 `Landscape` 的 `UpdateTerrainGrass` 无变化重跑后 153 个 `.bytes` 数量、大小、纳秒修改时间未变 | 通过；场景和生成资产在宿主工程，不在本包 Git |
| T2 草流式与驻留 | 每草 prefab 全局 8 细节页、2 Terrain 预算、确定性基础层、页代次与释放重入、运行时密度重建 | 预算 / 密度 / 释放逻辑断言通过；最终编译通过 | 现有 Terrain 多相机压力产生每草种 10 页需求，租约始终 ≤8，远页释放后可重入，快速重入 0；组件关开资源 `1/28/35/15/15 → 0/0/0/0/0 → 1/28/35/15/15`；密度 1→0→0.5→1 的 Draw 与实例数响应 | 当前允许的实景与预算门通过；三块独立 Terrain 实景未做，见限制 |
| T3 树可见性与 Metal | 可见格先于实例剔除；当前 RenderGraph depth 的 UV 原点驱动保守 HZB；三 lowering 写最终 VisibleIndex，CommandBuffer 顺序上传 | 当前 Editor 导入通过，最终源码编译通过；本次日志无 `HzbOccluded` 等目标 Metal 警告 | 三 lowering / 双 submesh args 各 70/70；相机转 120° 无成片误剔；候选 187 在真实遮挡前后 CPU 为 `True/True/True`、Metal index 为 `True/False/True` | 通过；多 Terrain 地形脊等未在现有场景单独构型 |
| T4 树 LOD fade | 每相机 hold / now、屏占比迟滞、邻档互补 dither、跨档及传送硬切；正交投影有独立口径 | 透视 / 正交、迟滞 / fade 断言通过；最终编译通过 | 同一候选 187 的 120 帧 Alpha 单调 `0→0.451→0.992`；中间帧 CPU 两桶 `1/1`，Metal args 两桶 `1/1`；起点、中段、终点 同机位画面未见整棵突现 | 当前画面门通过；截图保存异步，不能把每张实际帧的 Alpha 当成请求值 |
| T5 主光 CSM | 每相机每级联独立 index / args；fallback 角点改用正向世界视锥；实例与原生树偏置、软阴影按 URP 规则 | 最终源码与 Editor 导入通过 | 修后 3/3 球心在相机前，目标树入有效球；1/2/3/4 级联 atlas 均有实例投影，1/2/4 级联分别做最终地面强度 1→0→1 A/B；固定 TerrainCollider 地表点距相机 112/121/129 m，129 m 不再观察到该点实时影。Frame Debugger 地形渐隐常量 `z=0.0002959, w=-3.847756` 对应 128 m 截止 | 当前场景主光接影与 128 m 边界通过；原生 caster 并存、镜头外 caster 仅有代码链审查，未单独隔离 GPU 样本 |
| T6 VT / SH / Bound | VT 页有效性与普通地形回退、反馈数据自持；草树实例场景 `ambientProbe` 和逆转置法线；Bound 保留真实深度。相邻 VT shader 主光级联与软阴影变体已拆开 | 最终草树源码编译、VT ShaderImporter 成功；本次日志无反馈数组失效；修后 Terrain Forward 同时出现 `_MAIN_LIGHT_SHADOWS_CASCADE` / `_SHADOWS_SOFT` | VT 页表 alpha `0→255`、未就绪 / 越界 / 停用时地表有色；天空 Color / Skybox A/B 与同材质 Forward 间接光量级对照；转动 Play 相机后的 Bound depth / Gizmo 开关对照 | 三项独立验收通过；未做逐像素 VT 或 SH 数值读回。宿主 readonly database 报错另列，不归入植被通过项 |
| T7 性能与工程交付 | 架构与 README 对齐、仅保留正式运行路径；临时验收入口、编译产物和工作树 AppleDouble 已删 | 最终 Runtime / Editor Unity 6.6 Managed 编译各 0 error / 0 warning，Editor 删除临时入口后再次 Tundra 成功；`git diff --check` 与旧类型 / 全图草路径扫描通过 | VT 最后修复后、Frame Debugger 关闭，60 帧预热 + 300 连续有效帧：CPU Total P95 **17.767 ≤ 19.672 ms**，GPU P95 **11.980 ≤ 48.975 ms**；Draw 均值 202.5、RSS 2602.0→2601.9 MiB、图形驱动分配估计 856.8 MiB、驻留 1 Terrain / 28 页、页命中 / 驱逐 10080 / 0 | 当前必需工程门通过；本包由包含本记录的 `main` 提交交付，相邻 VT 修复见 `c81df93` |

### 当前 Todo 与验收边界

- [x] T0–T6：以上各门按代码、编译、适用 Play / GPU 分别核对；子门未被直接冒充父门。
- [x] T7 性能：最终 VT shader 变体生效后重采 300 帧；真实 Metal VRAM 无可靠计数，856.8 MiB 只是图形驱动分配估计。
- [x] T7 交付：临时入口、编译输出及两个包工作树 AppleDouble 均精确清理；相邻 VT 的 `c81df93` 已非强制推送至 `main`，本包以包含本记录的 `main` 提交交付。

场景中只有原有 `Landscape`。用户禁止新建 Terrain，故 2 Terrain 上限由预算逻辑验证，10 页压力由同 Terrain 多相机产生；三块**独立烘焙** Terrain 的实景画面不能写成通过。阴影的原生 caster 并存及镜头外 caster 代码链独立于颜色 VisibleIndex，但本场景未单独隔离它们的 GPU 结果。T4 画面序列来自同一目标树，截图异步，仅证明可见的渐变过程。`Scene_PBR.unity` 和宿主 `Assets/Generated/Foliage/Resources` 的 153 个 `.bytes` 不随本包 Git 推送；旧 Scene / MeshAsset 必须在目标工程 rebake。测试后重新载入磁盘上的 `Scene_PBR`，Editor 不再有未保存标记；场景和 URP 资产 SHA-256 与测试前相同。当前 Editor 退出 Play 后仍有 `attempt to write a readonly database`，发生于宿主 ShaderCache / AssetDB 过程，未见本包目标 NativeArray / Metal 警告；它不计作 Console 零错误。

### 历史阶段记录

以下 2026-09-26 与 2026-09-27 的中间态供复核根因，不再表示当前 Todo 或最终验收状态。

## 2026-09-26：七文档收敛

宿主 Unity 6000.6.0f1、URP 17.6、Metal。本包基线 `ce7b26d`，相邻 VT 包基线 `502515f`。只复用原有 `Scene_PBR` Editor，不建分支、不做 Player build。代码存在、编译通过和画面通过分别判断；子项通过不代表父项通过。用户已要求不再创建 Terrain，后续只使用原有的一个 `Landscape`。

### 任务板

| 任务 | 代码证据 | 编译 / 逻辑 | Play / GPU 证据 | 结论 |
|---|---|---|---|---|
| T0 七文档去重与基线 | 下表归并重复项，排除被替代路径 | 不适用 | 同相机 300 帧基线见下 | 完成 |
| T1 Bake 与资产迁移 | `FoliageAssetCodec`、`FoliageAssetWriter`：草基础层 + 4×4 页，树候选资产，删除旧 Scene 内嵌密度路径；草格计数先暂存，资产提交成功后才写回 Scene；树每 LOD 保留一个 mesh 槽，即使多个 LOD 引用同一 Mesh | 最新 Runtime / Editor 源码借本机 Unity 6.6 Managed 引用独立编译均 exit 0、0 diagnostics；重复 Mesh 的新 Bake 路径待 Editor 导入 | `Scene_PBR` 重新 Bake 并保存；1 Terrain、7 草种、15 树种、135 个 `.bytes`，Scene 文本无 `densityMap:`。`Scene_NPR` 在原 Terrain 执行 `BuildTerrainGrass` 并保存：旧 `densityMap` 0、新 `assetKey` 1、18 个 `.bytes`；Play 草可见，Console 两个错误均为宿主旧有 readonly database。`Scene_VT` 无草树组件 | 现有三场景资产迁移通过；**新异常安全路径和重复 Mesh Bake 尚待验收**；宿主 Scene 和生成资产不在本包 Git |
| T2 草页与驻留 | `FoliageResidency`、`GrassSector.GrassPage`、`GrassComponent.SetDensityScale`：2 Terrain / 每草 prefab 8 页预算、代次隔离、Burst scatter、卸载释放；修正跨 Terrain 草种键、先驱逐后加载、同帧视图 / 投影缓存及首次 Play 密度初始化；注册失败回滚原生草与 NativeArray，页构建失败释放部分资源；视锥边缘已驻留页保留 12 帧优先级；同 Terrain 树种共用一次 64×64 地形遮挡采样 | 最新 Runtime 源码借本机 Unity 6.6 Managed 引用独立编译 exit 0、0 diagnostics；此前 Editor 导入成功，最新高度采样与异常回滚 / 页迟滞尚待 Editor 导入 | 先前密度 1→0→0.5→1 时 Draw 173→116→171→173、实例 5754→93→2927→5754；原 Terrain 相机 X=80→800→406.5 时细节页 28→0→28，返回画面恢复；X=800 只证明细节页释放，单 Terrain 场景不能证明整地块卸载 | 草密度及单 Terrain 页路径有旧证据；最新回滚、页抖动、整地块释放与重入、三独立地块预算仍未验，父项不通过 |
| T3 树可见性 / Metal | `CommandBuffer.SetBufferData` 保证暂存与 dispatch 顺序；HZB 用 RenderGraph 相机 depth 的实际 `TextureUVOrigin` 构造投影，移除固定 Metal Y 翻转；保留格盒、保守 HZB、三 lowering 与多 submesh | 最新 HZB 路径 Tundra 编译及 Shader 导入成功，未见目标 Metal warning；最终 CSM 改动另见 T5 | 三 lowering、两 submesh 的 Metal args 各 70/70；新映射在原相机恢复密林、旋转 120° 无大片误剔。旧 10 树逐帧与真遮挡 A/B 基于被新映射替换的路径，不能直接继承为最终验证 | 新映射的真实遮挡、逐实例 GPU index、地形脊和多相机仍须定点复验；父项未过 |
| T4 双视点 LOD fade | Bake 读取 prefab `LODGroup` 阈值，实例 bound 合并所有 LOD mesh；透视 / 正交相机的屏半径各按对应投影计算，颜色与阴影 LOD 共用函数 | Unity 6.6 Editor 刷新 Tundra build success；透视 / 正交断言随 Renderer Feature 创建执行，独立 Managed DLL Runtime / Editor 编译各 0 warning / 0 error | 原场景近移路径 CPU 双桶 59 帧；在 Alpha=0.254 的同一 Game 相机帧，树种 9 的 fade-out / fade-in CPU 桶各 1，GPU Indirect args 的实例数也各 1。Frame Debugger 对 Indirect Draw 的零顶点显示不能用于实例计数 | **CPU 和 Metal GPU 双桶绘制通过**；正交相机画面、连续帧视觉平顺仍未验，父项不通过 |
| T5 主光 CSM | 每相机 / 级联独立 index / args；无原生 caster 时构建 atlas；软阴影 keyword / 质量与 URP 对齐。已将 fallback 级联角点改用 `ViewportToWorldPoint`，修复旧相机坐标基混用 | 最终角点代码仅本机 Unity 6.6 Managed DLL 离线编译 0 diagnostics；Editor 因 FD 耗尽中断导入 | 修前 1/2/3/4 级联 atlas 均有写入，但自定义树 `shadowAttenuation` 近 1、`ComputeCascadeIndex` 为 4，级联球在相机背后；修后尚无 Play/GPU 数据 | 级联方向修后受影、原生 caster 并存、128 米边界均未验；父项未过 |
| T6 VT / SH / Bound | VT 回退与反馈寿命、Grass/Tree `ambientProbe` 七向量及逆转置法线、Bound 真实深度路径分别处理 | VT 与共用 SH 源码曾成功导入；最终 TreeLeave/TreeBrak 原生法线改动尚待 Editor 重新导入 | Bound 转镜头同帧 depth/Gizmo 与开关对照通过；VT 未就绪及越界回退通过；天空 A/B 和同材质仅间接光 A/B 均为相近量级 | 缺页→驻留页交接和最终 Shader 导入未验；T6 总门未过 |
| T7 总门 | `AGENTS.md`、`README.md`、本记录按真实状态收敛；测试脚本与编译产物精确清理 | 当前 `git diff --check` 通过；最终 Runtime 独立编译 0 diagnostics；Editor 最新导入因 FD 耗尽中断 | 长会话 CPU Total 21.060ms 超 19.672ms 门；最终清洁 300 帧 P95 未取，真实 VRAM 不可得 | 未通过；全部必需门过前不提交、不推送 main |

### 2026-09-27 剩余验收 Todo

只使用现有场景与当前单个 Editor；冻结没有失败证据支持的新结构改写。因旧会话的 FD 与 TreeCullLodJob 越界，上一阶段已按授权关闭 PID 96877，并仅重开同项目 Editor PID 28832。本阶段在该进程的描述符增至约 1184 后，使用最新用户指令允许的单次重开：先退出 PID 28832，再从 Hub 打开同一项目 PID 84242，未并行启动第二个 Editor。新进程初始约 532 个描述符，HZB 修复编译和定点 Play 后约 578；Tundra 导入成功，宿主仍报 `attempt to write a readonly database`，故不将 Console 写成 0 错误。**本阶段允许的重开已使用；新进程已再次因 FD 耗尽拒绝 Play。额外一次重开仅在用户新的明确授权后进行。**以下状态与阶段表共同追踪，不以子项通过代替父项通过。

依赖重排：先关闭 G0 并导入 T5 角点修复，立即在原相机检查级联球是否落在前方、实例是否实际受影；再在同一 Play 会话复核 T3 新 HZB 映射与 T4 同树连续 fade。T1 迁移和 T2 单 Terrain 页预算 / 释放重入沿用已有可靠证据，只补失败路径与第 8/9 页抖动；T6 只补 VT 缺页交接和最终 Shader 导入；最后 T5 补 1/2/4 级联、128 米边界，T7 在清洁会话取一次可比的性能样本。三独立 Terrain 的实景门与“不新建 Terrain”冲突：仅作资产和逻辑层验证，并保留实景证据限制。宿主 FD 无法解除前，所有依赖 Play / GPU 的父门均保持未通过。

| 优先级 / Todo | 依赖 | 本轮最小判定与通过条件 | 当前状态 |
|---|---|---|---|
| P0 · G0 单 Editor 工程门 | 无 | 确认仅一个同项目 Editor；本机 Unity 6.6 Runtime / Editor 编译 0 diagnostics，Console 无阻止 Play 的错误，Metal 不再报目标未初始化 warning。若 FD 再耗尽，先定位宿主资源状态，不盲目重编。 | **再次失败**：本阶段单次重开后约 532→1642 FD，其中 `ShaderCache.db` 约 1282；Tundra `Could not register to wait for file descriptor 1488` 中断，Play 拒绝。Unity 旧 issue tracker 有 exFAT shader DB 同类现象，当前库已由 sqlite3 `integrity_check=ok`、文件可读且路径可写，无法仅凭此断定当前 fd 泄漏的 Unity 内部根因。新 CSM 角点代码只能离线编译，Editor/GPU 门受阻 |
| P1 · T1 Bake / 迁移 | G0 | 复核已生成索引和现有 Scene 的资产键；原 `Scene_PBR`、`Scene_NPR` 进入 Play 后无缺页 / 旧密度读取；重复 Mesh LOD 只在现有 prefab 确有该布局时核对一一对应，不制造测试 Terrain。 | PBR 与 NPR 原场景均 Play 通过；NPR GrassComponent 开关在同机位改变提交与实例数，证明新路径实际运行；重复 Mesh 负例无现成实景 |
| P1 · T2 草页与释放重入 | T1 | 同一原 Terrain 上运行密度 1→0→0.5→1，实际 Draw / 容量响应；每草 prefab 同时租约≤8，快速转向不连续驱逐第 8/9 页；禁用再启用现有草树组件，页、NativeArray、ComputeBuffer 与原生草树距离释放 / 恢复，重入画面恢复。2 Terrain 上限由现有资产与逻辑断言判定；不创建第三 Terrain，三独立 Terrain 实景证据单列限制。 | 密度及单 Terrain 页往返旧证据保留；本轮停用→重入资源 28/35/15→0/0/0→28/35/15 直接读数通过；预算逻辑断言通过；2 Terrain 实景与长转向抖动尚有限制 |
| P1 · T3 Metal 可见性 | G0 | 沿用三 lowering / 双 submesh Metal 结果；当前同机位密林和 120° 转镜头无 HZB 误剔，且真实前景后仍能剔除。核对旧 10 树及地形脊、多相机的可用实景；无深度走保守保留。目标 Metal warning 为 0。 | 新 A/B 发现先前 10 树样本未覆盖大面积误剔：关闭 HZB 后密林恢复；去掉硬编码 Y 翻转亦恢复。已改为从 RenderGraph 深度纹理 UV 原点构造同一投影矩阵，Tundra 编译和同机位 Play 密林通过，120° 转向画面正常。真遮挡 / 旧 10 树须按新映射定点复验，父项仍开 |
| P2 · T4 LOD fade | T3 | 沿用同帧 CPU / GPU 双桶 1/1；原相机跨相邻 LOD 的连续画面平顺、无整棵突现；跨档 / 传送硬切，正交相机屏占比路径按现有断言及最小画面对照通过。只采必要关键帧。 | 非暂停 Play 已把原资产中同一棵树的 `hold=1 / now=0 / alpha=0.916 / fading=True / hardCut=False` 与目标画面对应；先前同帧 CPU / GPU 双桶各 1；正交相机移动 X392→406 后该树保持 LOD1。尚无能证明同一树冠像素连续的序列，父门仍开 |
| P0 · T5 主光 CSM | G0；完整门再依赖 T3、T4 | 先在原相机核对修后级联球心位于相机前方、树叶 `ComputeCascadeIndex` 在有效级联、实例 `shadowAttenuation` 和地面受影；再沿用已有 atlas 写入证据，只补 1 / 2 / 4 级联的最终受影、原生 caster 并存及 114–128 米渐隐 / 128–512 米无实时影。测试值恢复 3 级联。 | 修前同材质只输出 `mainLight.shadowAttenuation`：实例树叶几乎全白、原生有大量深灰 / 黑；`ComputeCascadeIndex/4` 显示实例落到级联外索引 4。旧 `CalculateFrustumCorners` 角向量与 `cameraToWorldMatrix` 的前向 Z 坐标基混用，使球心落在相机背后；现改用 `ViewportToWorldPoint` 世界角点。**最终修复仅独立 Unity 6.6 Managed 编译 exit 0；Editor 编译因 FD 中断，尚无修后 Play/GPU 证据。** 父门未过 |
| P2 · T6 三项独立画面 | G0 | VT 的 Edit / 刚进 Play / 缺页 / 已加载 / 越界 / 退出无地形黑面和反馈寿命异常；SH 天空 A/B 沿用旧图，同机位同材质 Forward 与实例的仅间接光量级须一致；Bound 沿用转镜头开关图与同机位 depth / Gizmo 归因，不把 VT 色面当作 Bound 证据。 | Bound 同帧 depth/Gizmo 与转镜头画面通过；VT 未就绪和缩小覆盖范围的真实边界画面通过，缺页到页到达的交接仍待验。TreeLeave 临时只输出间接光的同机位 A/B：实例与原生都呈暗色、处于相近量级，排除固定 SH 导致的一侧独有大亮度差；诊断 Shader 已撤销。七向量数值仍未直接读回；天空变化响应旧证据有效，T6 总门因 VT 未闭 |
| P3 · T7 性能与交付 | T1–T6 必需门 | 同场景 / 相机 / 分辨率的清洁会话 300 帧 P95 CPU Total≤19.672ms、GPU≤48.975ms，记录 Draw / RAM / 图形分配与页命中驱逐；缺真实 VRAM 读数则明确限制。集中更新 AGENTS / README / 本表，精确删除探针、编译产物与 AppleDouble，核对双包 Git；只有必需门有对应证据后才写提交说明并推送本包 main。 | 待前置项；长会话旧采样超 CPU 门，不沿用为清洁性能结果。本轮依赖顺序为 T5 受影根因→T4 连续画面及 T2/3/T6 未闭子项→清洁 T7，不复测已通过的级联写入 / lowering / Bound |

### 2026-09-27 集中功能 Play 阶段门（覆盖上方旧阻塞状态）

本阶段只运行 PID 41044 的原项目 Editor，`Scene_PBR` 仍为唯一 Terrain；文件句柄约 528→657，未重开或启动第二实例。临时诊断入口曾在写入中被 Unity 自动导入并出现 `CS0103`，最终脚本需再完成一次 Editor 导入后才能判编译门；旧 `attempt to write a readonly database` 仍存在，另记宿主日志。原 URP 资产的 128 米阴影、3 级联已恢复，测试前后 SHA-256 同为 `31978bcfb85c52c62396651f944b6cda04a39108d761ac17e8768b17f86cca34`。

| 任务 | 代码 | 编译 | Play / GPU | 本阶段结论与剩余判定 |
|---|---|---|---|---|
| G0 | 本包最终路径未因诊断改写；临时入口只用于验收 | Unity 刷新 `Tundra build success` 后进入原场景 Play，目标 Metal warning 未在本次新日志出现；临时入口后续增补尚待最终重导入 | 原 Editor 可以连续运行；File Descriptor 未再耗尽 | 功能会话可用；最终编译门在删除临时入口后重验 |
| T1 | 批量写入器先校验 / 暂存、后提交索引，失败回滚；重复 Mesh LOD 保持两独立槽 | Runtime / Editor Unity 6.6 Managed 编译 0 diagnostics；离线写入故障注入通过 | 合并入口的现有 Mesh 复用定向断言 PASS；PBR/NPR 迁移 Play 旧证据有效。一次 `UpdateTerrainGrass` 后，153 个 `.bytes` 的文件数、大小与纳秒修改时间摘要未变 | Editor 中新事务路径是否真正执行到 no-op 提交仍需 Console / 选择状态确认；不重烘大量旧资产 |
| T2 | 8 页 / 草种、2 Terrain 预算与代次路径见代码 | 第 8 页成功、第 9 页拒绝及释放重入逻辑断言已有 | 单相机 242 帧扫视：每草种最大需求 4、快速重入 0、命中增量 6888、驱逐增量 0、租约上限 PASS | 不把“未触及第 9 页”写为压力通过；下一次只用原 Terrain 的临时 Game Camera 制造需求，三独立 Terrain 实景继续受禁止新建 Terrain 限制 |
| T3 | 当前 RenderGraph depth UV 原点进入 HZB，三 lowering 和双 submesh 路径保留 | 本阶段 Unity Editor 导入成功，无目标 `HzbOccluded` Metal warning | 候选 187 的 CPU chunk 和 Metal VisibleIndex 均可见，LOD=1；原相机 120° 转向旧证据有效 | 真实不透明遮挡的 1→0→1 和多相机还待定点复验 |
| T4 | hold / now、互补 dither 桶与透视 / 正交屏占比路径保留 | Unity 6.6 Managed 与 Editor 已编译 | 同一候选相邻 LOD 在 120 帧内 Alpha 单调：0.000→0.451→0.992；此前同帧 CPU / GPU 双桶各 1 | 仍需同一树冠起 / 中 / 末画面判连续性，不以状态数值代替画面 |
| T5 | fallback 级联角点用相机正前方世界角点，每相机 / 级联独立 index / args | 修后代码在本次 Editor 成功导入 | 3/3 级联球心位于相机前方，目标树落入有效球；Frame Debugger 中实例 `FoliageShadow` 写入 4096² D16 atlas。原机位阴影强度 1→0→1 的 Game A/B：树冠与林下地面随之明显变亮 / 恢复。1、2、4 级联切换均维持最终可见画面，随后恢复 3 | 修后实际受影子门通过；各级联最终地面受影和 114–128 米渐隐的定点证据尚需补足，不以 atlas 写入代替父门 |
| T6 | VT、SH、Bound 各自路径未混淆 | 本次相关源码与 shader 已在 Editor 导入 | VT 同一地形页表 alpha 从无效 0 到驻留 255；草树、地形 Play 画面可见，无本次反馈数组释放异常。天空 SH 与 Bound 的旧独立 A/B 继续有效 | VT 缺页交接子门通过；退出 Play 后日志仍有宿主 readonly database，未见 `FDecodeFeedbackJob.encodeDatas has been deallocated`；最终汇总前核对退出状态 |
| T7 | 文档与临时入口待收敛 | 最终源码编译仍待删除临时入口后执行 | 旧基线 Game 1569×1874；本次 Frame Debugger RT 1547×1742，尚不可比 | 关闭诊断并恢复相同像素后采连续 300 帧；不满足 CPU ≤19.672ms、GPU ≤48.975ms 则不能提交 / 推送 |

### 2026-09-27 阶段门：单 Editor、迁移与资源重入

| 任务 | 代码 | 编译 | Play / GPU | 结论与后续验收 |
|---|---|---|---|---|
| G0 | 未增建 Terrain / 分支 / 第二 Editor；关闭旧 PID 96877 后只由 Unity Hub 重开同一 LandscapeExample，新 PID 28832 | 新 Editor Tundra build success，导入本轮 Tree Job 修复；当前日志未见目标 Metal warning 或 C# 错误 | 旧进程约 673 个打开描述符，重开后约 527，短 Play / 树组件重入后约 520；切换原有 NPR / PBR 场景后约 755，其中约 451 个是同名 `Library/ShaderCache.db` 的不同 inode 句柄。工程卷是 exFAT，`attempt to write a readonly database` 从 Editor 启动、ShaderCompiler 连接前后就出现，早于本轮 Play。当前 Play 仍可运行，尚未再次报 FD 耗尽 | 文件描述符耗尽在重开后一度解除，但 ShaderCache 句柄增长说明宿主风险仍在；数据库错误与 ShaderCache 句柄相邻发生，尚无堆栈证明二者同根，更不能归为 Foliage 异常。唯一允许的 Editor 重启已用完 |
| T1 | Scene_PBR 与 Scene_NPR 均有新 assetKey，当前 Assets/Generated/Foliage/Resources 共 153 个 .bytes，对应此前记录的 135 + 18；Scene_PBR 不含旧 densityMap | 当前 Editor 导入成功；切换 Scene_NPR 并 Play 后 Editor.log 没有缺页、旧密度或 C# 加载异常 | Scene_PBR 原 Terrain 的草树在 Play 绘制。Scene_NPR 只有 GrassComponent；同机位关闭时 Game Stats 是 243 Draw / 54,356 instances，开启时是 95 Draw / 131,156 instances，草画面保持可见，证明迁移草组件实际接管绘制。测试后退出 Play 并恢复 Scene_PBR；没有新建 Terrain。重复 Mesh 的每 LOD 独立槽有代码路径，本场景未证明该负例 | 两个现有场景的迁移与 Play 路径通过；重复 Mesh 负例仍是代码审查结论，不能冒充画面实测 |
| T2 / T3 资源寿命 | TreeSector 现在持有格视图和剔除 JobHandle，释放高度图、格数据前等待完成；TreeCullLodJob 仅在高度数组达到固定格尺寸时启用地形遮挡，否则保守保留候选 | 修改文件 git diff --check 通过，新 Editor Tundra 导入成功 | 旧会话在 Play 中切换 / 刷新后产生大量 TreeCullLodJob.SampleHeight 的 NativeArray 长度 0 越界，Draw Calls 曾异常升至约 99,666；已立刻停止。新 Editor 同场景短 Play，树组件关→开后恢复约 212 Draw / 5,754 实例，新日志无该异常。同一 Play 的直接快照为开启 `1 Terrain / 28 detail leases / 35 grass ComputeBuffer / 15 tree matrix ComputeBuffer / 15 tree bounds NativeArray`，草树同时停用后依次为 `0 / 0 / 0 / 0 / 0`，重启后回到原值；快照所用临时菜单与 meta 已删除 | 单 Terrain 的实际释放与重入通过；每草种 8 页由租约上限与现有断言验证，2 Terrain 上限没有独立三地块实景证据，不能将父项扩大为该画面通过 |
| T3 · Metal lowering | `TreeVisibility.compute` 的 `CullInstances`、`ExpandMaskToIndex`、`ExpandRunToIndex`、`FilterIndexHzb`、`CopyArgsCount` 实际执行；原包仍使用统一 `VisibleIndex` | 当前唯一 Editor 导入临时验收入口成功，末次日志没有目标 `HzbOccluded` / `MaskBit` / `FrustumDistance` 未初始化警告 | 在 Metal 上对 70 个候选和满位尾 chunk 逐条运行三种 lowering；每条 GPU 读回排序后均为 0–69，两个不同 indexCount 的 submesh args 实例数均为 70 / 70；三条 PASS 均写入本轮 Editor.log。临时菜单、meta 和 AppleDouble 已删除 | 三种 lowering、64 位尾块、两 submesh args 的 GPU 功能门通过；真实镜头的 HZB 误剔保留此前 10 树/120°/120 帧和不透明遮挡 A/B 的有限证据，地形脊、多相机不扩写为通过 |
| T5 | 自定义 fallback 仍保留：无原生 caster 时 URP 的 ExtractDirectionalLightMatrix 实际返回失败，替换尝试已完整撤回 | 撤回后 Tundra 导入成功；本轮 Editor.log 无目标绑定异常 | 同机位自定义树 1 级联出现大块黑影，关自定义树后原生树在 1 级联亦偏暗；阴影强度 0 时明度恢复，故该暗区不是天空 SH 且尚不能判为本包独有错误。1 级联 atlas 有投影、3 级联最终 atlas 有树影；本轮 Frame Debugger 补得 2 级联 `87` 个 Foliage Shadow 事件及 4096×2048 两块树影，4 级联 `132` 个事件及 4096×4096 四块树影。测试后直接核对宿主资产恢复 `3` 级联、128 米、原始 split 及 border，草树启用 | 1 / 2 / 3 / 4 级联的 atlas 写入通过，3 级联地面强度响应通过；单级联暗区与原生阴影的差异、128 米附近视觉渐隐仍没有足够归因，**T5 视觉父门未通过**。不以 Draw 数替代地面受影或边界验证 |
| T6 · VT / SH / Bound | VT shader 的 `_VTReady`、范围及页表 alpha 门控回退到 URP `StandardSplatmapFragment`；草树实例从 `ambientProbe` 按 Unity 七向量打包，HLSL 采用 URP 同一 L0/L1、L2 及 Gamma 求值；Bound 保留真实深度 | 本轮唯一 Editor 末次导入 Tundra build success，日志无 `FDecodeFeedbackJob` 数据失效、数组越界或目标 Metal warning；宿主 readonly database 另列 | 原场景 Play 同机位 VT 启用时地表正常；停用 `VirtualTextureVolume` 后地表仍有颜色、没有黑面；缩小覆盖范围至 X256 并关→开后，边界内外地表都有颜色，退出 Play 恢复 X512。天空 Skybox / Color A/B 有既有图证。Bound 在复现角度的本轮 Frame Debugger：事件 298 `Copy Final Depth` 读取 1547×1742 `_CameraDepthAttachment` 并输出同尺寸 GameView RT；事件 299 后的 16 个 `DrawGizmos` 使用 `Hidden/Editor Gizmo`，`ZTest LessEqual`、`ZWrite Off`，同机位线框仅被真实前景遮挡，无原先笔直大块分界 | **Bound 当前场景画面与深度门通过**；Render Scale 1 已保留。VT 未就绪和缩小范围的真实边界回退通过，有效页与缺页交接尚未逐帧验；SH 七向量与 URP 公式可静态核对，但同材质 Forward 数值未采。T6 总门因 VT / SH 剩余项未关闭 |

本轮定点补验：`Scene_PBR` 原 Camera `(406.5,16.4,229.5)` 面向有地表的同一视角，在 Play 内将现有 VT Volume 从 X512 临时改为 X256，并关→开使 `OnEnable` 重算覆盖矩形。相机 X=406.5 位于缩小范围右边界 X=384 外，画面同时可见边界两侧地表，均保有正常颜色，没有黑面或笔直暗界。退出 Play 后 Inspector 恢复 X512、组件启用；本测试证明越界回退，不等于证明有效页和缺页交接完全无色差。

T4 补验先从现有烘焙 `tree_9.bytes` 只读解析出候选 43 位于 `(430.01,18.94,237.89)`，树种 9 在 Scene 内为三档，阈值 `1/0.6/0.3`。原 Camera 在 Play 内朝该树设为 `(391,16.4,222)`、Yaw 69°、Pitch -15°，临时 Fade Duration 2 秒。第一次直接移到 X=400 跨 9 米，超过 `ViewDiscontinuous` 的 8 米传送阈值，属于预期硬切，不可作为 fade 证据；随后暂停逐帧改为 X391→396→400→406，每步不超过 6 米，目标树在首帧和之后 60 帧始终可见，未见整棵消失。由于普通 Game 图不能把这棵树在所有重叠树冠中逐像素分离，也未取得同一帧的候选 43 LOD 状态，**这批图仍不足以关闭连续 fade 视觉门**。退出 Play 后原 Camera、0.5 秒 Fade Duration 和原 debug 开关均由 Editor 恢复；没有保留中间帧。

本阶段没有进行 Player build、额外 Terrain 或性能判定。旧异常日志在 Logs/Editor-prev.log 约 148 MiB，已将可复查的堆栈入口和症状写在本表，并精确删除该轮转日志。T2 单 Terrain 资源门已有直接读数；T3 三种 lowering / 多 submesh 的 Metal 合成输入验收已通过，真实镜头范围仍受单场景限制；T4 连续画面仍待验。用原 Play 相机两段移动至此前 GPU 双桶点 `(395.62,16.4,238.43)`，稳态画面和日志正常，但普通 Editor 截图的延时大于 2 秒临时 fade 窗口，不能把这次截图当作连续过渡证据；退出 Play 后相机与 fadeDuration 均还原。T5 和 T6 各自维持独立画面门，T7 在前置门关闭后才运行。

T4 又在唯一 Editor 的 Play 中把根相机分两段移至上述 GPU 双桶点：先于 `(400,16.4,235)` 稳定，再暂停，将相机移到目标点并逐帧推进 16 帧。Play 画面没有整片空树，但所见树群中无法把特定树种 9 的那一棵与前后 LOD 像素一一对应；逐帧图不能证明该实例的视觉连续性。CPU / GPU 双桶 1 / 1 的既有证据保留，**T4 连续画面仍未通过**，不会用这批相似截图占用磁盘。

T4 定点复核只读原有 `tree_9.bytes`，用一次性 Editor 菜单把候选 43 绑定到运行时数组索引 187。暂停逐帧日志在第 2561 帧读到 `hold=now=stable=0, alpha=1`，编辑器重复渲染会推进状态，这组不作真实过渡证据。恢复正常 Play 后，第 3026 帧同一索引、相机 X406 为 `hold=1, now=0, stable=1, alpha=0.9161143, fading=True, hardCut=False`；目标树仍在 Game 画面。此前真实 Play 的 Alpha 0.254 帧，同树种两个桶的 CPU 和 Metal GPU args 都是 `1/1`，证明状态机与双几何提交实际运行。临时改为正交相机、尺寸 30 后，相机 X392 与 X406 时该索引均为 `hold=now=stable=1`，说明平移未触发错误的透视 LOD。退出 Play 后投影恢复 Perspective，原相机姿态和 Fade Duration 恢复。这些证据没有量测同一树冠的连续帧像素变化，T4 画面父门仍开。一次性菜单脚本和 `.meta` 将在下一次 Editor 刷新前删除。

T5 / T6 归因复核：同一原 Terrain、原 Camera `(406.5,16.4,229.5)` 的 Play 中，临时关闭 `TreeComponent` 让原生 Terrain 树接管，再打开；实时阴影启用时原生树冠与树下地表明显更暗，实例树较亮。保持同场景，临时关闭相机 `Render Shadows` 后，两种绘制的树冠都恢复较亮绿调，说明阴影是这次亮度差异的主要变量；无阴影对照只证明 SH / 直射光处于相近视觉量级，不能充当逐像素或系数数值相等。Frame Debugger 在实例 `Landscape/TreeLeave` 的 `ForwardLit-Instance` Draw 看到 `_MAIN_LIGHT_SHADOWS_CASCADE` keyword 与 4096×4096 `_MainLightShadowmapTexture`，因此问题不是完全缺阴影变体或贴图绑定。接收坐标、阴影图内容和偏置仍须定位；当前证据不支持修改 SH 系数。退出 Play 后相机 `Render Shadows`、树组件及原场景设置均恢复。这组 A/B 使 T5 最终画面门明确失败，不能仅凭 atlas 存在宣布通过。

T5 软阴影定点修复：URP 17.6 的 `SampleShadowmap` 只有在 `_SHADOWS_SOFT` 或各档专用 keyword 启用时才按 `_MainLightShadowParams.y` 进入 PCF；此前 fallback 虽传入 Medium 值 2，实例 `TreeLeave` 的 Frame Debugger keyword 列表只有 `_MAIN_LIGHT_SHADOWS_CASCADE`，实际走单点硬采样。`SetupShadowReceiver` 现在按本级联主光是否启用软阴影显式切换本包 shader 已编译的 `_SHADOWS_SOFT` 变体。现有 Editor 导入后 Tundra build success，原场景 Play 的同一实例 Draw 同时显示 `_MAIN_LIGHT_SHADOWS_CASCADE` 与 `_SHADOWS_SOFT`，并绑定 4096² atlas；退出 Play 后原设置恢复。这只关闭**软阴影变体绑定**子项。原生与实例阴影面积 / 亮度差、128 米边界仍未完成最终画面对照，T5 父门保持打开。

T5 后续定点复核：同相机、同 3 级联数下，原生 Terrain 树的 Frame Debugger 阴影图在左上象限树冠较密，自定义 fallback 阴影图投影分布较疏；两路径的级联投影不同，因此图形分布差尚不能直接解释为丢失 caster。代码真源另有明确差异：`TreeLeave` / `TreeBrak` 原生 `ShadowCaster` 固定深度偏置 -0.05、法线偏置 0，而实例 `FoliageShadow` 使用 URP 当前 `_ShadowBias`；原主光法线偏置为 0.4。现将两 shader 的原生 ShadowCaster 改为与实例同用 URP `ApplyShadowBias` 和逆转置世界法线，Shader 刷新后原场景 Play 成功、无目标 Shader 错误。同机位临时关 TreeComponent 后，原生树冠仍明显比实例树暗；重新启用并退出 Play 恢复现场。**偏置不一致已清理，但这不是受影差异的全部根因，T5 画面门继续失败。** 后续只针对级联投影、caster 覆盖及接收坐标定点诊断。该轮 Play 后 Editor 描述符已升至约 1184；下一次 GPU 诊断前使用用户本阶段允许的同一 Editor 单次重开，避免把宿主 FD 错误混入功能结论。

T3 新阶段门（代码 → 编译 → Play / GPU → 结论）：先精确撤销临时测试里传入 `null` depth 的 HZB 开关；该 A/B 在原相机使密林从稀疏恢复密集，说明大范围可见树被错误 HZB 剔除。随后仅去掉 `TreeVisibility.compute` 的固定 `uv.y = 1-uv.y`，保持 HZB 执行，同机位密林仍恢复，转动 Play 相机约 120° 后近树保持可见。URP 17.6 `RenderingUtils.ComputeInverseViewProjectionMatrix` 按深度纹理 `TextureUVOrigin` 决定 GPU 投影方向；本包之前使用 `GL.GetGPUProjectionMatrix(..., true)` 后又固定翻转 UV，标准 BottomLeft 中间纹理会二次翻转。最终路径现在在 `FoliagePass` 的 RenderGraph 回调查询该帧 depth handle 的 UV 原点，按相同规则从当前 `UniversalCameraData` 投影与视图算矩阵，再传给 `BuildHzb`、格盒和实例盒测试；无硬编码 Metal Y 翻转。新 Editor 导入 `Tundra build success (2.07 seconds), 25 items updated`，原相机 Play 密林与无 HZB 对照视觉一致、120° 转向未见大面积误剔，日志无目标 Metal warning / C# 错误。**根因修正和上述画面子项通过；新映射的真遮挡、旧 10 树逐帧 GPU index、地形脊 / 多相机仍待定点复验，T3 父项暂不通过。** 两次诊断均在 Play 外撤销临时修改，没有留下绕开 HZB 的开关或测试资产。

T6 SH 定点复核（代码 → 编译 → Play → 结论）：临时让 `TreeLeave` 的普通 Forward 与程序化实例 Forward 仅输出各自的 `indirectDiffuse`，不改变原相机、树材质、天空或地形；原生 / 实例两种模式的树冠均为相近的暗色量级，不再被直射光或实时阴影遮蔽比较。临时输出已在 Play 外恢复正式光照式；Grass / Tree 的七向量打包逐项符合 Unity Core `SHCoefficients`，Scene_PBR 树 prefab 均禁用局部 Light Probe，天空 Skybox / Color A/B 的实例响应已有证据。TreeLeave / TreeBrak 普通 Forward 法线同步改为 URP `TransformObjectToWorldNormal`，与程序化实例逆转置法线保持相同非等比缩放语义；该最终法线改动尚待 Editor 刷新。**SH 来源、公式及同机位间接光量级有代码和 Play 证据；没有七向量 GPU 数值读回，不能宣称逐系数完全相等。** 当前树冠暗色是场景 ambientProbe 的表现，先前正常光照里原生 / 实例的显著亮度差须在 T5 继续查阴影接收。

T5 级联球根因定位（代码 → 编译 → Play / GPU → 结论）：为避免直接光与 SH 互相掩盖，短暂把同材质 `TreeLeave` 两个 Forward pass 分别改为仅输出 `mainLight.shadowAttenuation` 和 `ComputeCascadeIndex/4`，每次只在现有 Play 的同一原相机临时开关 `TreeComponent`。阴影衰减图中实例叶片几乎全白（接近 1），原生树叶有大量深灰 / 黑；级联编号图中实例几乎全白（索引 4，落在 0–2 实际级联外），原生为级联内的灰度。Frame Debugger 在自定义实例 Draw 显示球 0/1/2 中心 X 约 `408.97 / 415.92 / 463.00`，而当前相机 X=406.5、Yaw=-50.629°，视线向 X 减小方向；球心沿相机背后增长。`BuildFoliageShadowSlice` 原用 `CalculateFrustumCorners` 返回的视空间向量经 `cameraToWorld.MultiplyPoint3x4`，与当前相机正向不一致。现改用 `Camera.ViewportToWorldPoint` 直接取得 0/1 视口四角在 near/far 距离的世界位置，再计算球与光空间投影；Unity API 明确其 z 为从相机起的正向距离。修改后的本机 Unity 6.6 Runtime Managed DLL 离线编译 exit 0、0 diagnostics，`git diff --check` 通过。**Editor 在刷新这项修改时 fd 1488 注册失败，Tundra 中断且 Play 被拒，修后级联编号、atlas、地面受影、128 米边界均未验，T5 父项未过。** 诊断 shader 已在磁盘恢复正式光照式；当前未成功重导入的 Editor 内存里可能仍是旧诊断变体，不能当作最终画面。未创建 Terrain、分支或测试资产。

### Play 旋转后的复核

用户再次观察到阴影距离异常、近远植被闪现、看不到 LOD fade。相机在 Play 中由 Y=-50.629° 转至 20° 对照后已恢复原角度；这次未锁定同一棵树的首次消失帧，因此不能单凭截图指认 HZB 或 URP。代码有两个确定的 LOD 缺陷：`BuildTerrainTree` 将每个 prefab 的 LODGroup 阈值替换为 `1 - lod * 0.03125`，场景实际序列化为 `1 / 0.96875 / 0.9375` 等；`Geometry.GetProjectionMatrix` 对输入直接取 `tan`，而颜色 / 阴影调用方传入的是 `Camera.fieldOfView` 的角度值，且并非半视角弧度。8% 的迟滞还宽于相邻阈值的约 3.1% 间距，容易跨档硬切，使双桶 dither 难以被触发。旧断言没有覆盖 Bake 阈值与角度单位，故原 T4“代码通过”结论撤回。

本场景 `Terrain.treeDistance=512`、URP `Shadow Distance=128`、`Cascade Border=0.10909091`；实时阴影约在 114–128 米渐隐，树仍可绘制到 512 米。用户明确选择保留该距离与性能预算，不能将 128–512 米没有实时影判为缺陷。自定义 CSM fallback 只验过 atlas 写入与地面光强响应，不能推定 128 米边界或级联稳定。旋转时对象本体闪现另走颜色可见性链：CPU 格盒 / 地形遮挡、GPU HZB / VisibleIndex、最后 Indirect Draw；须在同物体、同机位逐层对照。树包围盒原来只取 LOD0 mesh 的 bounds，本轮已改为合并所有 LOD 并重烘；是否足以消除原先观测到的误剔仍待连续帧复验。以上均不归因于 VT 色面或 Bound Gizmo。

本轮修正：`BuildTerrainTree` 和通用 `MeshAsset` Bake 读取 prefab 的实际 LODGroup 前档阈值；`Geometry` 与 CPU / 阴影 LOD 使用角度单位正确的投影和屏半径；树实例盒合并所有 LOD mesh 的 bounds。只在原有 `Landscape` 执行 `BuildTerrainTree` 并保存，场景仍是 1 Terrain、生成资产仍 135 个；旧的固定阈值已从 Scene 消失。另发现同一树种多个 LOD / bucket 共用 `m_Chunks`、`m_RwChunks`、`m_Runs`、`m_SrcIndex` 暂存 buffer：即时 `SetData` 可在前一项排队的 GPU dispatch 消费前覆盖数据。改为同一 `CommandBuffer` 的 `SetBufferData` 顺序上传，并把颜色和主光 index / args 上传排进对应的命令流。Unity 官方 API 明确它会添加 buffer 数据命令；此修正解决了代码上的时序缺陷，但还要在 Frame Debugger 核对每桶结果与旋转连续帧，不能据此宣布闪现已消失。

同机 Play 复核时先在固定坐标把 Y 角转至 -30°、0°，再沿 Z 每次前进 5 米；稳态画面无空白树群，Frame Debugger 捕获了当前相机深度输入及树实例 Draw。为捕捉 fade 曾在 Play 临时把 `Fade Duration` 调至 Inspector 上限 2 秒，并暂停前移帧；没有可靠记录到相邻 LOD 两个 bucket 同时有非零实例，故 T4 仍不通过。退出 Play 后相机、`Fade Duration` 与 debug 开关由 Editor 还原，未保存测试值。

再用现有 Editor 的一次性菜单按固定路径复现：根 `PlayerCamera` 是活跃相机，场景中 `PlayerController` 子相机的 `m_IsActive: 0`，因此先前“可能切到另一台相机”的猜测撤回。Frame Debugger 同帧显示 `DrawOpaqueObjects` 只画地形，后续 `Foliage` 自定义 pass 才加入 Play 树草。旋转 121 帧没有 LOD 变化；固定朝向向树群近移并返回 121 帧时有 88 帧同一树视图持有 fade，且 fade-out / fade-in CPU 桶同时非零。首次双桶帧已暂停并观察 Play 画面；启用 Frame Debugger 后采样路径继续推进，因此该捕获不能当作同一帧两个 GPU 实例桶的严格证据。诊断脚本、`.meta` 和 AppleDouble 已精确删除，Play 相机回到原坐标且未保存测试姿态。转镜头闪现仍须固定同一实例，对照 CPU chunk、GPU VisibleIndex / args 和相机 depth 才能判定根因。

随后固定原场景根 `PlayerCamera`，按同一 120° 往返路径逐帧采 10 棵树；只统计树顶处于画面中央且其视线未被地形挡住的帧。修复前其中 3 棵 CPU chunk 持续可见，GPU VisibleIndex 却分别缺失 34/34、15/15、21/21 帧。只在诊断期间关闭 HZB，三棵全部恢复；在 HZB 开启的正式路径把投影 UV 的 Y 转成 Metal depth `Load` 的行原点后，三棵也全部恢复。另把临时不透明盒放到本来可见的树前，盒存在时 GPU 正常剔除，移走后恢复。由此确认了这批近远树消失的深度坐标根因，同时保留真实遮挡。诊断开关与菜单脚本均已删除，盒未保存到 Scene；这组有限路径不能替代地形脊和所有相机的画面验收。

后续代码复核修了三个边界：驻留缓存原只比较帧号和视点位置，现同帧还比较视图 / 投影矩阵，防止只旋转相机却沿用旧页需求；草组件在首次注册时先读取 `Terrain.detailObjectDensity`，防止第一帧等待页 Flush 时把新页误设成零密度；草 Bake 先编码并提交所有页，再把新格计数和资产键写入 Scene 内存，失败时不留下半迁移状态。三项均在现有 Editor 刷新编译并 Play 冒烟，容量、故障注入和资源释放仍需专门验收。

LOD 增补了正交相机的固定屏半径投影，颜色与主光阴影均走同一计算；主光 fallback 改用锁定 URP 17.6 内部质量函数，当前帧 `_MainLightShadowParams.y=2` 与宿主 Medium 设置一致。Frame Debugger 对 Indirect Draw 的实例数显示为横线 / 零顶点，事件列表还会刷新，故改在现有 Play 的 `endCameraRendering` 后直接读取 GPU args。原 `PlayerCamera` 从 `(406.5,16.4,229.5)` 沿前方每帧 0.16 米走至 14.4 米后返回；树种 9 在 Alpha=0.2536368 时，fade-out / fade-in 的 CPU 计数为 1/1，GPU args 实例数也为 1/1，相机位置 `(395.62,16.40,238.43)`。这一帧证实两档确实提交到 Metal；连续帧画面平顺仍须单独判断。临时探针随后删除，Play 测试值不保存。

### 七份文档去重矩阵

原文：`Foliage_Build优化Plan`、`Foliage_Upload优化Plan`、`Foliage改进Plan`、`Grass内存与流式加载需求`、`Tree结构与可见性优化Plan`、`Foliage结构优化需求`、`InfinityFoliage-植被系统架构报告`。同义需求只计一次。

| 归并能力 | 本轮前 | 最终归属与证据 |
|---|---|---|
| 草 packed、私有 JobHandle 撒点、可见优先多 run 上传 | 已实现、运行成本未验 | 收敛为页内单一路径；密度改变时 GPU 容量、Draw、实例数响应已验 |
| 草基础层 + 4×4 页、2 地块 / 每草种 8 页 | 未实现 | 迁移、单 Terrain 释放重入和 10 页需求 / 8 页租约已验；三独立 Terrain 实景按禁建限制保留 |
| 树 Morton、64 宽 Visibility IR、三 lowering、Indirect | 已实现、GPU 行为未验 | 三 lowering、双 submesh 的 Metal args 各 70/70；只写 VisibleIndex，无旧 VS mask 寻址 |
| 可见格候选、CPU 地形格盒遮挡、GPU HZB 格盒 / 实例 | 部分实现 | RenderGraph 当前 depth 的 UV 原点和真实遮挡 `True/False/True` 已验，120° 转向无成片误剔 |
| 双视点 LOD fade、屏占比迟滞、传送硬切 | 部分实现 | Bake 阈值、FOV 单位、全 LOD bounds 已修并重烘；状态断言、CPU/GPU 双桶和同树冠三张画面已验；截图异步限制见 T4 |
| 每相机 / 每 CSM 级联独立树阴影索引 | 未实现 | 1/2/3/4 级联 atlas 与最终地面接影已验；128 m 边界定点验收见 T5，原生 caster 并存 / 镜头外 GPU 样本未单独隔离 |
| VT 缺页回退、天空 SH、Bound 深度 | 已修、验收不全 | 三问题独立验收；VT 主光级联与软阴影变体额外修复见 T6 |
| 固定顺序 `16k,16k+16)`、顺序前缀、旧全图 buffer | 被较新 Upload 方案替代 | 删除旧路径，不恢复 |
| 内部 BVH、草 mesh LOD、可变格、跨块双归属、点 / 聚光灯阴影 | 明确排除 | 不计欠账 |

### 性能与驻留

`PlayerCamera` 固定 (406.5,16.4,229.5)、Y=-50.629°，Game 1569×1874，每次连续 300 帧；单位 ms，表中为 P95。初始基线 CPU Total 17.884、CPU Main 1.931、GPU 44.522；110% 总帧 / GPU 门为 **19.672 / 48.975**。基线 Draw Profiler 计数全零与 Game Stats 不符，判无效；后续用 `UnityStats.drawCalls`。图形驱动分配估计不是 Metal VRAM。

| 采样 | CPU Total | CPU Main | GPU | Draw | Editor RSS MiB | 图形驱动分配 MiB | 驻留地块 / 页 |
|---|---:|---:|---:|---:|---:|---:|---|
| 最初全功能、原相机 | 17.768 | 3.496 | 21.387 | 157 | 2432 | 829 | 1 / 28 |
| 长时间 Editor 会话后、原相机 | 21.060 | 3.410 | 27.613 | 175 | 5716 | 1136 | 1 / 28 |
| 离开原 Terrain（X=800） | 20.793 | 2.330 | 25.515 | 43 | 5721 | 1146 | 1 / 0 |

后两次 CPU Total 超门，RSS 未随页卸载下降，不能宣称性能 / 内存总门通过。页持有的 `NativeArray` / `ComputeBuffer` 有释放路径，进程 RSS 还包括 Editor 缓存与分配器；需要同一清洁会话的内存快照证明资源回收。`PageEvictions` 原未计距离卸载，已补计；上表采样是修复前口径。

主光阴影和颜色 Foliage pass 原来在同一相机、同一帧各调用一次 `FoliageResidency.UpdateView`，重复计算地块距离、排序草页并把同一命中计两次。本轮按相机 / 帧 / 视点跳过重复调用；Runtime / Editor Managed DLL 再编译均 exit 0、0 diagnostics。新代码尚未重采 300 帧 P95，也不能仅凭这项优化把 T7 性能门改为通过。

驻留审计又发现原预算以各 Terrain 的 `grassIndex` 作全局草种键：不同 prefab 只要序号相同就争同一组 8 页，相同 prefab 序号不同却能越过预算。改为 prefab 的 Unity `EntityId`，与页加载申请使用同一键。更新选页改为先驱逐所有未入选页，再申请新页；取消的异步加载立即归还租约，旧回调只做代次检查与资源释放。此前顺序会使新页暂时申请失败，镜头转向时可能表现为细节闪现。该根因修正已通过托管编译，但 Mac 锁屏期间未完成 Editor Play 复验。

曾在 Play 内短暂克隆两个未独立 Bake 的 Terrain，只检查 3 对象时驻留 2 的预算计数。克隆资产仍指向原 Terrain，**不构成三地块画面验收**。副本未保存、已退出 Play；后续不再新增 Terrain。原场景仍只有一个 `Landscape`。

驻留负路径复核发现：草组件以前在关闭 Terrain 原生草、分配 NativeArray 后才调用各草种 `Init`，prototype 无效或后续分配失败可能令 `m_RuntimeReady=false` 却留下距离为 0 和资源；现在先校验所有 prototype，再在注册失败时释放已初始化页与 NativeArray、恢复原生草距离。草页在解码后撒点构建中途失败、或 GPU 上传失败时，统一清理 scratch、密度、buffer 和页租约，避免失败页持有半分配。视锥边缘的第 8 / 9 页原可能因可见标志每帧互换而反复驱逐；现已驻留页在最后一次可见后保留 12 帧可见优先级，仍不增加每草种 8 页预算。以上最新代码通过本机 Unity 6.6 Managed DLL 的 Runtime / Editor 独立编译，均 0 diagnostics；真实 Editor 页抖动和故障注入尚待解锁后验证。单 Terrain 移到 X=800 不能测试整地块释放，因为预算为 2，该 Terrain 仍驻留；须在 Play 中禁用 / 启用原有草树组件验证资源释放和重入，不再创建 Terrain。

树资产驻留时原先每个树种都调用 4096 次 `Terrain.SampleHeight`；`Scene_PBR` 的 15 个树种因此可能重复 15 次相同采样。现在同一 `TreeComponent` 首个资产加载时通过 `TerrainData.GetInterpolatedHeights` 批量采样一次，卸载时丢弃共享托管数组，各 `TreeSector` 继续复制到自己的 NativeArray。Unity 文档明确该 API 的写入已有数组重载不再分配托管内存；采样值加 Terrain 的 Y 位移，与世界空间的相机、树盒比较一致。当前原 Terrain 的 Y 为 0，画面效果不应改变。该改动的 Runtime Managed DLL 编译 exit 0、0 diagnostics；驻留重入耗时与非零 Y Terrain 的画面尚待 Editor 验证。

树的 LOD batch 原在 GPU / Native 资源分配中途失败时尚未加入 `m_Batches`，外层 `Release` 无法找到它；现由 batch 在初始化失败时清理已分配部分。阴影 batch 同样清理部分创建的 args，索引 buffer 扩容改为新 buffer 创建成功后再释放旧 buffer、更新容量。Runtime Managed DLL 编译 exit 0、0 diagnostics；这是失败路径的静态闭环，尚未通过真实 GPU 资源故障注入，不能据此宣称 T2/T5 父项通过。

### 画面证据

- [主光 atlas、阴影强度 0、阴影强度 1：当前 3 级联写入与地面响应。
- Bound 开、Bound 关：Play 相机转至 Y=20° 的同机位对照。异常笔直分界来自宿主 URP Render Scale 0.66 下 GameView depth-copy / Gizmo 尺寸不一致；宿主 `UniversalAsset.asset` 已保存 Render Scale 1。真实前景遮挡保留。
- 天空 Color、天空 Skybox：实例草树视觉 A/B，已恢复 Skybox / 强度 1；没有同材质 Forward 数值对照。
- VT Terrain 色面与 Bound 线框是独立问题。VT 包位于本包 Git 外；当前机位正常，缺页 / 越界六状态还未全部通过。

### 工程与交付边界

`FoliageLogicAsserts.Evaluate()` 在现有 Editor 显示 `FoliageLogicAsserts passed`。用于此测试的临时菜单采样器、原始采样 JSON 和场景备份已删除。修复后 Editor.log 未出现新的目标 `TreeVisibility` Metal 未初始化警告。Unity CLI 的 `status` 返回 `STATUS_NO_INSTANCES`（当前项目没有 CLI Pipeline 连接），因此不能用它代替现有 Editor 的交互验收。第三方 deprecated 警告和 `attempt to write a readonly database` 与本项区分记录。

宿主 `Scene_PBR.unity`、135 个生成 `.bytes` 与相邻 VT 包变更均不属于本包 Git；单独推送本包 `main` 无法携带它们。旧 Scene / MeshAsset 必须重新 Bake，无兼容读取路径。当前完整验收门尚未通过，不把 `main` 推送描述为完整交付。

补充迁移审计：工程现有 `Scene_PBR`、`Scene_NPR`、`Scene_VT` 各有且仅有一个 Terrain。`Scene_NPR` 原有草组件序列化 16 个 `densityMap`，没有新资产键；恢复现有 Editor 后对其原 `Landscape` 执行 `BuildTerrainGrass` 并保存。场景文本由约旧密度内嵌变为 `densityMap: 0`、`assetKey: 1`；生成目录包含 `grass_0_base`、16 个细节页与 `index`，共 18 个 `.bytes`。Play 后前景草可见，退出 Play 后回到 Edit；Console 的两个错误均为重复的 `attempt to write a readonly database`，没有新的 foliage asset 缺失或 C# 编译错误。`Scene_VT` 没有 foliage 组件，不需草树 Bake。

最新一次 Editor 刷新导入了共用 `Foliage.hlsl` 及三个草树 shader，Play 草树仍可见；此后 Editor 对测试探针刷新时发生宿主级 `NotSupportedException: Could not register to wait for file descriptor 1080`，Burst gRPC 和 Visual Studio integration socket 也报同源错误。只读 `lsof` 显示该 Unity 进程约 1,244 个打开描述符，其中约 812 个指向 `Library/ShaderCache.db`；不能把这次 Burst 失败归因于 foliage C# 或 Metal compute。解锁后在同一个 Editor 点击 Play，Console 明确提示 `All compiler errors have to be fixed before you can enter playmode!`，实际未进入 Play。临时探针及 `.meta` 已删，独立 Roslyn 编译它为 0 diagnostics。当前正在请求只重启同一项目的单个 Editor 以释放描述符；在清洁会话重新通过之前，不能把此轮 Play、shader 和 P95 写成总门通过。
