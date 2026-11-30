# Changelog

格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## [未发布]

### Added

- **`ComputeShaderBridge`**（`Runtime/Unity/ComputeShaderBridge.cs`，命名空间 `FlowKit.Unity`）：一个 compute kernel 的 GPU 管道封装。负责结构化缓冲区的注册 / 按需扩容 / 释放 / 绑定、标量与向量参数设置、按元素数派发（线程组大小从 kernel 的 `[numthreads]` 读，C# 侧不手算）、同步读回。`Bind` 在 shader 为空、平台不支持 compute、kernel 名找不到时抛 `FlowException`，经 `RunError` 显示在 Inspector 红框，不会静默跳过。`SetData` / `Read` 校验泛型元素的字节数与注册 stride 一致。
- **`ComputeShaderBridge.ReleaseBuffers()`**：立刻释放所有缓冲区的显存，保留注册表与容量记录，下次 `EnsureCapacity` 按需重建。同步读回拿到数据后就不必让缓冲区一直挂到 `Teardown`。
- **局部重算**：`Pipeline.RunFrom(StepBase)` / `Pipeline.CollectFrom(StepBase)`、`PipelineHost.RunFrom(StepBase)`、`Graph.Dependents`（产出者 → 消费者的反向边）。只重算指定步骤及其下游闭包，上游沿用上一次运行留在槽表里的值。前置条件是上游槽已有值，没跑过就调用会抛 `FlowException` 并指出缺哪个槽，而不是让下游读到空值。`Pipeline.LastRunWasPartial` 标记这是局部重算，报告里显示「已完成（局部重算）」。
- **编辑器改参数自动重算**：开关在步骤上，不在宿主上。`StepBase.livePreview`（默认关）表示改这个步骤的参数后立即重算它和它的下游；`StepBase.rebuildOnPreview`（默认关）表示重算前先整条重建，给「`Setup` 里按参数建了资源、只跑 `Run` 改不到」的步骤用。`PipelineHostInspector` 逐步骤做 `BeginChangeCheck` 定位脏步骤，静默 0.3 秒后执行，拖动滑条不会每帧都跑。结构变化、尚未跑过、局部失败都退回 `Build()` + `RunAll()`。
- `PipelineHost.OnDisable` 在编辑器下释放 `Pipeline`（运行期仍由 `OnDestroy` 负责），避免禁用组件或脚本重编译时 GPU 缓冲区挂到域重载。
- 开发规范新增 5.6 节「GPU 管道交给 `ComputeShaderBridge`」、5.7 节「编辑器调参：只重算受影响的步骤」；1.1 节第 2 条补上 `RunFrom` 这个受控例外的说明。

### Fixed

- **`ComputeShaderBridge` 只扩被写入的那个缓冲区。** 第一版用 `SetData` 时只给该缓冲区扩容，输入扩到实际顶点数、输出仍停在预分配容量，读回时抛「count 必须在 0..N 之间」。现在提供 `EnsureCapacityAll(n)`，派发前把输入输出一起备足；`Read` 容量不足的报错改为直接说明「先用 EnsureCapacityAll」。
- **运行期异常不再表现成"只跑了前几步"。** 之前某步 `Run` 抛异常时 `_cursor` 不动、`_running` 仍为 `true`，Inspector 一直显示"进行中"，看起来像步骤没执行；异常还会顺着 `OnInspectorGUI` 每次重绘重复刷屏。现在 `Pipeline` 记下 `RunError`、复位 `_running`、游标停在出错阶段；`PipelineHost.RunAll` / `RunAcrossFrames` 捕获后打一条 `LogError` 并置 `PipelineHost.RunError`，Inspector 顶部直接画红框，下一轮可直接 `BeginRun`，无需先 `AbortRun`。

### Changed（文档）

