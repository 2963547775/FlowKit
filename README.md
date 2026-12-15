# FlowKit

Unity 用的多步流程编排包。你要跑一段"先算 A，再用 A 算 B"的活，把每个动作写成一个步骤、声明它读什么写什么，剩下的顺序、校验、分帧都交给它。

## 它解决什么

手写流程走到后来必有这几个问题：谁先谁后靠人记、中间数据塞在一个大字典里、改一步顺序就崩、一帧跑完卡帧。FlowKit 把这四件事都变成装配时就能挡住的东西。

## 不做什么

不做依赖注入容器、不做 ECS、不做事件总线、不做资源加载、不做线程调度。它只管"按依赖顺序把步骤跑一遍"。

## 挡掉的错误

| 错误 | 什么时候报 |
|---|---|
| 两个步骤产出同一个槽 | `Setup()` |
| 某步骤消费的槽没人产出 | `Setup()`，一次列出全部缺失 |
| 步骤之间依赖成环 | `Setup()`，列出环上的步骤 |
| 读到还没被写入的槽 | `Run()`，报出是谁在哪个槽上 |
| 写入自己没声明的槽 | `Run()` |
| 槽的类型和字段类型不符 | 编译期，传参时就过不去 |

## 接入

Package Manager → Add package from git URL：

```
https://github.com/2963547775/FlowKit.git#v0.10.0
```

或者把仓库拷进 `Packages/` 当 embedded package。

## 两种用法

### 挂在场景里（Unity 常用）

给一个 GameObject 加 `PipelineHost` 组件，在面板里列步骤、选模式：

| 字段 | 含义 |
|---|---|
| Steps | 按顺序列步骤。同一类型可以挂多次，每次是独立实例 |
| Mode | `OnStart` 一口气跑完 / `AcrossFrames` 每帧跑几个阶段 / `Continuous` 每帧推一轮 / `Manual` 由外部驱动 |
| Stages Per Frame | `AcrossFrames` 模式下每帧跑几个阶段，1 最稳 |
| Rounds Per Frame | `Continuous` 模式下每帧最多推几轮 |
| Frame Budget Ms | `Continuous` 模式下每帧的时间预算，默认 8。按步骤累加，超了就留到下一帧 |
| Round Interval | 两轮之间的最小间隔（秒），0 = 每帧都推 |
| Log Report On Complete | 跑完把耗时报告打到 Console |

生命周期跟着组件走：`Awake` 装配、`Start` 起跑、`OnDestroy` 释放。装配失败会在 Console 打出是哪个槽缺产者或哪个环，组件自动禁用，不会带着坏流程继续跑。

想完全用代码装配（不依赖面板上的 managed reference），继承 `PipelineHost` 并重写 `ConfigureSteps(List<StepBase>)`，直接 `new` 具体步骤。

### 纯代码

```csharp
using (var p = new Pipeline().Add(new Summer()).Add(new NumberSource()))
{
    p.Setup();   // 顺序不用管，这里会重排 + 校验
    p.Run();
    int total = p.Read(Slots.Total);
}
```

不挂组件也能用，纯粹当 C# 里的一段编排。内核不引用 `UnityEngine`，所以这段代码可以放进 EditMode 测试、Console 程序、任何 .NET 环境。

## 分帧

阶段是分帧的最小单位：同一阶段里的步骤互不依赖，可以同帧跑完；阶段之间必须依次。

```csharp
p.Setup();

p.BeginRun();
while (p.IsRunning)
{
    p.RunStages(2);        // 这一帧跑 2 个阶段
    yield return null;
}

float pct = p.Progress;    // 0~1，给进度条
```

| 成员 | 含义 |
|---|---|
| `BeginRun()` | 开始新一轮。上一轮没跑完时再调会抛异常，要放弃先用 `AbortRun()` |
| `RunStages(n)` | 跑至多 n 个阶段，返回实际跑了几个 |
| `RunNextStage()` | 跑 1 个阶段，本轮跑完返回 false |
| `IsRunning` / `IsRunComplete` / `Progress` | 本轮状态 |
| `RunCount` | 完整跑完的轮数。被 `AbortRun` 的半轮不计 |

分帧中途也能 `Read` 已跑完阶段的产物，所以"跑到一半就先把已有结果画出来"是可以的。

## 连续运行

`RunMode.Continuous`：每帧推一轮，一直到宿主被停掉。适合"每帧都要重新算一遍"的东西（地形流式加载、模拟步进）。

