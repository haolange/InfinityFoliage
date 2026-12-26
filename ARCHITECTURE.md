# Infinity Foliage 架构

本文件描述 `com.infinity.render-foliage` 的现行结构。用法见 [README.md](README.md)，修改约束见 [AGENTS.md](AGENTS.md)，按日期保留的验收记录见 [Docs/DELIVERY.md](Docs/DELIVERY.md)。

规格以本仓库源码为准。引擎类型、着色器路径和已经编译进资源的符号，按它们在源码中的名字书写。

## 1. 范围

本包在 Universal Render Pipeline 中接管 Terrain 的草与树绘制。草与树是两套组件、两套空间数据和两套绘制路径。场景可以只挂 `TreeComponent`。

宿主版本写在 `package.json`：Unity `6000.6`，Universal Render Pipeline 与 Core `17.6.0`，Burst `2.0.0`，Collections `6.6.0`，Mathematics `1.3.3`。

程序集：

| 程序集 | 位置 |
|---|---|
| `Infinity.Rendering.Foliage.Runtime` | `Runtime/`，允许 unsafe |
| `Infinity.Rendering.Foliage.Editor` | `Editor/` |
| `Infinity.Rendering.Foliage.Shader` | `Shader/` |

命名空间为 `Landscape.FoliagePipeline`，编辑器代码为 `Landscape.FoliagePipeline.Editor`。

运行数据只有两类流式资产：每种草一份基础密度层和 `4×4` 细节页，每种树一份候选流。场景组件保存资产键、组件盒、草的空间格和网格引用。GPU 资源使用 `ComputeBuffer`。

`FoliageRenderer.Create` 会执行 `FoliageLogicAsserts.Evaluate()`。断言位于 Runtime 程序集。

## 2. 目录

```text
Runtime/Component/          GrassComponent、TreeComponent、FoliageComponent、WindComponent
Runtime/Renderer/           FoliageRenderer 与颜色、深度、主光 Pass
Runtime/Source/Foliage/     驻留、资产编解码、空间格、草页、TreeField 与两个可见性后端
Runtime/Source/Mesh/        MeshAsset、FoliageMesh、剔除与撒点 Job
Runtime/Source/Utility/     几何、FoliageLogic、风参数
Runtime/Resources/          TreeVisibility.compute
Editor/                     烘焙菜单、资产事务、Inspector
Shader/Foliage/             Landscape/Grass、TreeLeave、TreeBrak 与 Include
Docs/                       验收记录与证据
```

`Shader/DummyFoliageShaders.cs` 是空类型，只为让着色器程序集被编辑器索引。

## 3. 术语

| 术语 | 含义 |
|---|---|
| 组件盒 | `FoliageComponent.boundSector.bound`，覆盖该 Terrain 植被范围的包围盒 |
| 空间格 | `BoundSection`。边数 `N = numSection`，下标 `CellIndex(x, y) = x * N + y` |
| 草页 | 一种草的一块密度。基础层页坐标为 `-1,-1`；细节页坐标为 `0..3 × 0..3` |
| 细节层序号 | `grassIndex`，当前 Terrain 上 `detailPrototypes` 的下标，用于取样和文件名 |
| 候选 | 一棵树实例。一个 Terrain 的全部树种按「树种 → 格 → Morton」排成一个数组 |
| 块 | `TreeChunk`，同一树种内连续的 64 个候选及其包围盒。平铺一层，可以跨格 |
| View | 相机的一组可见结果。0 是颜色相机，`1 + c` 是级联 `c` |
| 淡化桶 | `LodBucket` 的 Stable 与 Fade |
| 段 | View、树种、LOD、淡化桶的一个组合，对应 Arena 中的一段连续区间 |
| Arena | 一台相机全部段的可见索引，绑定为 `_TreeIndexBuffer` |
| 绘制批次 | `TreeLodBatch`，键为网格、LOD、淡化桶、子网格 |
| 渲染标识 | `FoliageCameraData.renderId`。同一次相机渲染内的颜色、深度和阴影复用它 |

