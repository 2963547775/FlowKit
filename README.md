# FlowKit

多步流程的编排内核。只做一件事：**把若干步骤按依赖顺序跑一遍，中间用命名数据传递，出错时立刻指名。**

## 不做什么

不做依赖注入容器、不做 ECS、不做事件总线、不做资源加载、不做线程调度。这些都可以在它之上另做，或者干脆不需要。

## 它挡掉的错误

| 错误 | 什么时候报 |
|---|---|
| 两个步骤产出同一个槽 | `Setup()` |
| 某步骤消费的槽没人产出 | `Setup()`，一次列出全部缺失 |
| 步骤之间依赖成环 | `Setup()`，列出环上的步骤 |
| 读到还没被写入的槽 | `Run()` |
| 写入自己没声明的槽 | `Run()` |
| 同一槽的类型和字段类型不符 | 编译期，传参时就过不去 |

顺序不再靠人排：你在 `Declare` 里声明读什么写什么，图由声明推导。

## 30 秒接入

Unity：Package Manager → Add package from git URL

```
https://github.com/2963547775/FlowKit.git#v0.1.0
```

非 Unity 项目：把 `Runtime/` 整个拷过去，或者 `dotnet build FlowKit.csproj` 出一个程序集。

最小可跑示例：

```csharp
using System.Collections.Generic;
using FlowKit;

// 1. 槽由产出者定义
static class Slots
{
    public static readonly Slot<List<int>> Raw    = new Slot<List<int>>("Raw");
    public static readonly Slot<int>       Total  = new Slot<int>("Total");
}

// 2. 产出者
sealed class Source : StepBase
{
    protected override void Declare() => Produce(Slots.Raw);
    protected override void Run()     => Emit(Slots.Raw, new List<int> { 1, 2, 3 });
}

// 3. 消费者
sealed class Summer : StepBase
{
    private List<int> _in;
    protected override void Declare()
    {
        Consume(Slots.Raw, v => _in = v);
        Produce(Slots.Total);
    }
    protected override void Run()
    {
        int sum = 0;
        for (int i = 0; i < _in.Count; i++) sum += _in[i];
        Emit(Slots.Total, sum);
    }
}

// 4. 跑
using var p = new Pipeline()
    .Add(new Summer())     // 顺序无关，靠声明推导
    .Add(new Source());
p.Setup();
p.Run();

int total = p.Read(Slots.Total);   // 6
```

## 三个概念

| 概念 | 是什么 | 要注意什么 |
|---|---|---|
| `Slot<T>` | 一个带名字、带类型的数据位 | 定成 `static readonly`，天然唯一；类型不符编译期就挡了 |
| `StepBase` | 一个步骤 | `Declare` 只登记依赖，不读数据、不建资源 |
| `Pipeline` | 一次完整运行 | 可 `new` 多套，互不共享状态；步骤实例不能跨 Pipeline 复用 |

## 生命周期

| 阶段 | 跑几次 | 该做什么 |
|---|---|---|
| `Setup()` | 一次 | 声明依赖、建长生命周期资源 |
| `Run()` | 任意多次 | 只算数据，不建资源 |
| `Teardown()` | 一次（`Dispose` 时） | 释放资源 |

`Dispose()` 之后可以再 `Setup()` 重新开始。

## 报告

```csharp
p.Run();
UnityEngine.Debug.Log(p.GetReport());
```

```
FlowKit  RunCount=1  Steps=3  Stages=3
  阶段 0
    Source                          0.002 ms  读[]  写[Raw]
  阶段 1
    Summer                          0.004 ms  读[Raw]  写[Total]
```

## 自己验证

```bash
dotnet run --project tests/FlowKit.Tests/FlowKit.Tests.csproj
```

11 个用例，覆盖链式、乱序注册、环、缺失、重复产出、空槽、越权写入、生命周期、多实例、实例复用、报告。

## 版本

当前 `0.1.0`。1.0 之前 API 可能变，破坏性改动会写进 `CHANGELOG.md`。

## License

MIT