```csharp
host.StartContinuous();                          // 或把 mode 设成 Continuous，Start 里自动起
host.TickContinuous(Time.unscaledTimeAsDouble, 8); // 每帧调一次（只对 mode == Continuous 生效）；PipelineHost 自己调，编辑器由驱动调
host.StopContinuous();                           // 放弃正在跑的那一轮并停下
```

时间预算是**步骤级**的，不过步骤内部也能加密切点：

```csharp
p.RunSlice(8);   // 跑几步，累计超过 8ms 就停；返回 Completed / Suspended / Failed
```

- 步骤之间一定切得上。步骤内部想切，就在长循环里写 `yield return null`（`Run` 是迭代器，0.7.0 起）：框架在每个 yield 处查一次预算，超了就停在这儿，下一片从同一个 yield 后面接着跑。
- 超时挂起时游标留在原步骤，下一次 `RunSlice` 从同一步继续，不会重跑已经跑完的步骤，也不会重跑这个步骤里已经走过的部分——进度由编译器生成的状态机保管，你不用手写游标。
- 没写 yield 的步骤内部仍然是不可切的一整块。所以"某个循环本身要 20ms"时，加一句 `yield return null` 比调预算有用。

| 成员 | 含义 |
|---|---|
| `StartContinuous()` / `StopContinuous()` | 起停。`StopContinuous()` 会 `AbortRun()` 放弃正在跑的那一轮，下次 `StartContinuous()` 从新一轮开始 |
| `IsContinuousActive` / `IsPaused` / `IsStoppedByError` | 连续运行状态 |
| `RoundCount` | 已推了几轮 |
| `RequestUpdate()` | 步骤请求 `HaltUntilUpdate` 之后，用它恢复 |

编辑器模式下（没进 Play）也走同一套：`Editor/PipelineHostEditorDriver.cs` 用 `EditorApplication.update` 当心跳，负责装配并推进 `mode == Continuous` 的启用宿主，以及在域重载 / 进 Play / 退出编辑器时释放。`PipelineHost` 自己不加 `[ExecuteAlways]`，生命周期一行没动。开关在 `Tools/FlowKit/编辑器驱动`。

## 步骤控制流程

步骤可以在 `Run` 里告诉框架"接下来怎么走"，不用让下游每一步都自己判断"这次有没有活"：

```csharp
protected override IEnumerator Run()
{
    if (!Table.NeedsWork(out string why))
    {
        Emit(Slots.Stats, Table.LastStats);   // 先给下游一个有效产物
        SkipRound(why);                        // 本轮剩下的步骤不跑
        yield break;
    }
    ...
}
```

| 请求 | 效果 |
|---|---|
| `SkipRound(原因)` | 本轮剩下的步骤不跑，槽保留上一轮的值，本轮照常计入 `RunCount`，并置 `LastRoundSkipped` |
| `HaltUntilUpdate(原因)` | 同上，另外把本轮标记成"等外部唤醒"，宿主进入 `IsPaused`，直到调 `RequestUpdate()` |
| `StepFlow.Stop` | 本轮直接结束 |

跳过有两条保护：

- 下游必需消费的槽**从来没产出过**时，请求会被忽略并跑完（`SkipWasRejected`），避免第一次运行就跳过读到空值。判据是"跨轮有没有值"，不是"本轮写没写"。
- 被跳过时，下游那些还有旧值的槽会被重新记成本轮已产出，所以外部 `Read` 拿到的仍是上一轮的结果，不会因为跳过而抛异常。

"有没有活"只判断一处，放在第一环。让每个下游步骤各写一句"没活就 return"看着等价，实际漏一个就会静默重复提交上一轮的产物。

## 三个概念

| 概念 | 是什么 | 要注意什么 |
|---|---|---|
| `Slot<T>` | 一个带名字、带类型的数据位 | 定成 `static readonly`，天然唯一；类型不符编译期就挡了 |
| `StepBase` | 一个步骤 | `Declare` 只登记依赖，不读数据、不建资源 |
| `Pipeline` | 一次完整运行 | 可 `new` 多套，互不共享状态；步骤实例不能跨 Pipeline 复用 |

一个最小步骤：

```csharp
sealed class Summer : StepBase
{
    private List<int> _in;                       // 读进来的值

    protected override void Declare()
    {
        Consume(Slots.Numbers, v => _in = v);     // 读什么
        Produce(Slots.Total);                    // 写什么
    }

    protected override IEnumerator Run()
    {
        int sum = 0;
        for (int i = 0; i < _in.Count; i++) sum += _in[i];
        Emit(Slots.Total, sum);
        yield break;         // 没有可切点：一次跑完
}
```