草组件的 `BoundSector` 带有完整空间格。树组件的 `BoundSector` 只保存组件盒，格与块的包围盒在加载时由候选生成。

## 4. 渲染相位

`FoliageRenderer` 是 `ScriptableRendererFeature`。`treePreZ` 为真时入队深度 Pass，事件为 `AfterRenderingPrePasses`。颜色 Pass 始终入队，事件为 `AfterRenderingOpaques`，并声明需要深度。主光 Pass 始终入队，事件为 `AfterRenderingShadows`。非 Play 时不录制这些 Pass。

每次相机渲染有一份 `FoliageCameraData`。`renderId` 在该上下文首次使用时分配，`prepared` 表示这份颜色结果已经完成剔除和打包。

准备由本次渲染最先执行的 Pass 完成，并且在绑定 RenderTarget 之前结束：

1. 写入本帧设置，`FoliageResidency.UpdateView` 按视点更新 Terrain 与草页驻留。
2. 用组件盒做视锥粗剔，得到各颜色 Pass 共用的可见组件列表。
3. 各组件 `Cull`，随后一次 `JobHandle.CompleteAll`，再 `Pack`，然后把 `prepared` 置真。

之后每个 Pass 只 `Draw`。关闭 `drawGrass` 或 `drawTrees` 时，对应组件不参与准备。草在组件盒之外仍然执行 `Cull` 与 `Pack`；树只在组件盒可见，或本次存在主光级联时执行。

主光 Pass 的事件早于深度和颜色 Pass。它录制时把各级联的平面、球和光方向写入 `FoliageCameraData`，执行时先完成准备，因此颜色与全部级联在同一次 `Cull` 和 `Pack` 里得到结果。随后它绑定阴影图，逐级联只对通过组件盒测试的投射组件调用 `Draw(Shadow)`。树使用该级联自己的段，草使用该级联自己的 run 列表。

主光 Pass 在没有草或树投射体、URP 未启用主光阴影、阴影距离不大于 0、级联数超出 1 到 4，或需要向已有阴影图追加绘制但该纹理无效时直接返回。此时 `treePreZ` 开启由深度 Pass 准备，关闭由颜色 Pass 准备。`treePreZ` 默认开启。

草页的 scatter 使用页私有 `JobHandle`。打包时只在该 Job 已完成的情况下取结果。未完成的新页保留上一份缓冲，第一次尚未就绪的页不绘制。这个 Job 不进入 Pass 共享的 `taskHandles`。

## 5. 设置

全局默认在 `FoliageRenderer.settings`（`FoliageRenderSettings`）。组件只覆盖本 Terrain 上列出的项。

| 字段 | 默认 | 覆盖 |
|---|---|---|
| `drawGrass` | 开 | 仅全局。关闭后草的颜色与投影都不画 |
| `drawTrees` | 开 | 仅全局 |
| `treePreZ` | 开 | 仅全局 |
| `castTreeMainShadows` | 开 | `TreeComponent.overrideMainShadows` / `castMainShadowsOverride` |
| `castGrassMainShadows` | 关 | `GrassComponent.overrideMainShadows` / `castMainShadowsOverride` |
| `grassShadowCascades` | 2，范围 1–4 | 仅全局。草只投影到最近的这几级 |
| `grassDistanceScale` | 1 | 仅全局，乘进入 Play 时保存的 Terrain 草距离 |
| `treeDistanceScale` | 1 | 仅全局，乘进入 Play 时保存的 Terrain 树距离 |
| `treeBackend` | `Auto` | 树组件 `overrideBackend` / `backendOverride` |
| `treeOcclusion` | `TerrainAndHzb` | 树组件 `overrideOcclusion` / `occlusionOverride` |
| `treeLodFade` | 开 | 树组件 |
| `treeLodFadeMode` | `Temporal` | 树组件 |
| `treeFadeWidth` | 0.2，范围 0.01–0.99 | 树组件 |
| `treeLodHysteresis` | 0.08，范围 0–0.5 | 树组件 |
| `residentTerrainBudget` | 2，最小 1 | 仅全局 |
| `grassMemoryBudget` | 256 MiB，最小 0 | 仅全局 |
| `pageVisibilityHoldFrames` | 12，最小 0 | 仅全局 |

