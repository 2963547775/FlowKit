using System;
using System.Collections.Generic;

namespace FlowKit
{
    /// <summary>
    /// 一个步骤。生命周期分三段：Setup 一次、Run 多次、Teardown 一次。
    /// 依赖在 Declare 里声明，声明是纯记录，不碰数据。
    ///
    /// 标 [Serializable] 是为了让 Unity 的 [SerializeReference] 能在 Inspector 里
    /// 把步骤当对象引用保存下来。这个特性在 mscorlib 里，不引入引擎依赖。
    /// </summary>
    [Serializable]
    public abstract class StepBase
    {
        internal Pipeline _owner;

        internal readonly List<SlotBase> ProducesList = new List<SlotBase>();
        internal readonly List<SlotBase> ConsumesList = new List<SlotBase>();

        /// <summary>ConsumesList 里哪些是用 ConsumeOptional 声明的。不影响排序，只影响缺失检查。</summary>
        internal readonly HashSet<SlotBase> OptionalConsumes = new HashSet<SlotBase>();
        internal readonly List<Action> Injectors = new List<Action>();

        private HashSet<SlotBase> _producedSet;
        private bool _declaring;

        public Pipeline Owner => _owner;

        /// <summary>上一次 Run 花了多少毫秒。报告与 Inspector 用。</summary>
        public double LastMilliseconds { get; internal set; }

        /// <summary>这个步骤声明要读的槽（按声明顺序）。外部想展示依赖关系时用。</summary>
        public IReadOnlyList<SlotBase> Reads => ConsumesList;

        /// <summary>这个步骤声明要写的槽（按声明顺序）。</summary>
        public IReadOnlyList<SlotBase> Writes => ProducesList;

        /// <summary>报告里显示的名字，默认是类名。</summary>
        public virtual string Name => GetType().Name;

        /// <summary>
        /// 编辑器里改这个步骤的参数后，是否立即重算（这一步 + 它的下游）。
        /// 由步骤自己决定：要边调边看效果就打开；跑一次很贵就关掉，手动点按钮。
        /// </summary>
        public bool livePreview;

        /// <summary>
        /// 局部重算前要不要整条重建。
        /// Setup 里按参数建了资源（材质、按尺寸分配的缓冲）的步骤必须打开——
        /// 只重跑 Run 碰不到那些资源，光改参数看不出变化。
        /// </summary>
        public bool rebuildOnPreview;

        // ===================== 声明 =====================

        internal void BeginDeclare(Pipeline owner)
        {
            _owner = owner;
            ProducesList.Clear();
            ConsumesList.Clear();
            OptionalConsumes.Clear();
            Injectors.Clear();
            _producedSet = new HashSet<SlotBase>();
            _declaring = true;
        }

        internal void DoDeclare() => Declare();

        internal void EndDeclare() => _declaring = false;

        /// <summary>
        /// 只在 Pipeline.Setup 里被调用一次。这里只登记产出与消费，不要读数据、不要建资源。
        /// </summary>
        protected abstract void Declare();

        /// <summary>声明本步骤产出某个槽。</summary>
        protected void Produce(SlotBase slot)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (!_declaring)
                throw new FlowException($"{Name}.Produce 只能在 Declare 内调用。");

            ProducesList.Add(slot);
            _producedSet.Add(slot);
        }

        /// <summary>
        /// 声明本步骤消费某个槽。每次 Run 之前，Pipeline 会先读出槽里的值再调用 bind。
        /// 槽的类型和 bind 的参数类型由泛型参数保证一致。
        /// </summary>
        protected void Consume<T>(Slot<T> slot, Action<T> bind)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (bind == null) throw new ArgumentNullException(nameof(bind));
            if (!_declaring)
                throw new FlowException($"{Name}.Consume 只能在 Declare 内调用。");

            ConsumesList.Add(slot);
            Injectors.Add(() => bind(_owner.ReadSlot(slot, this)));
        }

        /// <summary>
        /// 声明本步骤「可能消费」某个槽：允许全图没有任何步骤产出它，也允许某一轮没人写它。
        ///
        /// 每轮注入时一定会调用一次 inject——有值给 Some，没有给 None。
        /// 「一定会调用」很关键：所以 bind 里做赋值，不会留下上一轮的值。
        ///
        /// 代价：optional 槽不参与排序。即使真有生产者，也不保证它在你之前跑，
        /// 你可能读到 None。需要顺序就用 Consume，不要用它。
        /// </summary>
        protected void ConsumeOptional<T>(Slot<T> slot, Action<Optional<T>> inject)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (inject == null) throw new ArgumentNullException(nameof(inject));
            if (!_declaring)
                throw new FlowException($"{Name}.ConsumeOptional 只能在 Declare 内调用。");

            ConsumesList.Add(slot);
            OptionalConsumes.Add(slot);
            Injectors.Add(() =>
            {
                if (_owner.TryRead(slot, out var v)) inject(Optional<T>.Some(v));
                else inject(Optional<T>.None);
            });
        }

        /// <summary>这个槽是不是用 ConsumeOptional 声明的（不要求产出者、不参与排序）。</summary>
        public bool IsOptionalRead(SlotBase slot) => slot != null && OptionalConsumes.Contains(slot);

        // ===================== 运行期写值 =====================

        /// <summary>写入某个槽的值。只能写自己声明过的槽。</summary>
        protected void Emit<T>(Slot<T> slot, T value)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (_producedSet == null || !_producedSet.Contains(slot))
                throw new UndeclaredEmitException(Name, slot);

            _owner.WriteSlot(slot, value);
        }

        /// <summary>读某个槽的值。只用于本步骤自己产出后又要在同一轮里用的场景。</summary>
        protected T ReadLocal<T>(Slot<T> slot) => _owner.ReadSlot(slot, this);

        // ===================== 流程控制 =====================

        /// <summary>
        /// 本轮到此为止：本步骤之后的所有步骤都不跑，槽保留上一轮的值。
        /// 在 Run 里调用，跑完本步骤后由 Pipeline 执行。
        ///
        /// 典型用法：本步骤就是"判断这次有没有活"的那一环，没活直接调它，
        /// 下游不必各自写早退逻辑。
        ///
        /// 不报错。但若剩余步骤还有必需消费的槽此刻没有值（比如第一轮），
        /// 请求会被忽略，流程照常跑完——否则下游只会读到空值。
        /// </summary>
        protected void SkipRound(string reason = null)
        {
            _owner?.RequestFlow(StepFlow.SkipRound, reason, this);
        }

        /// <summary>
        /// 本轮到此为止，并且让连续运行挂起，直到外部调 PipelineHost.RequestUpdate()。
        /// 适合"跑完一批就彻底停，等外部事件再唤醒"的场景。
        /// 忘记唤醒的表现是流程不动，排查时先看这个。
        /// </summary>
        protected void HaltUntilUpdate(string reason = null)
        {
            _owner?.RequestFlow(StepFlow.Stop, reason, this);
        }

        // ===================== 生命周期 =====================

        /// <summary>装配一次。适合建长生命周期资源。</summary>
        protected virtual void Setup() { }

        /// <summary>每次运行都调用。这里不应该建资源。</summary>
        protected abstract void Run();

        /// <summary>销毁一次。资源在这里释放。</summary>
        protected virtual void Teardown() { }

        internal void InjectAll()
        {
            for (int i = 0; i < Injectors.Count; i++) Injectors[i]();
        }

        internal void SetupInternal() => Setup();

        internal void RunInternal() => Run();

        internal void TeardownInternal() => Teardown();
    }
}
