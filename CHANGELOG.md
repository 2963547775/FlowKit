# Changelog

格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## [0.10.0] - 2026-12-15

把 `ComputeShaderBridge` 从"立刻执行"扩展出**录制模式**与**共享缓冲挂载**，让编排之外的渲染管线内部计算（草地的剔除、烘焙）也能复用同一个桥，同时把 0.7.0 之后积压的文档账一次做平。

### Added

- **`ComputeShaderBridge.Begin(ComputeCommandBuffer)` / `End()` / `IsRecording`**：录制窗口。窗口内 `SetBuffer` / `SetInt` / `SetFloat` / `SetVector` / `SetVectorArray` / `Dispatch` 全部改为把命令录进 `ctx.cmd`，由 RenderGraph 统一提交；`SetData` / `Read` 不在窗口内使用（桥不检查，靠调用方保证）。`End()` 必须在 `SetRenderFunc` 末尾调用，漏调会让 `_cmd` 悬空到下一帧。
- **`ComputeShaderBridge.Attach(name, buffer, strideBytes)`**：挂载一块**外部拥有**的缓冲。`ReleaseBuffers` / `Dispose` 跳过它，`EnsureCapacity` 不替你扩容（不够直接抛）。用于"一块缓冲被多个 kernel 读写、一桥一 kernel"的场景，避免重复 new / 重复释放。
- **`ComputeShaderBridge.SetVectorArray(name, Vector4[])`**：传一组 `Vector4`；shader 侧写成定长数组，两边长度必须一致。立即与录制模式都支持。
- **`FlowKit.Unity` 依赖 `com.unity.render-pipelines.core`**：`FlowKit.Unity.asmdef` 增加 `Unity.RenderPipelines.Core.Runtime` 引用；`package.json` 声明 `"com.unity.render-pipelines.core": "17.6.0"`，`unity` 下限调到 `6000.6`。`Runtime/Core` 仍是零引擎依赖。
- **`Docs/开发规范.md` §5.6 增「录制模式与共享缓冲」**；附录 A 增「Inspector 与子类字段」；附录 C 补草地现状。

### Changed

- **`ComputeShaderBridge` 内部 `SetBuffer` 统一走 `SetBufferImpl`**：录制模式写命令缓冲，立即模式仍写 `ComputeShader`。
- **`Docs/开发规范.md` 同步 0.7+ 实际行为**：跨帧切点可落在步骤内的 `yield return null`（1.1 节第 3 条）；`ComputeShaderBridge` 不做异步读回的理由改为"桥的 `Read` 同步阻塞"（5.6）；编辑器驱动的驱动范围与装配失败恢复两处按代码修正（附录 A）；开头的版本号跟进到 0.10.0。
- `README.md`：版本 0.7.1 → 0.10.0；用例数 22 → 40；修正 `StopContinuous()` 语义（代码是 `AbortRun` 放弃当前轮，不是跑完）；重写「跨帧切点」的旧限制；补「录制模式与共享缓冲」一节与 `Runtime/Unity` 的依赖说明；验证路径注明 embedded 副本没有 `tests/`。

### Fixed

- **0.7.0 声称删掉的 `StepBase.OnSuspendAborted()` 实际仍在**（`StepBase` 保留声明、`Pipeline.AbortRun` 仍调 `NotifySuspendAborted`）。本次真正移除，并把手工 `Suspend()` 的注释改成现行迭代器语义（游标留在 yield 后，不再"重进 Run、自己存进度"）。
- **装配失败后的恢复路径**：`Build()` 成功时恢复 `enabled = true`；Play 模式下右键 "FlowKit / 重新装配" 重建成功后，`Continuous` 自动 `StartContinuous()`。此前失败时组件被禁用、重建成功也不恢复启用、Continuous 更不会重新起跑，附录 A 写的恢复路径实际走不通。
- `README.md` 与 `开发规范.md` 中与代码相反的旧描述：`StopContinuous` 语义、`Run` 是"没有让位点的同步函数"、"跨帧只能切在步骤之间"、附录 A 的 `OnDisable` 释放范围。

### 验证

- `dotnet build FlowKit.csproj -c Release` 通过；`dotnet run --project tests/FlowKit.Tests/FlowKit.Tests.csproj -c Release` **40 项全通过**（原 40 项无回归；Core 用例不覆盖 `Runtime/Unity`）。
- `Runtime/Unity` 层（录制模式、`Attach`、`DrawExtraFields`）随 Terrainq 工程在 Unity 6000.6.5f1 / URP 17.6.0 下编译并经草地流程实测；`Runtime/Unity` 不进 `dotnet` 构建，CI 也不覆盖，改动这里必须进 Unity 验证。