`TreeComponent.fadeDuration` 默认 0.5，范围 0.05–2，只驱动时间窗淡化。草密度来自 `Terrain.detailObjectDensity`，`GrassComponent.SetDensityScale` 写回该值。主光阴影距离、级联数量和分割由 URP 资产决定。

`TreeVisibilityBackend` 为 `Auto`、`CPU`、`GPU`。请求为 `Auto` 或 `GPU` 时尝试初始化 GPU，两条请求使用同一段初始化代码。初始化失败时实际后端为 CPU；请求为 `GPU` 且警告文本发生变化时记录一次。

`TreeOcclusionMode` 用位保存：`None = 0`，`Terrain = 1`，`Hzb = 2`，`TerrainAndHzb = 3`。Inspector 上的 Terrain Occlusion 与 GPU HZB 只映射这两位。

实际后端变化时释放该 Terrain 的全部树视图。淡化开关或淡化模式变化时，在当帧重置 LOD，并作废该相机的层次 Z 缓冲。工作缓冲在对应后端第一次使用时分配，随 Terrain 驻留保留；切换后端、卸载和停用时整组释放。GPU 初始化失败时释放已经分配的部分。

## 6. 草

### 6.1 组件

`GrassComponent` 菜单名为 `HG/Foliage/Grass Component`。`numSection` 序列化默认值是 16。`BuildTerrainGrass` 会把它写成 `(heightmapResolution - 1) / 32`。`heightmapResolution - 1` 能被 32 整除时，每格恰好覆盖 32 个高度图采样。格的世界尺寸是 `TerrainData.size / numSection`，与高度图分辨率无关。`UpdateTerrainGrass` 与 `OnSave` 每次都从高度图重建格盒，取该格范围内含边界的全部采样，并计入 Terrain 的 Y 位置。着色器用 `_TerrainHeightTransform` 把 Terrain 本地坐标映射到采样点中心。

进入 Play 且注册成功时，组件记下 `detailObjectDistance`，再把 Terrain 的该距离设为 0，从而停用引擎内置草。注销或注册失败时写回原距离。运行距离优先取组件覆盖值，否则取记下的距离乘 `grassDistanceScale`。

### 6.2 烘焙密度

`UpdateTerrainGrass` 按 `FoliageAssetCodec.PageAxis`（4）切分 `detailResolution`。`GetDetailLayer` 的返回数组以 `[y, x]` 读取，再映射回全局细节坐标。密度大于 255，或分辨率不能被 `numSection` 整除时，烘焙失败。

基础层密度由 `FoliageAssetCodec.BaseDensity` 决定：

```text
base = (density + (hash(x, y, grassIndex) & 7)) / 8
detail = density - base
```

细节页保存剩余密度。格上的 `count` 按原始密度累加，资产提交成功后才写回场景。基础层与全部细节页相加后等于原始密度。

### 6.3 驻留

`FoliageResidency` 先按视点选择最多 `residentTerrainBudget` 个 Terrain。已驻留 Terrain 在排序距离上乘 0.81。选中的 Terrain 调用 `SetResident`，基础层随 Terrain 加载，始终保留。

