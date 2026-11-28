using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace FlowKit
{
    /// <summary>
    /// 一次完整运行的实例。只有三样东西：步骤表、值表、图。
    /// 不是单例，想开几套就 new 几套，互相不共享任何状态。
    ///
    /// 用法：Add → SetContext → Setup → Run → Dispose。
    /// </summary>
    public sealed class Pipeline : IDisposable
    {
        private readonly List<StepBase> _steps = new List<StepBase>();
        private readonly Dictionary<SlotBase, object> _values = new Dictionary<SlotBase, object>();
        private readonly Dictionary<SlotBase, StepBase> _producers = new Dictionary<SlotBase, StepBase>();

        private Graph _graph;
        private object _context;
        private bool _setupDone;

        public int RunCount { get; private set; }
        public IReadOnlyList<StepBase> Steps => _steps;
        public bool IsSetup => _setupDone;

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

            // 4. 各步骤装配，按排好的顺序
            for (int i = 0; i < _graph.Ordered.Count; i++)
                _graph.Ordered[i].SetupInternal();

            _setupDone = true;
            return this;
        }

        // ============================ 运行 ============================

        /// <summary>按阶段跑一遍。可以反复调用。</summary>
        public Pipeline Run()
        {
            if (!_setupDone) throw new FlowException("必须先 Setup 才能 Run。");

            var sw = new Stopwatch();
            for (int s = 0; s < _graph.Stages.Count; s++)
            {
                var stage = _graph.Stages[s];
                for (int i = 0; i < stage.Count; i++)
                {
                    var step = stage[i];
                    step.InjectAll();

                    sw.Restart();
                    step.RunInternal();
                    sw.Stop();
                    step.LastMilliseconds = sw.Elapsed.TotalMilliseconds;
                }
            }

            RunCount++;
            return this;
        }

        // ============================ 读结果 ============================

        /// <summary>外部读一个槽的值。用于流水线跑完之后取产物。</summary>
        public T Read<T>(Slot<T> slot)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (!_values.TryGetValue(slot, out var v))
                throw new FlowException($"槽 \"{slot.Name}\" 还没有值，Run 过吗？");
            return (T)v;
        }

        public bool TryRead<T>(Slot<T> slot, out T value)
        {
            if (slot != null && _values.TryGetValue(slot, out var v))
            {
                value = (T)v;
                return true;
            }
            value = default;
            return false;
        }

        public bool HasValue(SlotBase slot) => slot != null && _values.ContainsKey(slot);

        // ============================ 内部接口（给 StepBase 用） ============================

        internal void WriteSlot(SlotBase slot, object value)
        {
            _values[slot] = value;
        }

        internal T ReadSlot<T>(Slot<T> slot, StepBase reader)
        {
            if (!_values.TryGetValue(slot, out var v))
                throw new SlotValueMissingException(slot, reader.Name);
            return (T)v;
        }

        // ============================ 报告 ============================

        /// <summary>给人看的一页文本：分几个阶段、每步耗时、排布顺序。</summary>
        public string GetReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"FlowKit  RunCount={RunCount}  Steps={_steps.Count}  Stages={(_graph?.Stages.Count ?? 0)}");

            if (_graph == null)
            {
                sb.AppendLine("  （尚未 Setup）");
                return sb.ToString();
            }

            for (int s = 0; s < _graph.Stages.Count; s++)
            {
                sb.AppendLine($"  阶段 {s}");
                var stage = _graph.Stages[s];
                for (int i = 0; i < stage.Count; i++)
                {
                    var step = stage[i];
                    var reads = new List<string>();
                    for (int k = 0; k < step.ConsumesList.Count; k++) reads.Add(step.ConsumesList[k].Name);
                    var writes = new List<string>();
                    for (int k = 0; k < step.ProducesList.Count; k++) writes.Add(step.ProducesList[k].Name);

                    sb.AppendLine($"    {step.Name,-28} {step.LastMilliseconds,8:F3} ms  " +
                                  $"读[{string.Join(",", reads)}] 写[{string.Join(",", writes)}]");
                }
            }
            return sb.ToString();
        }

        // ============================ 销毁 ============================

        /// <summary>逆序 Teardown 并清空值表。之后可以再 Setup 重新开始。</summary>
        public void Dispose()
        {
            if (!_setupDone) return;

            for (int i = _graph.Ordered.Count - 1; i >= 0; i--)
            {
                _graph.Ordered[i].TeardownInternal();
                _graph.Ordered[i]._owner = null;
            }

            _values.Clear();
            _producers.Clear();
            _graph = null;
            _setupDone = false;
            RunCount = 0;
        }
    }
}