## [0.9.1] - 2026-12-10

面板不再漏画宿主子类自己声明的字段。一个只有三十行的补丁，省掉以后每次"我加了 public 字段，为什么面板上没有"的排查。

起因是 `SurfaceHost` 加了个可选的相机槽 `cameraOverride`，字段写了、编译也过了，Inspector 上却什么都没有——因为 `PipelineHostInspector` 的字段是硬编码一个个 `PropertyField` 画的，框架不认识的字段一律不画。子类字段本来是 Demo 的常态，这个口子必须补。

### Added

- **`PipelineHostInspector.DrawExtraFields()`**：遍历序列化属性，把除 `asset` / `_steps` / `mode` / `stagesPerFrame` / `roundsPerFrame` / `frameBudgetMs` / `roundInterval` / `logReportOnComplete` 之外的**顶层**字段补画在「宿主设置」块里。嵌套与数组元素交给 `PropertyField` 自己展开，不重复处理。
- **`Docs/开发规范.md` 补一行**：新增宿主字段不用再改面板。

### 未做

- 不给子类开放面板扩展点（`OnExtraFieldsGUI` 之类）。真有定制需求再按具体场景加，不做用不上的钩子。

### 验证

- `Runtime` + `Editor` 对 `UnityEngine.dll` / `UnityEditor.dll` 编译，**0 错误 0 警告**。

## [0.9.0] - 2026-12-10

把 0.8.0 只做了一半的全局槽补完：让消费者能**声明**依赖，并且能**看见**注册表。

0.8.0 之后，消费全局槽只有 `GlobalSlot.TryGet` / `Get` 一条路。`Get()` 一行就能拿到，于是没人愿意去 `Declare` 里登记——依赖变隐形，Inspector 上看不出这一步依赖地形，"让依赖可见"这个目标就是空的。这一版把声明式入口补上，并把"看不见"补成面板。

### Added

- **`StepBase.ConsumeExternal<T>(GlobalSlot<T>, Action<Optional<T>>)`**：在 `Declare` 里声明一条外部依赖。每轮 `Run` 前注入一次，有值 `Some`、没发布 `None`，所以不会残留上一轮的值。**不进 `ConsumesList`**——那张表要参与"谁产谁消"校验和建边，全局槽在别的流程里，进图就会报 `MissingProducerException`；只记进新的 `ExternalsList`。
- **`StepBase.ReadsExternal` / `StepBase.IsExternalRead(SlotBase)`**：给面板、报告和自定义 UI 查"这一步依赖哪些外部槽"。
- **宿主 Inspector 的「全局槽（进程级）」面板**：列出每条有值的槽、类型、写者、发布距今，带一个「清空」按钮（编辑器预览不走 `RuntimeInitializeOnLoadMethod`，需要手动出口）。消费方是 `FlowGlobals.Snapshot()`，只读，跨帧持有的是新数组。
- **报告里外部依赖单列 `外[...]`**：混在 `读[...]` 里会让人以为它有顺序保证。
- **`Docs/开发规范.md` 按方案 §10 补齐**：目录、命名、槽 vs 全局槽对照表、跨帧语义、成员白名单、四段生命周期、§5.5 的例外、撤销先于释放与引用型所有权、宿主只读、提交前清单三条、附录 A 四行。
- **`tests`：+5 项**（没发布时注入 None 且不报缺失产出、另一条流程发布后读到值、写者 Dispose 后回到 None、不进程内读列表且报告含 `外[...]`、`Declare` 之外调用抛）。

### Changed

- `StepBase.BeginDeclare` 一并清 `ExternalsList`。

### 未做

- 跨流程的自动排序与依赖图（方案 §2.2 明确不做）。

### 验证

- `Runtime` + `Editor` 全量对 `UnityEngine.dll` / `UnityEditor.dll` 编译，**0 错误 0 警告**（`netstandard2.1`、`LangVersion 9.0`）。
- 仓库自测 `tests/FlowKit.Tests` **40 项全通过**（原 35 项无回归）。

## [0.8.0] - 2026-12-10

跨流程共享。槽是 Pipeline 内的（`Setup` 时校验"谁产谁消"），跨流程一律不认；要把一条流程的产物交给另一条流程，原来只能手搓静态字段，而手搓的问题全在所有权上：谁写的、谁该清、别人抢写怎么发现。这一步把所有权补上。

