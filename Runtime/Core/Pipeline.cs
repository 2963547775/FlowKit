using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace FlowKit
{
    /// <summary>
    /// 一次完整运行的实例。只有三样东西：步骤表、值表、图。
    /// 不是单例，想开几套就 new 几套，互相不共享任何状态。
    ///
    /// 两种跑法：
    ///   一口气跑完   Add → Setup → Run
    ///   分多帧跑     Add → Setup → BeginRun → 每帧 RunStages(n)，直到 IsRunComplete
    /// </summary>
    public sealed class Pipeline : IDisposable
    {
        private readonly List<StepBase> _steps = new List<StepBase>();
        private readonly Dictionary<SlotBase, object> _values = new Dictionary<SlotBase, object>();
        private readonly Dictionary<SlotBase, StepBase> _producers = new Dictionary<SlotBase, StepBase>();
        private readonly Stopwatch _sw = new Stopwatch();

        /// <summary>
        /// 本轮已经被写入过的槽。每轮 BeginRun 清空。
        /// 用途：区分"这一轮真的产出了"和"上一轮的残留"。
        /// 没有这个集合，第二轮里某个生产者没 Emit 时，消费者会静默读到上一轮的值。
        /// </summary>
        private readonly HashSet<SlotBase> _writtenThisRun = new HashSet<SlotBase>();

        /// <summary>Setup 后出现的阶段只读视图。给 Inspector 用，避免每帧新建列表。</summary>
        private IReadOnlyList<IReadOnlyList<StepBase>> _stageViews;

        private Graph _graph;
        private object _context;
        private bool _setupDone;

        /// <summary>最近一次运行中抛出的异常。开始新一轮会清空。</summary>
        private Exception _runError;

        /// <summary>本轮是否已开始且尚未跑完。</summary>
        private bool _running;

        /// <summary>本轮下一个要跑的阶段下标；跑完时等于 StageCount。</summary>
        private int _cursor;

        /// <summary>当前阶段内下一个要跑的步骤下标。挂起时就是"接下来从这一步继续"。</summary>
        private int _cursorStep;

        /// <summary>上一片停在哪个步骤身上（请求了 Suspend 或预算用完的那一步）。null = 不在步骤中途。</summary>
        private StepBase _suspendedStep;

        /// <summary>
        /// 半途那一步的迭代器。只在这一步跑完 / 被放弃 / 本轮重置时释放。
        /// 同一时刻只有一个步骤在半途（游标是单值），所以一个字段够。
        /// </summary>
        private IEnumerator _stepIterator;

        /// <summary>同一份预算，换成 Stopwatch 的 tick，驱动循环里用整数比较（比 TimeSpan 便宜 8 ns）。</summary>
        private long _sliceBudgetTicks;

        /// <summary>本片开始的 tick 时间戳。</summary>
        private long _sliceStartTicks;

        /// <summary>本片的预算（毫秒），0 = 不限。与 _sliceBudgetTicks 同源，给 Inspector 显示。</summary>
        private double _sliceBudgetMs;

        /// <summary>上一片实际用了多少毫秒。</summary>
        private double _lastSliceMs;

        /// <summary>tick → 毫秒的换算系数，避免每次检查都做除法以外的工作。</summary>
        private static readonly double TicksPerMillisecond = Stopwatch.Frequency / 1000.0;

        /// <summary>本次进入的步骤是否请求了挂起。与 _flowRequest 分开：挂起不是"结束本轮"。</summary>
        private bool _suspendRequested;

        private string _suspendReason;

        /// <summary>本轮收到的流程请求，由步骤在 Run 里发起。一轮内以第一个为准。</summary>
        private StepFlow _flowRequest;

        /// <summary>最近一次流程请求的原因文本，给 Inspector 显示。</summary>
        private string _flowReason;

        /// <summary>最近一次真正生效的流程请求（被忽略的跳过不算）。</summary>
        private StepFlow _flowUsed;

        /// <summary>本轮是否由步骤请求提前结束（跳过或挂起）。</summary>
        private bool _roundSkipped;

        /// <summary>上一次跳过请求是否因为下游还没有值而被忽略。</summary>
        private bool _skipRejected;

        /// <summary>本轮是否已因流程请求结束（不再继续跑剩余步骤）。</summary>
        private bool _endedByFlow;

        /// <summary>本轮是否收到了 Stop 请求，等宿主取走。</summary>
        private bool _stopRequested;

        public int RunCount { get; private set; }
        public IReadOnlyList<StepBase> Steps => _steps;
        public bool IsSetup => _setupDone;

        /// <summary>本轮已跑了几个步骤（跨帧累加，BeginRun 归零）。</summary>
        public int StepsDoneThisRound { get; private set; }

        /// <summary>本轮已跑完几个阶段（跨帧累加，BeginRun 归零）。</summary>
        public int StagesDoneThisRound { get; private set; }

        /// <summary>
        /// 本轮被切成了几片（BeginRun 归零，每次 Pump +1）。
        /// 1 = 一口气跑完，没跨帧；大于 1 说明本轮跨了帧。
        /// </summary>
        public int SlicesThisRound { get; private set; }

        /// <summary>本片的时间预算（毫秒）。0 表示不限预算（同步跑）。</summary>
        public double SliceBudgetMilliseconds => _sliceBudgetMs;

        /// <summary>上一片实际用了多少毫秒（含步骤之间的空转，不含本片之外的时间）。</summary>
        public double LastSliceMilliseconds => _lastSliceMs;

        /// <summary>当前片已经过去多少毫秒。不限预算时也照常累计，给进度条用。</summary>
        public double SliceElapsedMilliseconds =>
            _sliceStartTicks == 0L ? 0d : (Stopwatch.GetTimestamp() - _sliceStartTicks) / TicksPerMillisecond;

        /// <summary>本轮已被步骤请求提前结束（跳过或挂起）。</summary>
        public bool LastRoundSkipped => _roundSkipped;

        /// <summary>上一次跳过请求因为下游还没有值被忽略了。用来提示"跳早了"。</summary>
        public bool SkipWasRejected => _skipRejected;

        /// <summary>最近一次生效的流程请求。</summary>
        public StepFlow LastFlow => _flowUsed;

        /// <summary>最近一次流程请求的原因文本（步骤里传的那句）。</summary>
        public string LastFlowReason => _flowReason;

        /// <summary>本轮是否正在进行（可能在等下一帧续跑）。</summary>
        public bool IsMidRound => _running;

        /// <summary>
        /// 当前挂在哪个步骤身上（该步骤在 Run 里请求了 Suspend，本轮还没跑完）。
        /// 不在步骤中途时为 null。
        /// </summary>
        public StepBase SuspendedStep => _suspendedStep;

        /// <summary>这次挂起的原因（步骤传给 Suspend 的字符串，没传就是步骤名）。</summary>
        public string SuspendedReason { get; private set; }

        /// <summary>有步骤请求过挂起，但当时是同步运行（无限预算），请求被忽略。</summary>
        public bool SuspendWasRejected { get; private set; }

        /// <summary>接下来要跑的步骤；本轮已结束时为 null。挂起时给 Inspector 显示"停在哪"。</summary>
        public StepBase NextStep
        {
            get
            {
                if (_graph == null || _cursor >= _graph.Stages.Count) return null;
                var stage = _graph.Stages[_cursor];
                return _cursorStep < stage.Count ? stage[_cursorStep] : null;
            }
        }

        /// <summary>取走"本轮请求挂起"的标记。宿主在推进完一次后调用。</summary>
        public bool TakeStopRequest()
        {
            if (!_stopRequested) return false;
            _stopRequested = false;
            return true;
        }

        /// <summary>最近一次运行的异常；本轮正常跑完或还没跑过时为 null。</summary>
        public Exception RunError => _runError;

        public bool HasRunError => _runError != null;

        /// <summary>
        /// 上一次运行是否只重算了局部（RunFrom）。
        /// 报告与 Inspector 用来区分"整轮跑完"和"只更新了受影响的那几步"。
        /// </summary>
        public bool LastRunWasPartial { get; private set; }

        // ============================ 分帧状态 ============================

        /// <summary>共分几个阶段。Setup 之后才有值。</summary>
        public int StageCount => _graph?.Stages.Count ?? 0;

        /// <summary>
        /// 阶段划分（按执行顺序，外层下标就是阶段号）。Setup 之前是空列表。
        /// 同阶段内的步骤彼此没有依赖，可以并行；框架本身不并行，但展示时能看出层次。
        /// </summary>
        public IReadOnlyList<IReadOnlyList<StepBase>> Stages =>
            _stageViews ?? (IReadOnlyList<IReadOnlyList<StepBase>>)Array.Empty<IReadOnlyList<StepBase>>();

        /// <summary>本轮下一个要跑的阶段下标。</summary>
        public int CurrentStage => _cursor;

        /// <summary>本轮已开始、还没跑完。</summary>
        public bool IsRunning => _running;

        /// <summary>本轮是否已完整跑完。</summary>
        public bool IsRunComplete => StageCount > 0 && _cursor >= StageCount && !_running;

        /// <summary>本轮进度 0~1，给进度条用。按步骤数算，挂起在中途时也能看出走到了哪。</summary>
        public float Progress
        {
            get
            {
                int total = _graph?.Ordered.Count ?? 0;
                if (total == 0) return 0f;
                float p = (float)StepsDoneThisRound / total;
                return p > 1f ? 1f : p;
            }
        }

        // ============================ 装配 ============================

        /// <summary>加入一个步骤。Setup 之后再调用会抛异常。</summary>
        public Pipeline Add(StepBase step)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            if (_setupDone) throw new FlowException("Setup 之后不能再 Add 步骤。");
            if (_steps.Contains(step)) throw new FlowException($"步骤 {step.Name} 已经加入过了。");
            if (step._owner != null && step._owner != this)
                throw new FlowException($"步骤 {step.Name} 已属于另一条 Pipeline，步骤实例不能跨 Pipeline 复用。");

            _steps.Add(step);
            return this;
        }

        /// <summary>设置上下文。步骤通过 GetContext&lt;T&gt; 取用，框架不解释它的内容。</summary>
        public Pipeline SetContext(object context)
        {
            _context = context;
            return this;
        }

        public T GetContext<T>() where T : class => _context as T;

        /// <summary>
        /// 声明全部依赖、排图、做校验，然后让每个步骤各跑一次 Setup。
        /// 任何一项校验不通过都在这里立刻抛异常，不会拖到 Run。
        /// </summary>
        public Pipeline Setup()
        {
            if (_setupDone) throw new FlowException("Pipeline 已经 Setup 过了。要重建请先 Dispose。");
            if (_steps.Count == 0) throw new FlowException("没有加入任何步骤。");

            // 1. 声明
            for (int i = 0; i < _steps.Count; i++)
            {
                _steps[i].BeginDeclare(this);
                _steps[i].DoDeclare();
                _steps[i].EndDeclare();
            }

            // 2. 收产出者
            _producers.Clear();
            for (int i = 0; i < _steps.Count; i++)
            {
                var s = _steps[i];
                for (int k = 0; k < s.ProducesList.Count; k++)
                {
                    var slot = s.ProducesList[k];
                    if (_producers.TryGetValue(slot, out var old))
                        throw new DuplicateProducerException(slot, old.Name, s.Name);
                    _producers[slot] = s;
                }
            }

            // 3. 排图（内部完成缺失检查、环检测、分阶段）
            _graph = Graph.Build(_steps, _producers);

            // 给外部（Inspector、自定义 UI）一个只读的阶段视图
            var views = new List<IReadOnlyList<StepBase>>(_graph.Stages.Count);
            for (int i = 0; i < _graph.Stages.Count; i++) views.Add(_graph.Stages[i]);
            _stageViews = views;

            // 4. 各步骤装配，按排好的顺序
            for (int i = 0; i < _graph.Ordered.Count; i++)
                _graph.Ordered[i].SetupInternal();

            _setupDone = true;
            _running = false;
            ResetRoundState();
            _writtenThisRun.Clear();
            return this;
        }

        // ============================ 运行：一口气 ============================

        /// <summary>整条流程跑一遍。可以反复调用。</summary>
        public Pipeline Run()
        {
            BeginRun();
            RunStages(StageCount);
            return this;
        }

        // ============================ 运行：分帧 ============================

        /// <summary>开始新一轮。分帧跑之前必须先调这个。</summary>
        public Pipeline BeginRun()
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");
            if (_running) throw new FlowException("本轮还没跑完。要放弃本轮请先 AbortRun()。");

            _running = true;
            _writtenThisRun.Clear();
            _runError = null;
            LastRunWasPartial = false;
            ResetRoundState();
            StepStarted?.Invoke(null);
            return this;
        }

        /// <summary>把本轮的执行状态清干净。BeginRun 与 Setup 共用。</summary>
        private void ResetRoundState()
        {
            _cursor = 0;
            _cursorStep = 0;
            _suspendedStep = null;
            DisposeStepIterator();
            SuspendedReason = null;
            _suspendRequested = false;
            _suspendReason = null;
            _sliceBudgetTicks = 0L;
            _sliceStartTicks = 0L;
            _sliceBudgetMs = 0d;
            _lastSliceMs = 0d;
            SuspendWasRejected = false;
            _flowRequest = StepFlow.Continue;
            _flowReason = null;
            _flowUsed = StepFlow.Continue;
            _roundSkipped = false;
            _skipRejected = false;
            _endedByFlow = false;
            _stopRequested = false;
            StepsDoneThisRound = 0;
            StagesDoneThisRound = 0;
            SlicesThisRound = 0;

            // 挂起次数、进入次数、累计耗时都是"本轮"的统计口径，新的一轮从 0 开始。
            for (int i = 0; i < _steps.Count; i++)
            {
                _steps[i].SuspendCount = 0;
                _steps[i].RunCountThisRound = 0;
                _steps[i].TotalMillisecondsThisRound = 0d;
            }
        }

        /// <summary>
        /// 往下跑至多 count 个阶段，返回这一帧实际跑了几个。
        /// 阶段是分帧的最小单位：同一阶段里的步骤互不依赖，可以同帧一起跑完。
        /// 若还没 BeginRun 会自动开始本轮；跑到最后一个阶段后本轮自动结束。
        /// </summary>
        public int RunStages(int count)
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");
            if (!_running) BeginRun();
            if (count <= 0) return 0;

            int before = StagesDoneThisRound;
            bool suspended;
            Pump(0, count, out suspended);
            return StagesDoneThisRound - before;
        }

        /// <summary>
        /// 按时间预算往下跑。每跑完一个步骤检查一次累计耗时，超了就停下把游标留在原处，
        /// 下次调用从同一个步骤继续，直到本轮跑完。
        ///
        /// 预算的粒度默认是步骤：已经开始的步骤一定跑完。步骤若在 Run 里自查
        /// <see cref="StepBase.IsOverdue"/> 并调用 <see cref="StepBase.Suspend"/>，
        /// 切点就能下沉到步骤内部——游标留在这一步，下次从同一步重新进 Run，
        /// 进度由步骤自己保存。
        ///
        /// budgetMs &lt;= 0 表示不限预算，本轮跑完为止（此时步骤拿到的剩余时间是 +∞，挂起请求会被忽略）。
        /// </summary>
        public SliceResult RunSlice(double budgetMs)
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");
            if (!_running) BeginRun();

            if (_runError != null)
            {
                _running = false;
                return SliceResult.Failed;
            }

            bool suspended;
            bool done;
            try
            {
                done = Pump(budgetMs, 0, out suspended);
            }
            catch (Exception)
            {
                // 异常已经记进 _runError 并把 _running 清掉了，这里只负责转成结果码，
                // 免得每帧调用方（编辑器 tick）被同一个异常反复打断。
                _running = false;
                return SliceResult.Failed;
            }

            return done ? SliceResult.Completed : SliceResult.Suspended;
        }

        /// <summary>往下跑 1 个阶段。本轮已跑完时返回 false，不会自动开启新一轮——
        /// 想再跑一遍请显式调 BeginRun。</summary>
        public bool RunNextStage()
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");
            if (IsRunComplete) return false;
            return RunStages(1) > 0;
        }

        /// <summary>
        /// 执行器。maxStages &lt;= 0 表示不限阶段数；budgetMs &lt;= 0 表示不限预算。
        /// 返回本轮是否真的结束了。
        ///
        /// 这一层只管计时与片数统计，调度逻辑在 <see cref="PumpCore"/>。
        /// </summary>
        private bool Pump(double budgetMs, int maxStages, out bool suspended)
        {
            bool timed = budgetMs > 0;
            _sliceBudgetMs = timed ? budgetMs : 0d;
            _sliceBudgetTicks = timed ? (long)(budgetMs * TicksPerMillisecond) : 0L;
            _sliceStartTicks = Stopwatch.GetTimestamp();
            SlicesThisRound++;

            try
            {
                return PumpCore(maxStages, out suspended);
            }
            finally
            {
                // 抛异常时也要留数：Inspector 靠它看出"这一片炸了"。
                _lastSliceMs = (Stopwatch.GetTimestamp() - _sliceStartTicks) / TicksPerMillisecond;
            }
        }

        /// <summary>真正的推进循环。时间基准由 <see cref="Pump"/> 设好。</summary>
        private bool PumpCore(int maxStages, out bool suspended)
        {
            suspended = false;

            bool timed = _sliceBudgetTicks > 0L;

            int stepsThisPump = 0;
            int stagesThisPump = 0;

            while (!_endedByFlow && _cursor < StageCount)
            {
                var stage = _graph.Stages[_cursor];

                // 本阶段跑完了，进下一个阶段
                if (_cursorStep >= stage.Count)
                {
                    _cursorStep = 0;
                    _cursor++;
                    StagesDoneThisRound++;
                    stagesThisPump++;

                    // 已经到末尾就别再被 maxStages 拦住，直接去收尾。
                    // 少了这一句，Run() 传 maxStages = StageCount 时，最后一个阶段的推进
                    // 恰好等于上限，于是提前 return，收尾没做：游标到头、进度 100%，
                    // 但本轮一直是"进行中"，下次 Run 直接抛"本轮还没跑完"。
                    if (_cursor >= StageCount) break;

                    if (maxStages > 0 && stagesThisPump >= maxStages)
                        return false;

                    continue;
                }

                // 预算用尽：至少跑完第一个步骤，避免预算过小导致原地不动
                if (timed && stepsThisPump > 0 && ElapsedSliceTicks() >= _sliceBudgetTicks)
                {
                    suspended = true;
                    return false;
                }

                // 每片的第一步一定放行（stepsThisPump == 0 时跳过上面那次判断），
                // 所以"预算再小也不会原地不动"这条老保证仍然成立。
                if (RunOneStep(stage[_cursorStep]))
                {
                    // 步骤让出了执行权：游标不动，本轮继续留着，等下一次 slice。
                    suspended = true;
                    return false;
                }

                stepsThisPump++;

                if (_flowRequest != StepFlow.Continue) ApplyFlowRequest();
            }

            if (_endedByFlow || _cursor >= StageCount)
            {
                CompleteRun();
                return true;
            }

            return false;
        }

        /// <summary>本片已经过去多少 tick。无限预算时返回 0。</summary>
        private long ElapsedSliceTicks() =>
            _sliceBudgetTicks <= 0L ? 0L : Stopwatch.GetTimestamp() - _sliceStartTicks;

        /// <summary>
        /// 跑一个步骤。返回 true 表示停在它中途——本轮没结束，游标留在原地，
        /// 下一次 slice 从同一个迭代器接着 MoveNext。
        ///
        /// 重入口不重新注入槽、也不重新调 Run：槽引用还在步骤字段上，重读一遍没有新信息；
        /// 迭代器停在上次的 yield 处，重调 Run 等于从头来。
        /// </summary>
        private bool RunOneStep(StepBase step)
        {
            bool resuming = ReferenceEquals(step, _suspendedStep);

            if (!resuming)
            {
                DisposeStepIterator();
                step.InjectAll();

                _stepIterator = step.BeginRun();
                if (_stepIterator == null)
                    throw new FlowException(
                        $"{step.Name}：Run 返回了 null。迭代器方法至少要有一句 yield break。");
            }

            // 挂起标记按"每次进入"重置；跨片残留会让下一次正常跑完的步骤被误判成挂起。
            _suspendRequested = false;
            _suspendReason = null;

            step.PrepareEntry();

            StepStarted?.Invoke(step);
            _sw.Restart();
            step.RunCountThisRound++;

            bool suspendedByBudget = false;
            try
            {
                while (_stepIterator.MoveNext())
                {
                    // 手工 Suspend 之后：停在这里，等价于"作者说这次就到这"。
                    if (step.TookSuspend) break;

                    if (_sliceBudgetTicks <= 0L) continue;                 // 无限预算，一口气跑完
                    if (ElapsedSliceTicks() < _sliceBudgetTicks) continue;

                    suspendedByBudget = true;
                    break;
                }
            }
            catch (Exception e)
            {
                // 记下失败原因并终止本轮。否则游标会卡在半路，
                // 外部只看到"进行中"，分不清是没跑完还是跑炸了。
                DisposeStepIterator();
                _runError = e;
                _running = false;
                throw;
            }
            finally
            {
                _sw.Stop();
                step.LastMilliseconds = _sw.Elapsed.TotalMilliseconds;
                step.TotalMillisecondsThisRound += step.LastMilliseconds;
                StepFinished?.Invoke(step);
            }

            if (step.SuspendRejected) SuspendWasRejected = true;

            if (step.TookSuspend || suspendedByBudget)
            {
                _suspendedStep = step;
                SuspendedReason = _suspendReason
                                  ?? (suspendedByBudget ? "切片预算用完" : step.Name);
                step.SuspendCount++;
                return true;
            }

            DisposeStepIterator();
            _suspendedStep = null;
            SuspendedReason = null;
            _cursorStep++;
            StepsDoneThisRound++;
            return false;
        }

        /// <summary>
        /// 释放半途步骤的迭代器。四处调用：跑完、AbortRun、收尾/重置、Teardown。
        /// 漏掉的后果是迭代器里的 finally 不跑（不崩溃，只是资源晚放），所以用例盯着这一条。
        /// </summary>
        private void DisposeStepIterator()
        {
            if (_stepIterator == null) return;

            (_stepIterator as IDisposable)?.Dispose();
            _stepIterator = null;
        }

        /// <summary>不限预算地把一个步骤跑到底，给局部重算用。</summary>
        private void RunStepToCompletion(StepBase step)
        {
            var iterator = step.BeginRun();
            if (iterator == null)
                throw new FlowException($"{step.Name}：Run 返回了 null。迭代器方法至少要有一句 yield break。");

            try
            {
                while (iterator.MoveNext()) { }
            }
            finally
            {
                (iterator as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// 处理步骤提出的流程请求。这里的"结束本轮"只置标记，
        /// 真正收尾交给 Pump 里的 CompleteRun。
        /// </summary>
        private void ApplyFlowRequest()
        {
            var flow = _flowRequest;
            _flowRequest = StepFlow.Continue;

            if (flow == StepFlow.SkipRound && !CanSkipRemaining())
            {
                // 下游必需读的槽从来没产出过（典型是第一次运行），跳过会让它们彻底没值。
                // 忽略这次请求，照常往下跑，并留个标记给 Inspector。
                _skipRejected = true;
                return;
            }

            _flowUsed = flow;
            _roundSkipped = true;
            _endedByFlow = true;

            if (flow == StepFlow.SkipRound) CarryForwardRemainingValues();

            if (flow == StepFlow.Stop) _stopRequested = true;
        }

        /// <summary>
        /// 跳过时把"下游那些还有旧值的槽"重新记成本轮已产出。
        /// 这样外部 Read / TryRead 看到的仍是上一轮的产物，和"槽保留上一轮的值"这个说法一致。
        /// 不这么做的话，被判为跳过的槽在本轮会从 _writtenThisRun 里消失，外部读一下就抛异常。
        /// </summary>
        private void CarryForwardRemainingValues()
        {
            if (_graph == null) return;

            for (int s = _cursor; s < _graph.Stages.Count; s++)
            {
                var stage = _graph.Stages[s];
                int start = s == _cursor ? _cursorStep : 0;

                for (int i = start; i < stage.Count; i++)
                {
                    var produces = stage[i].ProducesList;
                    for (int k = 0; k < produces.Count; k++)
                    {
                        var slot = produces[k];
                        if (_values.ContainsKey(slot)) _writtenThisRun.Add(slot);
                    }
                }
            }
        }

        /// <summary>
        /// 现在跳过，剩下的步骤会不会读到从来没产出过的槽。
        /// 判据是"这个槽有没有值"（跨轮算），不是"本轮写没写"——
        /// 用本轮判断的话，每一轮新开始下游都还没跑，跳过会被永远拒掉。
        /// </summary>
        private bool CanSkipRemaining()
        {
            if (_graph == null) return true;

            for (int s = _cursor; s < _graph.Stages.Count; s++)
            {
                var stage = _graph.Stages[s];
                int start = s == _cursor ? _cursorStep : 0;

                for (int i = start; i < stage.Count; i++)
                {
                    var step = stage[i];
                    for (int k = 0; k < step.ConsumesList.Count; k++)
                    {
                        var slot = step.ConsumesList[k];
                        if (step.OptionalConsumes.Contains(slot)) continue;
                        if (!_values.ContainsKey(slot)) return false;
                    }
                }
            }

            return true;
        }

        /// <summary>步骤在 Run 里发起的流程请求。一轮内只认第一个。</summary>
        internal void RequestFlow(StepFlow flow, string reason, StepBase by)
        {
            if (_flowRequest != StepFlow.Continue) return;
            _flowRequest = flow;
            _flowReason = string.IsNullOrEmpty(reason) ? (by != null ? by.Name : null) : reason;
        }

        /// <summary>
        /// 当前正在跑的步骤还剩多少毫秒。StepBase.RemainingMilliseconds 每次读都走这里，
        /// 所以它是**实时值**：步骤在循环里反复读，能感觉到预算被耗尽。
        /// 无限预算时返回 +∞。
        /// </summary>
        internal double RemainingMillisecondsFor()
        {
            if (_sliceBudgetTicks <= 0L) return double.PositiveInfinity;

            long left = _sliceBudgetTicks - (Stopwatch.GetTimestamp() - _sliceStartTicks);
            return left > 0L ? left / TicksPerMillisecond : 0d;
        }

        /// <summary>
        /// 步骤请求挂起。返回 false 表示当前不支持挂起：同步运行、无限预算、
        /// 或者本轮已经因为别的原因要结束了——这些情况下没有"下一次 slice"可去。
        /// </summary>
        internal bool TryRequestSuspend(string reason, StepBase by)
        {
            if (!_running) return false;
            if (_sliceBudgetTicks <= 0L) return false;
            if (_flowRequest != StepFlow.Continue) return false;
            if (_endedByFlow) return false;
            if (_suspendRequested) return false;

            _suspendRequested = true;
            _suspendReason = string.IsNullOrEmpty(reason) ? (by != null ? by.Name : null) : reason;
            return true;
        }

        /// <summary>放弃本轮，下次 BeginRun 从头开始。已写入的值会留到下一轮被覆盖。</summary>
        public Pipeline AbortRun()
        {
            // 半途那一步：迭代器要 Dispose（让它的 finally 有机会跑），
            // 它自己存的额外状态由 OnSuspendAborted 清。
            StepBase suspendedStep = _suspendedStep;
            _suspendedStep = null;
            DisposeStepIterator();
            suspendedStep?.NotifySuspendAborted();

            _running = false;
            _cursor = 0;
            _cursorStep = 0;
            _sliceBudgetTicks = 0L;
            _sliceStartTicks = 0L;
            _suspendRequested = false;
            _suspendReason = null;
            SuspendedReason = null;
            _endedByFlow = false;
            _flowRequest = StepFlow.Continue;
            return this;
        }

        // ============================ 运行：局部重算 ============================

        /// <summary>
        /// 这一步及其下游，按执行顺序返回。给 UI 展示"这次会重跑哪几步"。
        /// 可选读不建依赖边，所以可选消费者不在结果里。
        /// </summary>
        public IReadOnlyList<StepBase> CollectFrom(StepBase start)
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能计算重算范围。");
            if (start == null) throw new ArgumentNullException(nameof(start));
            if (!_steps.Contains(start))
                throw new FlowException($"步骤 {start.Name} 不在这条 Pipeline 里。");

            var affected = new HashSet<StepBase> { start };
            var queue = new Queue<StepBase>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                var s = queue.Dequeue();
                if (!_graph.Dependents.TryGetValue(s, out var ds)) continue;
                for (int i = 0; i < ds.Count; i++)
                {
                    if (affected.Add(ds[i])) queue.Enqueue(ds[i]);
                }
            }

            var list = new List<StepBase>(affected.Count);
            for (int i = 0; i < _graph.Ordered.Count; i++)
            {
                var s = _graph.Ordered[i];
                if (affected.Contains(s)) list.Add(s);
            }
            return list;
        }

        /// <summary>
        /// 只重算 start 及其下游。上游沿用上一次运行留在槽表里的值，不重跑。
        ///
        /// 前置条件：没参与重算的步骤，它的产出槽必须已经有值。否则直接抛——
        /// 把"从没跑过"当成"没变化"，下游只会读到空值，比报错更难查。
        ///
        /// 这是编辑器调参用的受控例外，不是运行期增量更新的通道（见开发规范 1.1）。
        /// </summary>
        public Pipeline RunFrom(StepBase start)
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");
            if (_running) throw new FlowException("本轮还没跑完。要放弃本轮请先 AbortRun()。");

            IReadOnlyList<StepBase> affected = CollectFrom(start);
            var affectedSet = new HashSet<StepBase>(affected);

            // 上游的值必须还在，否则局部重算没有意义。
            for (int i = 0; i < _graph.Ordered.Count; i++)
            {
                var s = _graph.Ordered[i];
                if (affectedSet.Contains(s)) continue;
                for (int k = 0; k < s.ProducesList.Count; k++)
                {
                    var slot = s.ProducesList[k];
                    if (!_writtenThisRun.Contains(slot))
                        throw new FlowException(
                            $"局部重算需要上游值，但槽 \"{slot.Name}\"（{s.Name} 产出）还没有值。先完整跑一次 Run()。");
                }
            }

            // 关键差别：不清 _writtenThisRun。被跳过的上游步骤靠上一轮的标记继续有效。
            _running = true;
            _runError = null;
            LastRunWasPartial = true;
            StepStarted?.Invoke(null);

            // 局部重算也要有干净的统计：它不走 ResetRoundState，否则 Inspector 会显示上一轮的数。
            SlicesThisRound = 0;
            _lastSliceMs = 0d;
            _sliceBudgetMs = 0d;
            for (int i = 0; i < _steps.Count; i++)
            {
                _steps[i].RunCountThisRound = 0;
                _steps[i].TotalMillisecondsThisRound = 0d;
            }

            for (int i = 0; i < affected.Count; i++)
            {
                var step = affected[i];
                step.InjectAll();

                StepStarted?.Invoke(step);
                step.RunCountThisRound++;
                _sw.Restart();
                try
                {
                    RunStepToCompletion(step);
                }
                catch (Exception e)
                {
                    _runError = e;
                    _running = false;
                    throw;
                }
                finally
                {
                    _sw.Stop();
                    step.LastMilliseconds = _sw.Elapsed.TotalMilliseconds;
                    step.TotalMillisecondsThisRound += step.LastMilliseconds;
                    StepFinished?.Invoke(step);
                }
            }

            _running = false;
            _cursor = StageCount;
            _cursorStep = 0;
            _endedByFlow = false;
            _flowRequest = StepFlow.Continue;
            RunCount++;
            RunCompleted?.Invoke();
            return this;
        }

        private void CompleteRun()
        {
            _running = false;
            _cursor = StageCount;
            _cursorStep = 0;
            RunCount++;
            RunCompleted?.Invoke();
        }

        // ============================ 钩子（给 Unity 层的 Profiler 用） ============================

        /// <summary>每步开始执行时触发；一轮开始时参数为 null。</summary>
        public event Action<StepBase> StepStarted;

        /// <summary>每步执行结束时触发，异常也会触发。</summary>
        public event Action<StepBase> StepFinished;

        /// <summary>整轮跑完时触发。</summary>
        public event Action RunCompleted;

        // ============================ 读结果 ============================

        /// <summary>
        /// 外部读一个槽的值。跑完之后取产物；分帧中途也能读已跑完阶段的值。
        /// 只认本轮写入过的槽——上一轮的残留会被当成"没有值"。
        /// </summary>
        public T Read<T>(Slot<T> slot)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (!_writtenThisRun.Contains(slot))
                throw new FlowException($"槽 \"{slot.Name}\" 在本轮没有产出，Run 过吗？产出者是否漏了 Emit？");
            return (T)_values[slot];
        }

        public bool TryRead<T>(Slot<T> slot, out T value)
        {
            if (slot != null && _writtenThisRun.Contains(slot))
            {
                value = (T)_values[slot];
                return true;
            }
            value = default;
            return false;
        }

        /// <summary>本**轮**是否产出过这个槽。上一轮的残留不算。</summary>
        public bool HasValue(SlotBase slot) => slot != null && _writtenThisRun.Contains(slot);

        // ============================ 内部接口（给 StepBase 用） ============================

        internal void WriteSlot(SlotBase slot, object value)
        {
            _values[slot] = value;
            _writtenThisRun.Add(slot);
        }

        internal T ReadSlot<T>(Slot<T> slot, StepBase reader)
        {
            if (!_writtenThisRun.Contains(slot))
                throw new SlotValueMissingException(slot, reader.Name);
            return (T)_values[slot];
        }

        // ============================ 报告 ============================

        /// <summary>给人看的一页文本：分几个阶段、每步耗时、排布顺序。</summary>
        public string GetReport()
        {
            var sb = new StringBuilder();
            sb.Append($"FlowKit  RunCount={RunCount}  Steps={_steps.Count}  Stages={StageCount}");

            if (_running) sb.Append($"  进行中 {_cursor}/{StageCount}");
            else if (IsRunComplete) sb.Append(LastRunWasPartial ? "  已完成（局部重算）" : "  已完成");
            if (_roundSkipped) sb.Append($"  本轮被请求提前结束（{_flowUsed}）");
            sb.AppendLine();

            if (_graph == null)
            {
                sb.AppendLine("  （尚未 Setup）");
                return sb.ToString();
            }

            for (int s = 0; s < _graph.Stages.Count; s++)
            {
                var mark = s < _cursor ? "✓" : (s == _cursor && _running ? "→" : " ");
                sb.AppendLine($"  {mark} 阶段 {s}");
                var stage = _graph.Stages[s];
                for (int i = 0; i < stage.Count; i++)
                {
                    var step = stage[i];
                    var reads = new List<string>();
                    for (int k = 0; k < step.ConsumesList.Count; k++)
                    {
                        var slot = step.ConsumesList[k];
                        // 可选读用 ? 标出来，跟必需读区分开
                        reads.Add(step.OptionalConsumes.Contains(slot) ? slot.Name + "?" : slot.Name);
                    }
                    var writes = new List<string>();
                    for (int k = 0; k < step.ProducesList.Count; k++) writes.Add(step.ProducesList[k].Name);

                    // 全局槽单独一组：它们不是图上的边，混在读[]里会让人以为有顺序保证
                    var externals = new List<string>();
                    for (int k = 0; k < step.ExternalsList.Count; k++) externals.Add(step.ExternalsList[k].Name);

                    var stepMark = _running && s == _cursor && i == _cursorStep ? "→" : " ";
                    // 累计耗时 + 片数：跨片的步骤光看单片会低估。片数 0 表示本轮没跑。
                    string slices = step.RunCountThisRound > 1 ? $" ×{step.RunCountThisRound}片" : "";
                    string externalText = externals.Count > 0 ? $" 外[{string.Join(",", externals)}]" : "";
                    sb.AppendLine($"    {stepMark} {step.Name,-28} {step.TotalMillisecondsThisRound,8:F3} ms{slices,-6}  " +
                                  $"读[{string.Join(",", reads)}]{externalText} 写[{string.Join(",", writes)}]");
                }
            }
            return sb.ToString();
        }

        // ============================ 销毁 ============================

        /// <summary>
        /// 逆序 Teardown 并清空值表。之后可以再 Setup 重新开始。
        /// 装配失败（Setup 抛异常）时也要调一次：那时没有 Teardown 可跑，但步骤
        /// 已经绑在本 Pipeline 上，必须解绑，否则这些实例永远加不进别的 Pipeline。
        /// </summary>
        public void Dispose()
        {
            if (!_setupDone)
            {
                // 半装配状态：没有 Teardown 可跑，只解绑
                DisposeStepIterator();
                for (int i = 0; i < _steps.Count; i++)
                {
                    // 照规定装配期不该发布全局槽，这里是防御：万一 Setup 里提前发了，
                    // 不撤就会永远留在注册表里，而且写者已经解绑，谁也撤不掉它。
                    FlowGlobals.RevokeByOwner(_steps[i]);
                    _steps[i]._owner = null;
                }
                _values.Clear();
                _writtenThisRun.Clear();
                _producers.Clear();
                _stageViews = null;
                return;
            }

            for (int i = _graph.Ordered.Count - 1; i >= 0; i--)
            {
                _graph.Ordered[i].TeardownInternal();
                _graph.Ordered[i]._owner = null;
            }

            _values.Clear();
            _writtenThisRun.Clear();
            _producers.Clear();
            _stageViews = null;
            _graph = null;
            _setupDone = false;
            _running = false;
            ResetRoundState();
            RunCount = 0;

            StepStarted = null;
            StepFinished = null;
            RunCompleted = null;
        }
    }
}