## 可选槽：有就用，没有就算了

默认情况下，被 `Consume` 的槽必须有人产出，否则 `Setup()` 直接抛 `MissingProducerException`。有些依赖本来就是"可选的"——有就带上，没有就跳过。用 `ConsumeOptional`：

```csharp
sealed class ApplyOverride : StepBase
{
    private Optional<DifficultyConfig> _override;

    protected override void Declare()
    {
        Produce(Slots.Difficulty);
        ConsumeOptional(Slots.OverrideConfig, o => _override = o);   // 全图没人产出它也合法
    }

    protected override IEnumerator Run()
    {
        var cfg = _override.HasValue ? _override.Value : DifficultyConfig.Default;
        Emit(Slots.Difficulty, cfg);
        yield break;
}
```

`ConsumeOptional` 和 `Consume` 的三点区别：

| | `Consume` | `ConsumeOptional` |
|---|---|---|
| 全图没有产出者 | `Setup` 抛异常 | 合法 |
| 注入参数 | `T` | `Optional<T>`，没值时是 `None` |
| 参与排序 | 是 | **否** |

第三个区别最容易被忽略：**optional 槽不建依赖边**。即使真有产出者，也不保证它在你之前跑——你可能拿到 `None`。需要顺序就老老实实用 `Consume`。

`Optional<T>` 用 `HasValue` 区分"没有"和"恰好是默认值"，所以 `Optional<int>` 的 `None` 不会和 `0` 混淆。报告里可选读会标成 `读[OverrideConfig?]`。

每轮注入时一定调用一次你的 lambda（`None` 也调），所以赋值不会留下上一轮的值。

## 全局槽：跨流程共享

槽是**Pipeline 内**的：`Setup` 时会校验"谁产谁消"，跨流程一律不认。要把一条流程的产物交给另一条流程（比如独立出去的草地流程要用地形算好的数据），用 `GlobalSlot<T>`：

```csharp
// 生产者那边声明，消费者单向引用这个静态字段
public static readonly GlobalSlot<TerrainWorld> World = new GlobalSlot<TerrainWorld>("Terrain.世界快照");

// 生产者：Run 的完成路径上发布，每轮覆盖
Publish(TerrainSlots.World, new TerrainWorld(version, table, anchors));

// 消费者（步骤里）：Declare 里声明，之后当普通字段用
ConsumeExternal(TerrainSlots.World, v => _world = v);
... _world.HasValue ? _world.Value.Anchors : default ...

// 非步骤代码（宿主、编辑器工具）才直接读
if (TerrainSlots.World.TryGet(out TerrainWorld world)) { ... }
```

| 规矩 | 说明 |
|---|---|
| 单写者 | 同一个全局槽只有发布它的那个步骤能写，别人写直接抛 `FlowException` |
| 自动撤牌 | 写者 `Teardown` 时框架先撤销条目、再让它释放资源，不会留下野句柄 |
| 长期有效 | 和槽相反：槽只认"本轮写入"，全局槽是"发布后一直算数"，所以过期与否要生产者自己用**内容版本号**表达 |
| 不许缓存引用 | 引用型（`GraphicsBuffer`、`RenderTexture`）拿到后当轮用，别存进跨轮字段 |
| 进 Play 清空 | 关掉域重载也不会残留上一次的句柄 |

`ConsumeExternal` 三点和 `ConsumeOptional` 一样：**不参与排序**（没有"谁先跑"的保证，读到上一轮的值是正常状态）、每轮必调一次（不会残留上一轮的值）、注入的是 `Optional<T>`。不同的一点：它**不进 `ConsumesList`**，所以不参与"谁产谁消"校验，全图没人发布也不会报 `MissingProducerException`——只记进 `ReadsExternal`，在 Inspector 和报告里单列成 `外[...]`。

规矩只有一条是硬的：**步骤里只能用 `ConsumeExternal`，`TryGet` / `Get` 留给非步骤代码**。`Get()` 一行就能拿到，谁还去 `Declare` 里登记？依赖一旦隐形，面板上就看不出这一步依赖地形，"让依赖可见"这个目标就废了。

宿主 Inspector 底部有一块「全局槽（进程级）」折叠面板，列出每条槽的写者与发布距今，带一个手动清空按钮（编辑器预览不走 `RuntimeInitializeOnLoadMethod`，需要这个出口）。设计取舍见 `Docs/全局槽方案.md`。