设计记录见 `Docs/全局槽方案.md`（含跨帧语义与承载者）。

### Added

- **`GlobalSlot<T>`**：跨流程的值位。和 `Slot<T>` 一样靠 `static readonly` 字段当身份，但语义是"发布后长期有效"，不是"本轮有效"。刻意做成独立类型——两种语义共用一个 `TryRead` 会产生"对方上一帧发的、到你这轮读不到"这种最难查的 bug。带 `TryGet` / `Get` / `HasValue`。
- **`FlowGlobals`**：进程级注册表。`TryRead` / `Publish` / `Revoke` / `RevokeByOwner` / `ClearAll` / `Snapshot` / `Count`。**单写者**：别人抢写直接抛 `FlowException` 并在文案里点名占用人。`Publish` 是 `internal`，业务代码在编译期就调不到写入口。
- **`StepBase.Publish<T>` / `StepBase.Revoke<T>`**：步骤侧唯一写入口。`Publish` 会拦下 `Suspend` 之后的发布（半成品不许交出去）。
- **`GlobalSlotInfo`**：诊断快照的一行（槽名 / 类型 / 写者 / 发布距今毫秒）。`FlowGlobals.Snapshot()` 返回新数组，面板可以跨帧持有。
- **`FlowGlobalsLifecycle`**（`Runtime/Unity`）：`SubsystemRegistration` 时 `ClearAll`。关掉域重载时静态字段不重置，不清就会拿到上一次 Play 已 Release 的句柄。
- **`Docs/全局槽方案.md`**：动机、语义、跨帧、承载者与访问路径、被否决的备选、验收清单。
- **`tests`：全局槽 10 项**（发布/读取、覆盖、抢写、null 撤销、撤牌早于释放、只撤自己的、半装配不留残留、快照形状、`Get` 抛、`ClearAll`）。`Check.ThrowsAndReturns` 是一并加的测试辅助。

### Changed

- **`StepBase.TeardownInternal`**：改成先 `FlowGlobals.RevokeByOwner(this)`、再 `Teardown()`。顺序反过来会留一个窗口，让别的流程读到已经 `Release` 的 `GraphicsBuffer`，表现是偶发崩溃且崩溃点离原因很远。
- **`Pipeline.Dispose`**：半装配分支（`Setup` 抛异常那条路）也调一次 `RevokeByOwner`，防止"Setup 里发布过、Dispose 时没有 Teardown 可跑"的残留。
- `README` 增「全局槽：跨流程共享」一节。

### 未做

- `ConsumeExternal`（声明式登记外部依赖、Inspector 显示）与全局槽诊断面板，按方案 §8 留到下一步。**当前用全局槽的步骤需要自己在注释里写清依赖哪条槽。**
- `Docs/开发规范.md` 尚未补"槽 vs 全局槽""跨帧语义""撤销先于释放"三节，等 `ConsumeExternal` 落地一并写。

### 验证

- `Runtime/Core` 全部源码 + `Runtime/Unity/FlowGlobalsLifecycle.cs` 在 `6000.6.5f1` 的 Managed dll 上 **0 错误 0 警告**（`netstandard2.1`）。
- 仓库自测 `tests/FlowKit.Tests` **35 项全通过**（原有 25 项无回归）。

## [0.7.1] - 2026-12-08

只加观测，不动调度。目的是让 Inspector 一眼看出"这一帧跨没跨帧、预算打满没有、谁在吃时间"。

### Added

