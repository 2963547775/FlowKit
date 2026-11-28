namespace FlowKit
{
    /// <summary>
    /// 一个"可能有、也可能没有"的值。只用于 ConsumeOptional 的注入参数。
    ///
    /// 为什么要包一层而不是直接给 null：值类型（int / float / struct）没有 null，
    /// 用 0 当"没有"会和真值 0 混淆。HasValue 把"没有"和"恰好是默认值"分开。
    /// </summary>
    public readonly struct Optional<T>
    {
        private readonly T _value;

        /// <summary>有没有值。default(Optional&lt;T&gt;) 等价于"没有"。</summary>
        public bool HasValue { get; }

        public Optional(T value)
        {
            _value = value;
            HasValue = true;
        }

        /// <summary>有值时是那个值；没有时是 default(T)。想区分就先看 HasValue。</summary>
        public T Value => _value;

        public static Optional<T> None => default;

        public static Optional<T> Some(T value) => new Optional<T>(value);

        public T GetOrDefault(T fallback) => HasValue ? _value : fallback;

        public bool TryGet(out T value)
        {
            value = _value;
            return HasValue;
        }

        public override string ToString() => HasValue ? $"Some({_value})" : "None";
    }
}