## 渲染管线的每帧计算：录制模式与共享缓冲

`ComputeShaderBridge` 默认是"立刻执行"：`Bind` / `SetXxx` / `Dispatch` 直接作用到 `ComputeShader` 上，适合"算完立刻读回"的步骤。在 RenderGraph 的 `SetRenderFunc` 里**不能**这么用——绕过 `ctx.cmd` 直接派发，RenderGraph 看不到这条命令，不知道该在哪插屏障、哪块显存此刻能不能重建，表现是偶发数据错乱，不报错。

```csharp
builder.SetRenderFunc(static (Data d, ComputeGraphContext ctx) =>
{
    bridge.Begin(ctx.cmd);          // 切进录制模式
    bridge.SetVector("_TileOrigin", d.origin);
    bridge.Dispatch(count);          // 只录命令，不执行
    bridge.End();                    // 必须调
});
```

| 成员 | 说明 |
|---|---|
| `Begin(ComputeCommandBuffer)` / `End()` / `IsRecording` | 录制窗口。窗口内 `SetBuffer` / `SetInt` / `SetFloat` / `SetVector` / `SetVectorArray` / `Dispatch` 只录命令；`SetData` / `Read` 不要在这个窗口里调（命令还没提交，读到的是上一次的结果） |
| `Attach(name, buffer, strideBytes)` | 挂载一块**外部拥有**的缓冲：绑定照常，`ReleaseBuffers` / `Dispose` 跳过它，`EnsureCapacity` 不够时直接抛。多个桥共享同一块缓冲时用（一桥一 kernel，而一块缓冲常被几个 kernel 读写） |
| `SetVectorArray(name, values)` | 传一组 `Vector4`；shader 侧写成定长数组（如 `float4 _Planes[6]`），两边长度必须一致 |

`End()` 漏调的后果：桥跨帧复用，`_cmd` 会留着上一帧那个已经失效的命令缓冲，下一帧在别处 `Dispatch` 才抛异常，报错点离原因很远。

`FlowKit.Unity` 因此依赖 `com.unity.render-pipelines.core`（`ComputeCommandBuffer` 在这个包里），`package.json` 已声明 `"com.unity.render-pipelines.core": "17.6.0"`；验证环境是 Unity 6000.6.5f1 / URP 17.6.0。`Runtime/Core` 仍是零引擎依赖。

## 流程资产

不想在每个 `PipelineHost` 上重复配步骤时，把清单存成 `FlowAsset`：

```csharp
// 右键 Create → FlowKit → 流程资产，配好步骤
// 然后把 PipelineHost.asset 指过去
```

- 资产里配的步骤，每次装配都会**克隆一套新实例**（否则第二个宿主会撞「步骤已属于另一条 Pipeline」）。
- 配了 `asset` 就忽略宿主上直接配的步骤列表。
- 多个场景可以引用同一个资产。

它**不能**解决 `[SerializeReference]` 重编译丢值的问题——资产里存的仍是 managed reference。要彻底绕开，重写 `ConfigureSteps` 用代码 `new` 步骤。

## 生命周期

| 阶段 | 跑几次 | 该做什么 |
|---|---|---|
| `Setup()` | 一次 | 声明依赖、建长生命周期资源 |
| `Run()` | 任意多次 | 只算数据，不建资源 |
| `Teardown()` | 一次（`Dispose` 时） | 释放资源 |

`Setup()` 里读不到槽的值——生产者还没跑过。需要按数据量分配缓冲区，放到 `Run()` 开头。

## 报告

```csharp
Debug.Log(p.GetReport());
```

```
FlowKit  RunCount=1  Steps=3  Stages=3  已完成
  ✓ 阶段 0
    NumberSource                    0.002 ms  读[] 写[Numbers]
  ✓ 阶段 1
    Doubler                         0.004 ms  读[Numbers] 写[Doubled]
  ✓ 阶段 2
    Summer                          0.003 ms  读[Doubled] 写[Total]
```

`PipelineHost` 在 Profiler 里也会给每个步骤开一段采样，名字就是步骤名。

## 在 Inspector 里看流程

挂上 `PipelineHost` 后，Inspector 下半部分就是只读面板（`Editor/PipelineHostInspector.cs`），编辑器和 Play 都能看：