- **`Pipeline.SlicesThisRound`**：本轮被切成几片，`BeginRun` 归零，每次 `Pump` +1。`1` = 没跨帧。
- **`Pipeline.SliceBudgetMilliseconds` / `LastSliceMilliseconds` / `SliceElapsedMilliseconds`**：本片预算（`0` = 不限）、上一片实际耗时、当前片已用耗时（实时，给进度条用）。
- **`StepBase.RunCountThisRound`**：本轮进入这步的迭代器几次，`> 1` 就是被切开了。**`StepBase.TotalMillisecondsThisRound`**：本轮在这步上累计耗时（所有片相加）——跨片的步骤不能再用 `LastMilliseconds` 估算整步开销。
- **`PipelineHost.LastTickMilliseconds` / `LastTickSlices` / `LastTickRounds` / `LastTickBudgetMilliseconds` / `LastTickSliced`**：上一帧推进的总耗时、片数、轮数、预算，以及"这一帧是否跨片"。
- **Inspector「时序」块**：结论行（`本帧 4.21 / 8.0 ms　3 片　跨帧：是（某步 第 N 片）`）+ 预算条（>85% 黄、>98% 红、超预算时结论行转警告）+ 小字明细（预算 / 上一片 / 本轮片数 / 本帧轮数与步数 / 挂起原因）。
- **`ComputeShaderBridge.Read<T>(name, destination, count)`**：读回写进调用方给的数组。原来的 `Read<T>(name, count)` 保留，内部先 `new` 再调它。250k 个 `float` 是 1 MB，每帧 `new` 一次直接进大对象堆——句柄被池复用、缓冲区长度不变时应当用这个重载。
- **Inspector 每步一行改成条形**：条形长度 = 该步本轮累计耗时占本轮总耗时，`×N片 ⟳` 标出被切开的步骤，挂起中的步骤名加 `█` 前缀并写"第 N 次"。

### Changed

- **`Pipeline.GetReport()` 的每步耗时改成「本轮累计」并附片数**：`12.345 ms ×3片`。原来打的是 `LastMilliseconds`（最后一片），跨片时严重低估。
- `ResetRoundState` / `RunFrom` 现在一并归零 `SlicesThisRound` 与每步的 `RunCountThisRound` / `TotalMillisecondsThisRound`；`RunFrom` 不再沿用上一轮的统计。
- Inspector 去掉与「时序」块重复的"本轮跨帧挂起中，下一步…"与"停在步骤中途…"两段文案。

### 验证

- `Runtime` 与 `Editor` 两层在 `6000.6.5f1` 的 Managed dll 上 **0 错误 0 警告**。
- `suspendtest` 新增第 11 节 14 项（片数等于实际切片次数、每步进入次数等于片数、累计 ≥ 末片、新一轮全部归零、不限预算只切一片且预算记 0），10 节共 49 项全通过。
- 仓库自测 `tests/FlowKit.Tests` 迁到迭代器签名，并补 3 项观测断言，共 25 项全通过（CI 会跑）。
- 实测：60 次迭代 × 0.25 ms、预算 1.2 ms → 13 片，`RunCountThisRound = 13`，累计 15.013 ms。
## [0.7.0] - 2026-12-08

**BREAKING**：`StepBase.Run` 的签名变了，所有既有步骤要改。换来的东西是：想挂起就在循环里写一行 `yield return null`，不用再把循环变量搬成字段、也不用自己写游标复位。

### Changed

- **`StepBase.Run` 从 `void Run()` 改成 `protected abstract IEnumerator Run()`**。步骤写成迭代器，切点用 `yield return null` 标，框架在**每个 yield 处**决定继续还是挂起。不可切分的步骤在末尾写一句 `yield break;` 就行，语义与 0.6.0 完全一致。
- **`Pipeline.RunOneStep` 改成驱动迭代器**：`while (_stepIterator.MoveNext())` 循环，每轮先看步骤有没有手工 `Suspend()`，再看切片预算用完没有；超预算就停在当前 yield 处返回 `Suspended`，游标不推进、迭代器留着，下一片从同一个 yield 后面接着跑。进度由编译器生成的状态机保存，不再依赖"把循环变量提升成成员字段"这种约定。
- **切片计时改用整数 tick**：`_sliceBudget` / `_sliceSw` 删除，改成 `_sliceBudgetTicks` / `_sliceStartTicks`，预算检查是 `Stopwatch.GetTimestamp()` 相减（约 20 ns），比原先 `Elapsed.TotalMilliseconds` 的属性链（约 28 ns）省一点。按 49 块 × 每轮 3087 次检查算是 87 µs → 62 µs。
- `RunSlice(budgetMs)` 与无限预算入口的行为不变；自动挂起时 `SuspendedReason` 默认写「切片预算用完」。

### Added

- `StepBase.BeginRun()`（`internal`，`=> Run()`），取迭代器的唯一入口，框架侧用。
- `Pipeline.RunStepToCompletion(StepBase)`：局部重算这类"必须一次跑完"的场合，直接把迭代器跑到 `MoveNext` 返回 `false`。
- `Pipeline.DisposeStepIterator()`：步骤跑完、`AbortRun()`、`ResetRoundState()`、`Pipeline.Dispose()` 四处调用，保证迭代器里的 `finally` 都跑到。

### Removed

