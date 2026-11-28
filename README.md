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
https://github.com/2963547775/FlowKit.git#v0.4.0
```

或者把仓库拷进 `Packages/` 当 embedded package。

## 两种用法

### 挂在场景里（Unity 常用）

给一个 GameObject 加 `PipelineHost` 组件，在面板里列步骤、选模式：

| 字段 | 含义 |
|---|---|
| Steps | 按顺序列步骤。同一类型可以挂多次，每次是独立实例 |
| Mode | `OnStart` 一口气跑完 / `AcrossFrames` 每帧跑几个阶段 / `Manual` 由外部驱动 |
| Stages Per Frame | `AcrossFrames` 模式下每帧跑几个阶段，1 最稳 |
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

    protected override void Run()
    {
        int sum = 0;
        for (int i = 0; i < _in.Count; i++) sum += _in[i];
        Emit(Slots.Total, sum);
    }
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

    protected override void Run()
    {
        var cfg = _override.HasValue ? _override.Value : DifficultyConfig.Default;
        Emit(Slots.Difficulty, cfg);
    }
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

挂上 `PipelineHost` 后，Inspector 下半部分就是只读面板（`Editor/PipelineHostInspector.cs`）：

- 非 Play 模式：只提示"阶段划分运行时可见"，不误导你按配置顺序理解。
- Play 模式：按阶段列出每一步，标当前阶段，给每步的毫秒耗时和「读[..] 写[..]」。
- 底部两个按钮：复制报告到剪贴板、打印报告到 Console。

面板**不改任何状态**，也没有"运行"按钮——跑不跑由 `mode` 决定，要手动跑就调 `RunAll()`。

跨帧跑的时候面板会自动重绘，方便看着阶段一个个过去。

## 目录结构

```
Runtime/Core/    内核，零引擎依赖（asmdef 里 noEngineReferences: true）
Runtime/Unity/   Unity 层，PipelineHost、Profiler 钩子（引用 FlowKit + UnityEngine）
Editor/          只读 Inspector 面板（FlowKit.Editor，仅编辑器）
tests/           纯 C# 自测，dotnet run 即可
```

`Runtime/Core` 里出现任何 `UnityEngine` 都会让 CI 失败——这是有意的，保住"内核能被纯 C# 测试"这条底线。

想弄清内部怎么运转（排序算法、注入时机、分帧为什么安全、改哪里），看 [`Docs/架构说明.md`](Docs/架构说明.md)。

动手写步骤之前先读 [`Docs/步骤开发规范.md`](Docs/步骤开发规范.md)。里面是每类成员能干什么、`Run` 为什么必须能跑第二遍、提交前的检查清单。

## 自己验证

```bash
dotnet build FlowKit.csproj
dotnet run --project tests/FlowKit.Tests/FlowKit.Tests.csproj
```

21 个用例：链式、乱序注册、环、缺失、重复产出、空槽、越权写入、生命周期、多实例、实例复用、报告、分帧逐阶段、分帧批量、重复 BeginRun、Abort 后重跑、装配失败后解绑复生、跨轮残留值、阶段视图对外可读、可选读（无产出者 / 不参与排序 / 不残留）。

## 已知限制

- **步骤里别放要持久保存的配置。** `Steps` 字段用的是 `[SerializeReference]`，脚本重新编译后这些实例可能被重建，实例上的字段值保不住。要在面板里配参数，放到 `PipelineHost` 的普通字段上，或者放到 ScriptableObject 里，用 `BuildContext()` 递进去。
- **分帧粒度是阶段，不是步骤。** 同一阶段内的步骤会在一帧里全部跑完，一个跑不完的阶段不能拆开。
- **`Pipeline` 不跨线程。** 一个 `Pipeline` 实例只能在一处被 `Run`。
- `Runtime/Unity` 与 `Editor` 两层都在 `6000.6.5f1` 的 `UnityEngine.dll` / `UnityEditor.dll` 上编译通过（0 警告 0 错误），但**还没在编辑器里实际打开过面板**。面板报错把 Console 内容发我。

## 版本

当前 `0.4.0`。1.0 之前 API 可能变，破坏性改动写进 `CHANGELOG.md`。

## License

MIT