`grassMemoryBudget` 是全部草实例缓冲的预算，跨 Terrain 和草种共用。先扣除驻留 Terrain 的基础层，余量按顺序分给细节页，遇到第一个放不下的页就停止。顺序依次为当前可见、距离、是否已经驻留、上次使用帧；已驻留页的排序距离乘 0.81，离开视锥后在 `pageVisibilityHoldFrames` 内仍按可见处理。页的字节数由场景里每格的 `count` 和当前密度估算，不需要先加载资产。预算为 0 时只有基础层。

加载是异步的。页被取消或 Terrain 退出驻留时增加代次，过期回调只卸载自己的资产。撒点完成的页每帧最多上传 4 MiB，且至少放行一页。`FoliageResidency.GrassBytes` 给出当前实际占用。

运行中 `detailObjectDensity` 或材质 `_ScaleDensity` 变化时只重建已驻留页的 scatter，不改烘焙文件。撒点期间密度又变时，先换入已完成的结果，再按新密度重撒。

### 6.4 撒点与绘制

每页有自己的 Job 链：`GrassPageCountJob` 按格计数，`GrassPageOffsetJob` 求前缀，`GrassPageScatterJob` 撒点。`GrassPageLayout` 给出该页覆盖的纹素和格，三个 Job 与绘制只遍历这些格。

`GrassElement` 为 8 字节，页内 XZ 各 16 位、绕 Y 旋转 16 位、尺寸 15 位、消退层标记 1 位。`Foliage.hlsl` 的 `LoadGrassInstance` 用每次绘制的 `_GrassPageTransform` 与 `_GrassSizeRange` 还原矩阵。位置编码向下取整，页变换的原点内移半个量化步长，解码取区间中心。512 米基础层每轴误差至多约 4 毫米。高度由顶点着色器采样 `_TerrainHeightmap` 得到。每页一份 `ComputeBuffer`，绑定 `_GrassElementBuffer`。

密度缩放使用 `FoliageLogic.ScaleGrassCount`。基础层与细节页使用不同的 layer 参与哈希，避免两条层选出同一批实例。

页内先排全部格的常驻层，再排全部格的消退层，常驻层占比为材质的 `_ScaleDensity`。着色器的 `PerVertexFade` 让全部实例在 `_AlphaFadeness` 的 `x` 到 `x + y` 之间缩小到零，消退层另在 `z` 到 `z + w` 之间提前缩小到零。`SectionCullingJob` 的视锥测试把格盒按草叶伸出的范围外扩，并输出每格到视点的最近距离，`GrassCellLayers` 据此决定该格提交两层、只提交常驻层或整格跳过。被跳过的实例在着色器中都已是零面积。

可见 run 在 `Pack` 时由 `FoliageLogic.MergeVisibleRuns` 生成一次。颜色相机一份列表，由深度和颜色 Pass 共用；每个投影级联各一份。实例区间首尾相接的可见格合成一段，可以跨行；计数为 0 的格不打断 run，被剔除且有实例的格打断 run。绘制调用 `DrawMeshInstancedProcedural`，网格和材质取 `meshes[0]`、`materials[0]`，`_InstanceOffset` 为该 run 的起点。

草只在颜色相机可见的格内投影。格盒按草高和光照角扩出影子范围，横向最多扩一格。`CascadeOwnsBox` 用级联球决定归属：影子碰到该级联的球，并且没有整个落在更近一级的球内，才画进该级联。

Pass 名为 `ForwardLit-Instance`、`FoliageDepth`、`FoliageShadow`。

## 7. 树

### 7.1 组件与烘焙

`TreeComponent` 菜单名为 `HG/Foliage/Tree Component`。`numSection` 默认 16，与草的菜单计算结果互不影响。进入 Play 时记下 `treeDistance` 并把它设为 0，注销时恢复。

`BuildTerrainTree` 按 `treePrototypes` 建立 `TreeSector`，并从 prefab 的 `LODGroup` 读取网格与屏幕过渡。`meshes[i]` 与 `lodInfos[i]` 一一对应；多个 LOD 引用同一网格时仍各占一槽。材质用去重后的列表。LOD0 的 `screenSize` 为 1，其后各档取上一档的 `screenRelativeTransitionHeight`。