- **`StepBase.RunInternal()`**（由 `BeginRun()` 取代）。
- **`StepBase.OnSuspendAborted()`**：迭代器超预算时根本没退出，游标在状态机里活着，没有"半成品要复位"这回事，钩子失去意义。
- 0.6.0 的用法（把 `_row` / `_stage` / `_pending` 这类游标提升成成员字段 + 每 N 行查 `IsOverdue` 再 `Suspend()`）**不再是推荐写法**，仍可用但没必要。

### Fixed

- **`RemainingMillisecondsFor()` 用 `Elapsed.TotalMilliseconds` 读一次 28 ns**，改成 `Stopwatch.GetTimestamp()` 相减后 20 ns。`RemainingMilliseconds` / `IsOverdue` 仍是实时值，语义没动。

### 验证

- `Runtime` 与 `Editor` 两层在 `6000.6.5f1` 的 Managed dll 上 **0 错误 0 警告**。
- net8.0 控制台用例重写为 10 节 35 项断言（迭代器基本形态、预算内多次 yield、跨片续跑、手工 Suspend 与 yield 混用、`Emit` 后继续 yield、`AbortRun` 中途 Dispose、异常先 Dispose 再上抛、局部重算一次跑完、无限预算下手工 Suspend 被拒、迭代器对象回收），全部通过。
- 分片一致性用例 6 项通过：63 片、25 万顶点逐位比对一致，Y 范围 `[-70.6179, 71.0654]`。
- 性能实测（25 万顶点 / 63 个 yield）：整步 field 版 `0.1707 ms` vs iterator 版 `0.1701 ms`，差 -0.4%；单次 `MoveNext` 11.8 ns；一个迭代器对象 40 B，一轮 4 步 × 49 块约 7.7 KB。判据：一个 yield ≈ 一次 L3 未命中，一帧 16.7 ms 的 0.0002%。
- 地形侧 `ApplyTerrainMeshStep` 从手写游标迁移成 iterator，代码 90 行 → 35 行。
## [0.6.0] - 2026-12-08

把跨帧切点从「步骤之间」下沉到「步骤之中」。

### Added

- **步骤内挂起 `StepBase.Suspend(reason)`**：步骤在 `Run` 的循环里自查 `IsOverdue`，超时就让出执行权。游标**不推进**，本轮不结束（`IsMidRound` 仍为 `true`），下一次 slice 从同一步重新进 `Run`，进度由步骤自己存在字段里。同步、无协程、无异步。
- **`StepBase.RemainingMilliseconds` / `IsOverdue`**：本次进入还能用多久。**每次读都是实时值**（走 `Pipeline.RemainingMillisecondsFor()` 查切片时钟），不是进入时的快照——循环里反复读才会感觉到预算被耗尽。无限预算时为 `+∞`，`IsOverdue` 恒 `false`。
- **`StepBase.OnSuspendAborted()`**：`AbortRun()` 时对挂起中的步骤调用，让它把游标、半成品清回起始态。不实现的话下一轮会以为前半段已经做完。
- **`StepBase.SuspendCount`**：本轮在这步挂起累计次数，新一轮归零。挂起频繁说明单片预算相对这一步太小。
- **`Pipeline.SuspendedStep` / `SuspendedReason` / `SuspendWasRejected`**：挂在哪一步、为什么挂、以及是否有步骤请求挂起但当前不支持（同步运行或无限预算）。
- `StepFlow.Suspend`。与 `SkipRound` / `Stop` 不同，它不结束本轮，也不参与 `RequestFlow` 的"只认第一个"合并——挂起标记是独立字段，因为语义上它根本不是一次流程请求。

### Changed

- **`RunOneStep` 返回是否挂起**，挂起时不执行 `_cursorStep++` / `StepsDoneThisRound++`，`Pump` 直接返回 `suspended`。
- **重入口不再重新注入槽**：第二次进入同一步时会跳过 `InjectAll()`。槽引用还在步骤字段上，重读一遍没有新信息，只会掩盖"你该用自己的游标"这件事。
- `Pipeline.Pump` 改用 `_sliceSw` 记录切片时钟（原先是一个局部 `Stopwatch`），步骤与阶段级预算是同一个时间基准。

### Fixed

- **`Emit` 在 `Suspend` 之后会抛 `FlowException`**：挂起意味着"还没做完"，此时交出去的值下游会当成本轮结果，等于放行半成品。
- `RunSlice(0)` / `Run()` / `RunAll()` 这些无限预算入口下，`Suspend` 不再产生"下一次"，请求被忽略并置 `SuspendWasRejected`，而不是让游标卡在原地。

