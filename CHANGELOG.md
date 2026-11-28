# Changelog

格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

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