- 按阶段列出每一步，标当前阶段，给每步的毫秒耗时和「读[..] 写[..]」，跑过的步骤标当前挂在哪一步。
- 连续运行时显示轮数、是不是挂起、下一步是谁、上一轮有没有被步骤请求提前结束。
- 非 Play 模式多两样：编辑器驱动的开关（关了就不再自动推）、以及「编辑器里装配并跑一次」按钮。
- 底部两个按钮：复制报告到剪贴板、打印报告到 Console。

面板不改流程本身；编辑模式下的自动重算只在参数变化后按步骤的 `livePreview` / `rebuildOnPreview` 决定，且只在非 `Continuous` 模式下才会替你调 `RunAll`——`Continuous` 由驱动推进，面板不插手半轮。

连续运行或跨帧跑的时候面板会自动重绘（10Hz 节流），方便看着阶段一个个过去。

## 目录结构

```
Runtime/Core/    内核，零引擎依赖（asmdef 里 noEngineReferences: true）
Runtime/Unity/   Unity 层，PipelineHost、Profiler 钩子（引用 FlowKit + UnityEngine）
Editor/          Inspector 面板 + 编辑器每帧驱动（FlowKit.Editor，仅编辑器）
tests/           纯 C# 自测，dotnet run 即可
```

`Runtime/Core` 里出现任何 `UnityEngine` 都会让 CI 失败——这是有意的，保住"内核能被纯 C# 测试"这条底线。

动手写步骤或改框架之前，先读 [`Docs/开发规范.md`](Docs/开发规范.md)。里面是目录与命名、步骤成员白名单、`Run` 为什么必须能跑第二遍、分帧和"每帧更新"的边界、提交前检查清单，以及框架真实行为的速查表（排序、注入时机、异常路径）。

## 自己验证

仓库里带纯 C# 自测，CI 会跑：

```bash
dotnet build FlowKit.csproj
dotnet run --project tests/FlowKit.Tests/FlowKit.Tests.csproj
```

40 个用例：链式、乱序注册、环、缺失、重复产出、空槽、越权写入、生命周期、多实例、实例复用、报告、分帧逐阶段、分帧批量、`Run()` 收尾、重复 BeginRun、Abort 后重跑、装配失败后解绑复生、跨轮残留值、阶段视图对外可读、可选读、迭代器切片、全局槽（发布 / 覆盖 / 抢写 / 撤牌 / 半装配 / 快照 / 清空）、`ConsumeExternal` 等。

> 作为 embedded 包拷进 Unity 工程时通常只带 `Runtime/`、`Editor/`、`Docs/`，没有 `tests/` 与 `FlowKit.csproj`；要跑自测请回到本仓库。`Runtime/Unity` 与 `Editor` 依赖 UnityEngine / UnityEditor，不参与 `dotnet` 构建，只在 Unity 里编译与手测。

## 已知限制

- **步骤里别放要持久保存的配置。** `Steps` 字段用的是 `[SerializeReference]`，脚本重新编译后这些实例可能被重建，实例上的字段值保不住。要在面板里配参数，放到 `PipelineHost` 的普通字段上，或者放到 ScriptableObject 里，用 `BuildContext()` 递进去。
- **步骤内能不能切，看有没有 `yield return null`。** `Run` 是迭代器，框架在每个 yield 处查切片预算；没写 yield 的长循环仍是一整块，单步超预算时照样独占一帧。`AcrossFrames` 的粒度是阶段，`Continuous` 走 `RunSlice`，可以切进写了 yield 的步骤内部。
- **`Pipeline` 不跨线程。** 一个 `Pipeline` 实例只能在一处被 `Run`；把它挪到后台线程没意义——步骤里多数操作（GPU 派发、Mesh、Renderer）本来就只有主线程能用。
- **Unity 层需要 Render Pipelines Core。** `Runtime/Unity` 的 `ComputeShaderBridge` 录制模式用到 `ComputeCommandBuffer`，`FlowKit.Unity.asmdef` 引用 `Unity.RenderPipelines.Core.Runtime`，`package.json` 声明了 `com.unity.render-pipelines.core` 依赖。`Runtime/Core` 不依赖任何引擎程序集。
- `Runtime/Unity` 与 `Editor` 两层都在 `6000.6.5f1` 的 `UnityEngine.dll` / `UnityEditor.dll` 上编译通过（0 警告 0 错误）。

## 版本

当前 `0.10.0`。1.0 之前 API 可能变，破坏性改动写进 `CHANGELOG.md`。

## License

MIT