### 验证

内核零引擎依赖，另建 net8.0 控制台用例跑了 17 项断言（分片推进、中途 `AbortRun` 复位、同步运行拒绝挂起、挂起后 `Emit` 抛错、预算 0 视为同步），全部通过。实测：200 次 × 0.2 ms 的活、预算 2 ms，21 片跑完，`SuspendCount = 20`，`RunCount` 只 +1，成品只 `Emit` 一次。

## [0.5.1] - 2026-12-08

### Fixed

- **`PipelineHostEditorDriver` 用了 Unity 6 已过时的 `FindObjectsByType<T>(FindObjectsInactive, FindObjectsSortMode)`**，编译出一条 CS0618。换成不带 sort 参数的重载：原来传的就是 `FindObjectsSortMode.None`（不排序），行为不变。顺带把编辑器侧同样的写法（`TerrainPresetMenu`）一起改了，`Runtime` 与 `Editor` 两层现在 0 警告 0 错误。

## [0.5.0] - 2026-12-07

加连续运行、步骤流控、编辑器每帧驱动，以及 GPU 管道封装。

### Added

- **`RunMode.Continuous`**：每帧持续跑整轮（流式加载、持续消费队列这类场景）。三个参数：`roundsPerFrame`（一帧最多开几轮）、`frameBudgetMs`（每帧时间预算，0 = 不限）、`roundInterval`（两轮之间最小间隔）。配套 `StartContinuous()` / `StopContinuous()` / `RequestUpdate()`、`IsContinuousActive` / `IsPaused` / `RoundCount` / `LastTickSteps`、事件 `RoundCompleted(pipeline, skipped)` / `ContinuousStopped`。`TickContinuous(nowSeconds, budgetMs)` 是唯一的推进入口，Play 模式的 `Update` 和编辑器驱动都调它。
- **跨帧预算 `Pipeline.RunSlice(budgetMs)`**：每跑完一个步骤检查一次累计耗时，超了就返回 `Suspended` 并把游标停在"下一步"；下次调用从同一步继续。返回 `Completed` / `Suspended` / `Failed`。粒度是**步骤边界**：已经开始的步骤一定跑完，单步耗时超过预算时它仍独占一次调用（`ComputeShaderBridge.Read` 这种 GPU 同步回读切不开）。配套 `SliceResult` 枚举、`IsMidRound` / `NextStep` / `StepsDoneThisRound` / `StagesDoneThisRound`。
- **步骤流控**：`StepBase.SkipRound(reason)` / `StepBase.HaltUntilUpdate(reason)`，对应 `StepFlow` 枚举。`SkipRound` 让本步骤之后的步骤全不跑、槽保留上一轮的值、本轮正常结束（`RunCount++`、`LastRoundSkipped`），不算错误；`Stop` 额外让连续运行转入挂起。**首轮保护**：若剩余步骤要读的槽从来没产出过（跨轮判断），请求被忽略并置 `SkipWasRejected`，避免下游读空值；跳过被接受时，下游仍有旧值的槽会重新记成本轮已产出。`Pipeline.RequestFlow` 为内部入口，一轮内以第一个请求为准。
- **编辑器模式每帧驱动**（`Editor/PipelineHostEditorDriver.cs`）：Edit 模式下 `PipelineHost` 的 `Awake`/`Update`/`OnDisable` 都不触发（组件没有 `[ExecuteAlways]`），所以由 `EditorApplication.update` 提供心跳——每 tick 对 `mode == Continuous` 且启用的宿主调 `Build()`（若未装配）与 `TickContinuous()`；装配/释放责任随之转到 driver，`AssemblyReloadEvents.beforeAssemblyReload`、`playModeStateChanged`（进 Play 前）、`EditorApplication.quitting` 三个时机调 `ReleasePipeline()`，漏一个就会漏 GPU 缓冲。宿主列表用 `hierarchyChanged` 置失效 + 下一次 tick 重扫，不每 tick `FindObjectsByType`。连续 3 次失败自动拉黑该宿主并报错，不拖垮编辑器循环。`SceneView.RepaintAll()` 节流到 30Hz 且只在真跑过步骤时执行。菜单 `Tools/FlowKit/编辑器驱动` 是全局开关（`EditorPrefs`）。
- **`PipelineHost.ReleasePipeline()`**：单独释放已装配的 Pipeline，供编辑器驱动在没有生命周期回调时使用。
- `PipelineHostInspector` 增加 `Continuous` 三参数、编辑器驱动开关与"没在跑的原因"、连续运行状态（轮数 / 是否挂起 / 下一步是谁 / 上一轮是否被跳过 / 跳过被拒的警告）。
- **`ComputeShaderBridge`**（`Runtime/Unity/ComputeShaderBridge.cs`，命名空间 `FlowKit.Unity`）：一个 compute kernel 的 GPU 管道封装。负责结构化缓冲区的注册 / 按需扩容 / 释放 / 绑定、标量与向量参数设置、按元素数派发（线程组大小从 kernel 的 `[numthreads]` 读，C# 侧不手算）、同步读回。`Bind` 在 shader 为空、平台不支持 compute、kernel 名找不到时抛 `FlowException`，经 `RunError` 显示在 Inspector 红框，不会静默跳过。`SetData` / `Read` 校验泛型元素的字节数与注册 stride 一致。
- **`ComputeShaderBridge.ReleaseBuffers()`**：立刻释放所有缓冲区的显存，保留注册表与容量记录，下次 `EnsureCapacity` 按需重建。同步读回拿到数据后就不必让缓冲区一直挂到 `Teardown`。
- **局部重算**：`Pipeline.RunFrom(StepBase)` / `Pipeline.CollectFrom(StepBase)`、`PipelineHost.RunFrom(StepBase)`、`Graph.Dependents`（产出者 → 消费者的反向边）。只重算指定步骤及其下游闭包，上游沿用上一次运行留在槽表里的值。前置条件是上游槽已有值，没跑过就调用会抛 `FlowException` 并指出缺哪个槽，而不是让下游读到空值。`Pipeline.LastRunWasPartial` 标记这是局部重算，报告里显示「已完成（局部重算）」。
- **编辑器改参数自动重算**：开关在步骤上，不在宿主上。`StepBase.livePreview`（默认关）表示改这个步骤的参数后立即重算它和它的下游；`StepBase.rebuildOnPreview`（默认关）表示重算前先整条重建，给「`Setup` 里按参数建了资源、只跑 `Run` 改不到」的步骤用。`PipelineHostInspector` 逐步骤做 `BeginChangeCheck` 定位脏步骤，静默 0.3 秒后执行，拖动滑条不会每帧都跑。结构变化、尚未跑过、局部失败都退回 `Build()` + `RunAll()`。
- `PipelineHost.OnDisable` 在编辑器下释放 `Pipeline`（运行期仍由 `OnDestroy` 负责），避免禁用组件或脚本重编译时 GPU 缓冲区挂到域重载。
- 开发规范新增 5.6 节「GPU 管道交给 `ComputeShaderBridge`」、5.7 节「编辑器调参：只重算受影响的步骤」；1.1 节第 2 条补上 `RunFrom` 这个受控例外的说明。