- `Docs/` 收口为单份 `开发规范.md`：旧的 `架构说明.md`、`步骤开发规范.md`、`Unity开发范式.md` 合并删除，内容按 `Runtime/` 的实际行为重写（已覆盖 0.4.0 的 `ConsumeOptional` / `FlowAsset`）。
- `README.md` 里指向旧文档的两处链接改到 `Docs/开发规范.md`。
- 同步更新分帧边界（第 5 节）、异常与中途放弃（第 9 节）、附录 A 行为速查中与运行失败相关的三条描述。
- 附录 C「本工程现状对照」改为实际形态：`Terrain/` 已按四目录范式归位（`Slots/`、`Steps/`、`Hosts/`，另有 `Shaders/`、`Editor/`），不再描述已过时的扁平四文件。

### 待办（PENDING）

- [ ] **文档维护**：`Docs/开发规范.md` 是唯一口径。框架行为一变（`Runtime/` 的类、生命周期时序、异常类型、分帧语义），**同一次改动里**同步更新对应章节——附录 A 的行为速查最容易漏。
- [ ] **发版同步**：`CHANGELOG.md` 的 Added / Changed / Fixed 写全，`package.json`、`README.md`「版本」、`开发规范.md` 开头的版本号三处一起跟进。
- [ ] **上游描述核对**：README 的「目录结构」与「自己验证」按实际仓库写；Unity 工程里的包副本没有 `tests/` 与 `FlowKit.csproj`，那边需要注明或补齐。

## [0.4.0] - 2026-11-28

加可选依赖和流程资产。

### Added

- `Optional<T>`（`Runtime/Core/Optional.cs`）：`HasValue` / `Value` / `GetOrDefault` / `TryGet`。`default` 即 `None`，所以 `Optional<int>` 的"没有"不会和 `0` 混淆。
- `StepBase.ConsumeOptional<T>(Slot<T>, Action<Optional<T>>)`：允许全图没有该槽的产出者，也允许某一轮没人写它。每轮注入一定调用一次 lambda（`None` 也调），不会残留上一轮的值。
- `StepBase.IsOptionalRead(SlotBase)`：这个槽是否是可选的（供报告与 Inspector 标注）。
- `FlowAsset`（`Runtime/Unity/FlowAsset.cs`）：`CreateAssetMenu` 为 `FlowKit/流程资产`，`[SerializeReference]` 存步骤清单，`CreateSteps()` 每次克隆一套新实例。
- `PipelineHost.asset`：填了就优先用资产里的步骤，忽略宿主上直接配的列表。
- 3 个用例：可选读无产出者、可选读不参与排序、可选读不残留。

### Changed

- `Graph.Build`：可选读的槽不要求产出者、不建依赖边、不参与 level 计算、不查自环。**代价是即使真有生产者，也不保证先后顺序**——需要顺序请用 `Consume`。
- `GetReport()` 把可选读标成 `读[Name?]`；Inspector 同步。

### 说明

`FlowAsset` **不解决** `[SerializeReference]` 在脚本重编译后丢值的问题，它解决的是"多场景共用同一份配置"。要彻底不依赖 managed reference，重写 `PipelineHost.ConfigureSteps` 用代码 `new` 步骤。

## [0.3.0] - 2026-11-28

加只读 Inspector 面板，并把阶段划分、依赖关系、耗时对外暴露。

### Added

- `Editor/PipelineHostInspector.cs`：`PipelineHost` 的自定义 Inspector。按阶段列出步骤、标当前阶段、显示每步毫秒耗时与「读[..] 写[..]」，附复制报告/打印到 Console 两个无副作用的按钮。跨帧跑时自动重绘。非 Play 模式只给提示，不按配置顺序误导人。
- `Editor/FlowKit.Editor.asmdef`：`includePlatforms: ["Editor"]`，引用 `FlowKit` + `FlowKit.Unity`，`autoReferenced: false`。
- `Pipeline.Stages`：`IReadOnlyList<IReadOnlyList<StepBase>>`，按执行顺序的阶段划分。`Setup` 后由一次构建缓存，Inspector 每帧读不分配。
- `StepBase.Reads` / `StepBase.Writes`：步骤声明读写的槽（`IReadOnlyList<SlotBase>`）。
- 第 18 个用例：`Stages` / `Reads` / `Writes` 对外可读。

### Changed

- `StepBase.LastMilliseconds` 从 `internal double` 字段改为 `public double { get; internal set; }`，外部可读、仍只有框架能写。

### 验证

