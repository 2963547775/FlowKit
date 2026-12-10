using System;
using System.Collections;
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

        /// <summary>
        /// ConsumeExternal 声明的外部依赖（全局槽）。**刻意不进 ConsumesList**：
        /// 那张表要参与"谁产谁消"校验、建边、排序，而全局槽在别的流程里，进图就会报
        /// MissingProducerException。这里只用于 Inspector 显示和 IsExternalRead 查询。
        /// </summary>
        internal readonly List<SlotBase> ExternalsList = new List<SlotBase>();

        internal readonly List<Action> Injectors = new List<Action>();

        private HashSet<SlotBase> _producedSet;
        private bool _declaring;

        public Pipeline Owner => _owner;

        /// <summary>上一次 Run 花了多少毫秒。报告与 Inspector 用。
        /// 跨片时它是"最后一片"的耗时，整步累计看 <see cref="TotalMillisecondsThisRound"/>。</summary>
        public double LastMilliseconds { get; internal set; }

        /// <summary>
        /// 本次进入 Run 还剩多少毫秒。**每次读都是实时值**，不是进入时的快照——
        /// 循环里反复读才能感觉到时间在流走。无限预算（同步运行）时是 +∞。
        /// </summary>
        public double RemainingMilliseconds =>
            _owner != null ? _owner.RemainingMillisecondsFor() : double.PositiveInfinity;

        /// <summary>本次进入的预算是否已经用完。步骤据此决定要不要 Suspend。</summary>
        public bool IsOverdue => RemainingMilliseconds <= 0d;

        /// <summary>本轮在这步挂起累计了几次。挂起频繁说明单片预算相对这一步太小。</summary>
        public int SuspendCount { get; internal set; }

        /// <summary>
        /// 本轮进入 Run 了几次。1 = 没被切开；大于 1 说明这步跨了片，
        /// 每一片都从上一次的 yield 后面接着跑。
        /// </summary>
        public int RunCountThisRound { get; internal set; }

        /// <summary>
        /// 本轮在这步上累计花了多少毫秒（所有片相加）。
        /// 跨片的步骤看这个，别用 <see cref="LastMilliseconds"/>——那里只是最后一片。
        /// </summary>
        public double TotalMillisecondsThisRound { get; internal set; }

        private bool _suspendRequested;
        private bool _suspendRejected;

        /// <summary>
        /// 这个步骤声明要读的**流程内**槽（按声明顺序）。外部想展示依赖关系时用。
        /// 不含 ConsumeExternal 声明的全局槽——那些看 <see cref="ReadsExternal"/>。
        /// </summary>
        public IReadOnlyList<SlotBase> Reads => ConsumesList;

        /// <summary>
        /// 这个步骤声明要读的**全局槽**（按声明顺序）。不参与排序、不校验产出者。
        /// </summary>
        public IReadOnlyList<SlotBase> ReadsExternal => ExternalsList;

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
            ExternalsList.Clear();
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

        /// <summary>
        /// 声明本步骤依赖一条**外部全局槽**（别的流程发布的）。每轮 Run 之前注入一次：
        /// 有值给 Some，没发布过给 None。
        ///
        /// 三点和 ConsumeOptional 一样、一点不同：
        /// 1. 一定不参与排序——全局没有"谁先跑"的保证，读到上一轮的值是正常状态；
        /// 2. 每轮都会调一次 inject，所以不会残留上一轮的值；
        /// 3. **不进 ConsumesList**，所以不参与"谁产谁消"校验（否则会报 MissingProducerException），
        ///    只记进 ExternalsList 供 Inspector 展示。
        ///
        /// 为什么要声明而不是在 Run 里直接 GlobalSlot.TryGet：后者能让依赖隐形，
        /// 面板上看不出这一步依赖地形，这个功能"让依赖可见"的目标就废了。
        /// </summary>
        protected void ConsumeExternal<T>(GlobalSlot<T> slot, Action<Optional<T>> inject)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (inject == null) throw new ArgumentNullException(nameof(inject));
            if (!_declaring)
                throw new FlowException($"{Name}.ConsumeExternal 只能在 Declare 内调用。");

            ExternalsList.Add(slot);
            Injectors.Add(() =>
            {
                if (FlowGlobals.TryRead(slot, out T v)) inject(Optional<T>.Some(v));
                else inject(Optional<T>.None);
            });
        }

        /// <summary>这个槽是不是用 ConsumeExternal 声明的全局槽。</summary>
        public bool IsExternalRead(SlotBase slot) => slot != null && ExternalsList.Contains(slot);

        // ===================== 运行期写值 =====================

        /// <summary>写入某个槽的值。只能写自己声明过的槽。</summary>
        protected void Emit<T>(Slot<T> slot, T value)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (_producedSet == null || !_producedSet.Contains(slot))
                throw new UndeclaredEmitException(Name, slot);

            // 挂起意味着"我还没做完"。此时交出去的值下游会当成本轮结果，等于半成品。
            // 这条只能拦下最直接的那种错，真正要靠作者把 Emit 放在完成路径上。
            if (_suspendRequested)
                throw new FlowException(
                    $"{Name}：Suspend 之后不允许 Emit。把 Emit 挪到真正完成的那一次再执行。");

            _owner.WriteSlot(slot, value);
        }

        /// <summary>读某个槽的值。只用于本步骤自己产出后又要在同一轮里用的场景。</summary>
        protected T ReadLocal<T>(Slot<T> slot) => _owner.ReadSlot(slot, this);

        // ===================== 全局槽 =====================

        /// <summary>
        /// 发布一条全局槽，或覆盖自己上次发布的。每轮都可以调，同一个写者重复发布是合法覆盖。
        ///
        /// 不需要 Produce 声明，也不受"每轮必须 Emit"约束：全局是发布一次、长期有效。
        ///
        /// 三条纪律（违反任何一条都会出现"偶发、无法复现"的故障）：
        /// 1. 只放在 Run 的**完成路径**上。分帧切点之前发布，下游会把半成品当成完整快照，而且不报错。
        /// 2. 值必须不可变：struct 或只读视图。不要发 List / Dictionary / 可变容器，那等于把内部状态交出去。
        /// 3. 要带内容版本号，让下游分辨"还是不是同一份"。版本号是**内容变更计数**，不是发布次数。
        ///
        /// 发布 null 视为撤销。
        /// </summary>
        protected void Publish<T>(GlobalSlot<T> slot, T value)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));

            // 挂起意味着"我还没做完"，此时交出去的值会被下游当成完整结果。
            if (_suspendRequested)
                throw new FlowException($"{Name}：Suspend 之后不允许 Publish。把 Publish 挪到真正完成的那一次再执行。");

            FlowGlobals.Publish(slot, value, this);
        }

        /// <summary>
        /// 提前撤销自己发布的某条全局槽。一般不用——Teardown 会自动撤。
        /// </summary>
        protected void Revoke<T>(GlobalSlot<T> slot)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            FlowGlobals.Revoke(slot, this);
        }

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

        /// <summary>
        /// 让出执行权，但本轮继续留着：游标停在步，下次 slice 从这一步重新进 Run，
        /// 你上次存下的进度就是它的起点。典型用法是循环里查 <see cref="IsOverdue"/> 然后调它。
        ///
        /// 三条规则：
        /// 1. 调完必须立刻 return——它不会中断当前方法，后面的代码照跑。
        /// 2. 挂起之后不允许 Emit（框架会抛）。进度存在字段里，成品等做完再交。
        /// 3. 同步运行（Run / RunAll）里没有"下一次"，请求会被忽略并置 SuspendWasRejected。
        /// </summary>
        protected void Suspend(string reason = null)
        {
            if (_suspendRequested || _suspendRejected) return;

            if (_owner == null || !_owner.TryRequestSuspend(reason, this))
            {
                _suspendRejected = true;
                return;
            }

            _suspendRequested = true;
        }

        /// <summary>
        /// 本轮被 AbortRun 放弃时调用。步骤要把自己存的游标、半成品清回起始态，
        /// 否则下一轮醒来会以为前半段已经做完，直接跳过。
        /// 默认空实现：没有游标的步骤不用管。
        /// </summary>
        protected virtual void OnSuspendAborted() { }

        // ===================== 生命周期 =====================

        /// <summary>装配一次。适合建长生命周期资源。</summary>
        protected virtual void Setup() { }

        /// <summary>
        /// 每次运行都调用。这里不应该建资源。
        ///
        /// 返回迭代器（用 <c>yield return null</c> 标注可切点）。框架负责 <c>MoveNext</c>：
        /// 切片预算用完时停在 yield 处，下一次切片从同一步接着 <c>MoveNext</c>，
        /// 不重跑方法开头、不重新注入槽。跨过 yield 的局部变量由编译器保存，不用手写游标。
        ///
        /// 不打算切片的步骤，末尾写一句 <c>yield break;</c> 即可，其余与普通方法无区别。
        /// </summary>
        protected abstract IEnumerator Run();

        /// <summary>销毁一次。资源在这里释放。</summary>
        protected virtual void Teardown() { }

        internal void InjectAll()
        {
            for (int i = 0; i < Injectors.Count; i++) Injectors[i]();
        }

        /// <summary>每次进入 Run 之前由 Pipeline 重置挂起相关的状态。</summary>
        internal void PrepareEntry()
        {
            _suspendRequested = false;
            _suspendRejected = false;
        }

        /// <summary>本次进入是否请求了挂起。读完由 Pipeline 清游标状态。</summary>
        internal bool TookSuspend => _suspendRequested;

        /// <summary>本次进入是否请求过挂起但被拒（同步运行）。</summary>
        internal bool SuspendRejected => _suspendRejected;

        internal void NotifySuspendAborted() => OnSuspendAborted();

        internal void SetupInternal() => Setup();

        /// <summary>开启一次运行，把迭代器交给 Pipeline 驱动。</summary>
        internal IEnumerator BeginRun() => Run();

        internal void TeardownInternal()
        {
            // 先撤牌，再释放。顺序反过来会留下一个窗口，让别的流程读到已经 Release 掉的句柄
            // （比如 GraphicsBuffer），表现是偶发崩溃或渲染残缺，而且崩溃点离原因很远。
            FlowGlobals.RevokeByOwner(this);
            Teardown();
        }
    }
}