### Changed

- `PipelineHost.Start` 在 `Continuous` 模式下调 `StartContinuous()`；`Update` 只在 `Continuous` 下推进。
- `Pipeline.Progress` 改为按 `StepsDoneThisRound / 总步骤数` 计算，挂起在中途时也能看出走到哪；`GetReport()` 用 `→` 标出下一步，并在本轮被请求提前结束时标注原因。
- `PipelineHost.OnDisable` / `OnDestroy` 统一走 `ReleasePipeline()`。
- **开发规范**：1 节与 1.1 节重写——不再是"每帧跑一轮禁止"，而是明确 `Continuous` 适合什么、不适合什么，以及仍然成立的六条机制代价；5.5 节补 `SkipRound` 例外；新增 5.8 节「步骤可以请求结束本轮」；9 节改写为"跨帧切点是步骤边界"，补 `RunMode` 四选一与三个参数的真实含义；附录 A、B、C 同步。
- `Docs/` 收口为单份 `开发规范.md`：旧的 `架构说明.md`、`步骤开发规范.md`、`Unity开发范式.md` 合并删除，内容按 `Runtime/` 的实际行为重写（已覆盖 0.4.0 的 `ConsumeOptional` / `FlowAsset`）。
- `README.md` 里指向旧文档的两处链接改到 `Docs/开发规范.md`。
- 同步更新分帧边界（第 5 节）、异常与中途放弃（第 9 节）、附录 A 行为速查中与运行失败相关的三条描述。
- 附录 C「本工程现状对照」改为实际形态：`Terrain/` 已按四目录范式归位（`Slots/`、`Steps/`、`Hosts/`，另有 `Shaders/`、`Editor/`），不再描述已过时的扁平四文件。