- `Runtime/Core` + `Runtime/Unity` + `Editor` 三层在本机 `6000.6.5f1` 的 `UnityEngine.dll` / `UnityEditor.dll` 上一并编译，0 警告 0 错误。
- 面板本身尚未在编辑器里实际打开过（见 README 已知限制）。

## [0.2.1] - 2026-11-28

修一个会静默出错的漏洞：第二轮读到上一轮的值。

### Fixed

- 同一 `Pipeline` 跑第二轮时，如果某个生产者这一轮没 `Emit`，消费者注入时会读到**上一轮的旧值**，而且不报任何错。现在 `Pipeline` 会记录本轮实际写过哪些槽（`_writtenThisRun`），没写过的槽一律当作"没有值"：
  - `Consume` 注入时抛 `SlotValueMissingException`；
  - `Read` 抛 `FlowException`，`TryRead` 返回 `false`，`HasValue` 返回 `false`。
  - 每轮 `BeginRun` 清空该记录，跨帧分帧期间不清（同一轮内已跑完阶段的产物照常可读）。
- 新增第 17 个用例守住这条：第二轮生产者不写值 → 消费者报错。

### Changed

- `HasValue` 语义收紧为"**本轮**是否产出过"，不再是"有没有存过值"。

## [0.2.0] - 2026-11-28

定位收窄为 Unity 专用，并补上分帧与场景宿主。

### Added

- 分帧执行：`BeginRun` / `RunStages(n)` / `RunNextStage` / `AbortRun` / `IsRunning` / `IsRunComplete` / `Progress`。
- `Pipeline.StepStarted` / `StepFinished` / `RunCompleted` 三个钩子，给 Profiler 与外部逻辑挂接。
- `PipelineHost` 组件：`[SerializeReference]` 配步骤，三种跑法（`OnStart` / `AcrossFrames` / `Manual`），生命周期跟着 GameObject 走，装配失败自动禁用组件。
- 每步在 Profiler 里自动开采样段，名字取步骤名。
- `StepBase` 加 `[Serializable]`，让 `[SerializeReference]` 能在面板里持有步骤实例。

### Changed

- 目录拆成 `Runtime/Core`（内核，零引擎依赖）与 `Runtime/Unity`（引擎层），两个 asmdef。
- `dotnet` 只编译 `Runtime/Core`；Unity 层由 Unity 编译器负责。
- `Setup()` 会重置分帧游标；`Dispose()` 会清空钩子。
- 报告多一行状态：`已完成` / `进行中 x/N`。
- `package.json` 的 `unity` 最低版本从 `2021.3` 改为 `6000.0`（实际验证版本 `6000.6.5f1`）。

### Fixed

- `RunNextStage()` 在本轮跑完后再调用会自动开启新一轮；现在返回 false，要重跑必须显式 `BeginRun`。
- 步骤执行抛异常时，`LastMilliseconds` 与 `StepFinished` 仍会被更新（改用 `try/finally`）。
- 装配失败（`Setup()` 抛异常）后 `Dispose()` 不解绑步骤，导致这些实例永远加不进另一条 `Pipeline`；现在未 `Setup` 时也会解绑。`PipelineHost.Build()` 相应改成整段装配一个 `try`，失败即 `Dispose`。

## [0.1.0] - 2026-11-28

### Added

- `Slot<T>`：强类型数据槽，由产出者定义，不需要注册表。
- `StepBase`：三段生命周期 `Setup` / `Run` / `Teardown`，依赖在 `Declare` 里声明。
- `Pipeline`：可实例化的运行单元，`Add → SetContext → Setup → Run → Dispose`。
- 由声明推导的依赖图：拓扑排序、按层分阶段、注册顺序作为确定的排序依据。
- 三条建图期校验，全部在 `Setup` 阶段抛出：依赖成环、缺失产出、重复产出。
- 两条运行期校验：读取未写入的槽、写入未声明的槽。
- `Pipeline.GetReport()`：按阶段列出每个步骤的耗时、读的槽、写的槽。
- 零引擎依赖；Unity 侧用 `noEngineReferences` 的 asmdef 强制这一点。
- 11 个自测用例，`dotnet run` 即可验证。