`UpdateTerrainTree` 收集 `treeInstances`，由 `TreeSector.SortTransforms` 按 `CellFromLocal` 与 Morton 排序，把每个非空格的数量和排好序的实例写入资产。场景只保留树种描述和资产键，`transforms` 标记为 `NonSerialized`。

### 7.2 候选与可见性

每个驻留的 Terrain 有一份 `TreeField`，由 `TreeComponent` 持有。它拥有全部树种的候选、每相机视图和 GPU 资源；`TreeSector` 只提供网格、材质和 LOD。

全部树种资产返回后，`TreeFieldData` 直接读取资产内存，用 Burst Job 生成 48 字节的 `TreeElement` 三行矩阵、块盒和格盒。Job 完成的那一帧上传候选、卸载资产并参与绘制。实例包围盒在剔除时由矩阵推出。单个 Terrain 最多 65,535 个块，约 419 万棵，并且实例缓冲不能超过 `SystemInfo.maxGraphicsBufferSize`。上限在加载时逐树种检查，超出的树种报错并跳过。

两个后端执行相同阶段并输出相同布局：

```text
格：视锥、距离、地形遮挡
块：视锥、距离、级联平面 → 活跃块列表
实例：视锥、距离、HZB、级联平面、LOD → 每实例 4 字节状态
淡化：按树种归约并推进时间窗
计数：每段每块的数量 → 一次前缀和 → 按候选顺序写入 Arena
```

实例状态保存 hold、now、stable、各 View 的可见位和距离权重。LOD 只对颜色可见候选与级联投射候选的并集计算。实例离开全部 View 时清除 LOD 历史，再次出现时直接取当前档。一个块失去最后一个 View 后再处理一帧，用来清零状态和计数，之后不再参与；重置或 View 数增加时激活全部块。

Arena entry 是 `实例 23 bit | 淡化侧 1 bit | 权重 8 bit`，Stable 的权重为 0。顶点着色器用本次绘制固定的 `_TreeSegment` 从 `_TreeOffsetBuffer` 读取段起点，再加 `SV_InstanceID` 取得 entry。

CPU 后端是一串 Burst Job，上传偏移与 Arena，以已知数量提交 `DrawMeshInstancedProcedural`，不创建 indirect 参数。

GPU 后端是 `TreeVisibility.compute`，核为 `PrepareView`、`CullCells`、`CullChunks`、`CullInstances`、`AdvanceFade`、`EmitCounts`、`ScanBlocks`、`AddOffsets`、`Compact`、`WriteArgs`。逐实例的核以活跃块数间接派发。一台相机在一个 Terrain 上的 Dispatch 数固定，与树种、LOD 和级联数无关；前缀和的层数随计数长度变化。提交使用 `DrawMeshInstancedIndirect`，正常帧不读回数量。

### 7.3 遮挡

地形遮挡在两种后端使用同一测试：从视点向格盒四角和中心各取一条线，沿途地形都高过盒顶时才算遮挡。视点位于格内时不做遮挡。高度数据在创建 `TreeField` 时采样一次。

层次 Z 缓冲只在 GPU 后端且遮挡模式含 `Hzb` 时生效。颜色 Pass 末尾用当前相机深度构建 64×32 缓冲。投影用裁剪空间 W 比较眼空间距离，按深度纹理的 `TextureUVOrigin` 寻址，仅在 `TopLeft` 时翻转相机投影的 Y 行。帧号差为 1 且视点连续时才使用。正交投影、多重采样深度或缺少深度时不构建。关闭该选项或视点不连续时作废本视图的有效状态。缺少层次 Z 缓冲时保留其余 GPU 可见性结果。

### 7.4 LOD 淡化