### Fixed

- **`Run()` / `RunAll()` 永远收不了尾，环节停在"进行中 100%"，再点一次就抛"本轮还没跑完"。** `Run()` 用 `RunStages(StageCount)` 推整轮，而 `Pump` 里"推进到下一阶段"的那一步先判断 `stagesThisPump >= maxStages`：四个阶段刚好等于上限，于是最后一次推进直接 `return false`，`CompleteRun()` 没跑到。结果游标停在 `StageCount`、进度 100%、`IsRunComplete` 却是 false。修法是末尾推进后先判断 `_cursor >= StageCount` 再 break 去收尾，不受 `maxStages` 限制。
- **`SkipRound` 每一轮都被拒，导致连续运行空转。** 首轮保护的判据原来用 `_writtenThisRun`（本轮写过没），而每轮 `BeginRun` 都会清空它、下游此时还没跑，于是"跳过"永远被判定为不安全，请求全被忽略：地形实测 647 轮都在把同一块重算一遍（每轮 ~38ms），Inspector 那条"SkipRound 被忽略"的警告一直亮着。改成按 `_values` 判断"这个槽跨轮有没有值"，只有真正的第一次运行才会拒绝。
- **跳过时下游槽会从 `_writtenThisRun` 里消失**，外部 `Read` 会抛"本轮没有产出"。现在跳过会把下游仍有旧值的槽重新记为本轮已产出，与"槽保留上一轮的值"这个语义一致。
- **Inspector 每帧重绘。** 连续运行状态下 `OnInspectorGUI` 每帧 `Repaint()`，面板持续闪烁；改为 10Hz 节流。
- **`PipelineHostEditorDriver` 释放时机**：Edit 模式没有 `OnDisable`，`Pipeline.Dispose()`（进而 `ComputeShaderBridge` 的原生缓冲）必须由驱动在域重载 / 进 Play / 退出编辑器时调，否则改一次脚本就漏一次显存。
- **地形流式链去掉手工 `reuse` 约定**：`ChunkPlanStep` 找不到待建块时调 `SkipRound`，下游三步的 `reuse` 早退分支全部删除（`ChunkHandle.reuse` 字段一并移除）。原来那套靠注释维持的约定，漏写一处就静默重复提交上一轮的产物。
- **`ComputeShaderBridge` 只扩被写入的那个缓冲区。** 第一版用 `SetData` 时只给该缓冲区扩容，输入扩到实际顶点数、输出仍停在预分配容量，读回时抛「count 必须在 0..N 之间」。现在提供 `EnsureCapacityAll(n)`，派发前把输入输出一起备足；`Read` 容量不足的报错改为直接说明「先用 EnsureCapacityAll」。
- **运行期异常不再表现成"只跑了前几步"。** 之前某步 `Run` 抛异常时 `_cursor` 不动、`_running` 仍为 `true`，Inspector 一直显示"进行中"，看起来像步骤没执行；异常还会顺着 `OnInspectorGUI` 每次重绘重复刷屏。现在 `Pipeline` 记下 `RunError`、复位 `_running`、游标停在出错阶段；`PipelineHost.RunAll` / `RunAcrossFrames` 捕获后打一条 `LogError` 并置 `PipelineHost.RunError`，Inspector 顶部直接画红框，下一轮可直接 `BeginRun`，无需先 `AbortRun`。

### 待办（PENDING）

> 2026-12-15：以下三项已在 0.10.0 处理（版本号三处统一为 0.10.0；README 的验证路径已注明 embedded 副本没有 `tests/`，自测在本仓库跑）。后续发版仍按这三条维护。

- [x] **文档维护**：`Docs/开发规范.md` 是唯一口径。框架行为一变（`Runtime/` 的类、生命周期时序、异常类型、分帧语义），**同一次改动里**同步更新对应章节——附录 A 的行为速查最容易漏。
- [x] **发版同步**：`CHANGELOG.md` 的 Added / Changed / Fixed 写全，`package.json`、`README.md`「版本」、`开发规范.md` 开头的版本号三处一起跟进。
- [x] **上游描述核对**：README 的「目录结构」与「自己验证」按实际仓库写；Unity 工程里的包副本没有 `tests/` 与 `FlowKit.csproj`，那边需要注明或补齐。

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
