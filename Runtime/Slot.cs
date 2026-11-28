using System;

namespace FlowKit
{
    /// <summary>
    /// 槽的非泛型部分。图里用它的实例作键，靠引用相等区分。
    /// 由产出者定义成 static readonly 字段，因此天然唯一、不需要注册表。
    /// </summary>
    public abstract class SlotBase
    {
        public string Name { get; }

        /// <summary>槽里装的具体类型，用于运行期断言。</summary>
        public abstract Type ValueType { get; }

        protected SlotBase(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("槽名不能为空", nameof(name));
            Name = name;
        }

        public override string ToString() => Name;
    }

    /// <summary>
    /// 一个带名字、带类型的值位。
    /// 使用者只写 <c>public static readonly Slot&lt;List&lt;float&gt;&gt; Heights = new("Heights");</c>，
    /// 声明产出/消费时传这个字段，类型不符编译期就过不去，不需要任何注册。
    /// </summary>
    public sealed class Slot<T> : SlotBase
    {
        public Slot(string name) : base(name) { }

        public override Type ValueType => typeof(T);
    }
}