屏幕半径按当前相机的投影计算。透视相机使用视野角，正交相机使用正交尺寸。颜色和阴影共用这个口径。`treeLodHysteresis` 只作用于时间窗的稳定档选择。

时间窗按渲染相机保存 hold 与 now 两个视点，按树种保存一份 `alpha`。连续移动从已经提交的 stable 档向目标追赶，每个时间窗最多跨越相邻一档。`FoliageLogic.ViewDiscontinuous` 在单帧位移大于 `clamp(绘制距离 × 0.25, 1, 8)`，或投影矩阵分量差超过 0.1 时判定为不连续，当前过渡硬切。

距离模式只看当前视点，不保留历史，视点跳变后立即给出该位置的权重。硬切换点附近由 `treeFadeWidth` 形成过渡带。`DistanceFadeSnap` 为 0.02。

两种模式在 `treeLodFade` 关闭时只画 stable。只有相邻 LOD，且该网格的实例 Forward Pass 存在时才淡化。过渡中的实例在两个 LOD 的 Fade 段各写一个 entry，淡化侧相反、权重相同，因此淡出与淡入合用一次绘制。权重量化为 1 到 255，不进入矩阵或包围盒。

阴影共用所属渲染相机的 LOD 历史、滞回、过渡档和权重，级联不另行推进。画外但仍被级联平面接受的树保留投影。

颜色绘制次数按树种、LOD、桶和子网格相乘。一个 Pass 先提交全部 Stable，再提交全部 Fade，淡化关键字只切换一次。

### 7.5 主光级联体

没有场景里其他投射体时，主光 Pass 自建阴影图，并把它交给 URP 作为主阴影纹理。已有阴影图时，本包向该纹理追加绘制。级联球使用相机视口四角经 `ViewportToWorldPoint` 得到的世界坐标，近远距离沿相机前方。

## 8. 着色器

| 资源名 | 文件 | 子着色器 RenderType | AlphaToMask |
|---|---|---|---|
| `Landscape/Grass` | `Shader/Foliage/Grass.shader` | `Opaque` | 子着色器开启；`FoliageShadow` 与 `ShadowCaster` 关闭 |
| `Landscape/TreeLeave` | `Shader/Foliage/TreeLeave.shader` | `TransparentCutout` | 同上 |
| `Landscape/TreeBrak` | `Shader/Foliage/TreeBrak.shader` | `Opaque` | 保持关闭 |

深度 Pass `FoliageDepth` 使用 `ColorMask 0`、`ZTest LEqual`、`ZWrite On`。草的全部绘制进入深度 Pass。`TreeLeave` 因 RenderType 为 `TransparentCutout`，全部子网格进入深度 Pass。`TreeBrak` 的稳定桶不进入，淡化桶进入。

草、树叶的普通 Forward、实例 Forward、深度和阴影，以及树干的对应剪裁路径，使用：

```text
clip(alpha > 0.0 ? alpha - _AlphaThreshold : -1.0)
```

完全透明的纹素被拒绝。阈值比较只作用于正的 alpha。颜色与深度在开启 AlphaToMask 时输出 albedo alpha。阴影 Pass 关闭 AlphaToMask。

`TreeLeave` 与 `TreeBrak` 的实例 Forward、`FoliageDepth`、`FoliageShadow` 声明 `FOLIAGE_LOD_FADE`，只在 Fade 桶绘制期间打开。权重由顶点着色器从 Arena entry 解出，抖动剪裁只存在于这个变体，`TreeBrak` 的 Stable 变体不含 `discard`。草着色器不声明它。

实例草和实例树的天空球谐由 `Foliage.hlsl` 的 `SampleFoliageSH` 计算，系数来自 `RenderSettings.ambientProbe`，只在颜色 Pass 绑定。普通 Forward 使用 URP 的 `SampleSH`。非均匀缩放的法线由 `TransformFoliageNormal` 计算。

