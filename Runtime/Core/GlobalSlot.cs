using System;

namespace FlowKit
{
    /// <summary>
    /// 跨流程共享的值位。
    ///
    /// 和 <see cref="Slot{T}"/> 一样靠 static readonly 字段当身份——引用相等就是同一个槽，
    /// 不需要注册，也不需要把生产者那条 Pipeline 的引用递给消费者。
    /// 但语义完全不同：Slot 是"本轮有效"（Pipeline.TryRead 判的是本轮写没写过），
    /// GlobalSlot 是"发布后长期有效，直到写者被 Teardown 或显式撤销"。
    ///
    /// 刻意做成独立类型，而不是给 Slot&lt;T&gt; 加一个 scope 开关：两种语义共用一个调用，
    /// 会出现"对方上一帧发布的、到你这轮读不到"这种最难查的 bug，编译器拦一下最省事。
    ///
    /// 读：<see cref="TryGet"/> / <see cref="Get"/>，只给非步骤代码用（宿主、Editor 工具、调试）。
    /// 步骤里请用 ConsumeExternal 声明依赖，否则依赖在 Inspector 上不可见。
    /// 写：只能通过 StepBase.Publish——只有那条路径能绑定 owner，也才能在 Teardown 时自动撤牌。
    /// </summary>
    public sealed class GlobalSlot<T> : SlotBase
    {
        public GlobalSlot(string name) : base(name) { }

        public override Type ValueType => typeof(T);

        /// <summary>有没有人发布过，且写者还活着。</summary>
        public bool HasValue
        {
            get
            {
                T ignored;
                return FlowGlobals.TryRead(this, out ignored);
            }
        }

        /// <summary>读。没人发布过时返回 false，value 是 default(T)。</summary>
        public bool TryGet(out T value) => FlowGlobals.TryRead(this, out value);

        /// <summary>
        /// 读，没有就抛。给"这一步必须有值"的场合用。
        /// 抛出来的信息刻意只指向两个最常见的原因：生产者不在链上、生产者还没跑过。
        /// </summary>
        public T Get()
        {
            if (FlowGlobals.TryRead(this, out T value)) return value;

            throw new FlowException(
                $"全局槽 \"{Name}\" 还没有人发布。生产者是不是不在链上，或者它还没跑过？");
        }
    }
}