`Landscape/Grass` 的非实例 `ForwardLit` 与 `ShadowCaster` 带有程序化实例入口 `SetupNatureRenderer`，缓冲名为 `_NatureRendererBuffer`，子着色器标签含 `NatureRendererInstancing`。本包运行时绘制使用 `ForwardLit-Instance` 与 `_GrassElementBuffer`。两套入口编译在同一份着色器资源中。

草的距离淡出和风动画在 `ViewFade.hlsl`、`Wind.hlsl`。当前 `TreeLeave` 与 `TreeBrak` 不包含风函数。

## 9. 资产事务

编辑器把流式文件写到 `Assets/Generated/Foliage/Resources/{assetKey}/`。`assetKey` 由已保存场景的 GUID 与 Terrain 对象标识组成。场景未保存时不能生成键。

`FoliageAssetCodec` 的文件头写资产类型标识和结构参数：草为 `PageAxis` 与 `BaseDivisor`，树为单条记录的字节数。资产没有版本号，结构变化后重新 Bake。草的载荷经 Deflate 压缩并带校验；树的载荷不压缩，运行时按长度和格计数检查后直接读取资产内存。文件名：

```text
grass_{grassIndex}_base.bytes
grass_{grassIndex}_page_{pageX}_{pageY}.bytes
tree_{treeIndex}.bytes
```

运行时用去掉扩展名的 Resources 路径加载。类型、结构参数或 Terrain 不匹配时拒绝该资产，并提示重新 Bake。目录本身就是资产清单，不另存索引文件。

`FoliageAssetWriter.CommitBatch` 先把新内容写入临时文件，再用替换进入目标路径，成功后刷新导入并删除本类别中不再引用的旧文件。失败时按事务回滚。草的格计数在提交成功之后写入场景内存。树的候选编码在写盘前完成。

这些生成文件属于宿主工程，不在本包仓库内。

`MeshAsset` 是可复用的网格描述，菜单 `Landscape/MeshAsset`。`BuildMeshAsset` 在有 `LODGroup` 时按 LOD 取渲染器网格，否则在同时存在 `MeshFilter` 与 `MeshRenderer` 时建立单档。

## 10. 风

风是本包内的独立子系统，源文件为 `WindComponent`、`WindSettings`、`Wind.hlsl` 以及对应编辑器脚本。它通过全局着色器参数 `g_WindDirection`、`g_Wind`、`g_Turbulence`、`g_GustNoise`、`g_SmoothTime`、`g_PerlinNoise` 驱动草。可选的 `WindZone` 只作为这些参数的来源。

`WindSettings` 保留 `GustDirection`、`GustStrength`、`GustSpeed`、`ShiverStrength` 到现行字段的序列化别名。该子系统使用两空格缩进，与草树运行时的版式分开维护。

## 11. 诊断

组件的 `showBounds` 在选中时绘制带深度测试的线框。

草的格线表示 CPU 视锥和距离结果。页线表示该页处于基础层驻留还是细节页驻留。树的 CPU 实例线在 CPU 打包之后，按调试相机保存的 LOD 上色；未指定 `debugCamera` 时使用 Main Camera。GPU 实时实例线保持灰色。

`Capture Visibility Snapshot` 只在编辑器 Play 中、对指定相机和当前帧读回 GPU 的格标记、实例状态、段偏移和 Arena。快照记录请求的后端与实际后端。`Clear Visibility Snapshot` 回到实时线框。

## 12. 释放

停用组件时注销驻留、释放 Native 集合和 GPU 缓冲，并恢复 Terrain 内置绘制距离。`TreeField` 等待进行中的 Job 结束后再释放候选、视图和计算缓冲。Renderer 释放时释放层次 Z 缓冲和各树组件持有的视图。

草页退出驻留时，仍被 scatter 读取的内存在该 Job 之后释放，不等待它完成。草页换入时分配失败，则释放该页并记录一次，其余植被不受影响。
