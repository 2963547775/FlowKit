using System;
using System.Collections.Generic;

namespace FlowKit.Tests
{
    /// <summary>
    /// 测试用的槽。放在这里只是为了让用例能共用；
    /// 真实项目里槽由各自的产出者文件定义。
    /// </summary>
    internal static class Slots
    {
        public static readonly Slot<List<int>> Numbers = new Slot<List<int>>("Numbers");
        public static readonly Slot<List<int>> Doubled = new Slot<List<int>>("Doubled");
        public static readonly Slot<int> Total = new Slot<int>("Total");
        public static readonly Slot<string> Text = new Slot<string>("Text");
    }

    // ===================== 正常步骤 =====================

    internal sealed class NumberSource : StepBase
    {
        private readonly int _offset;
        public int SetupCount;
        public int RunCount;
        public int TeardownCount;

        public NumberSource(int offset = 0) { _offset = offset; }

        protected override void Declare() => Produce(Slots.Numbers);

        protected override void Setup() => SetupCount++;

        protected override void Run()
        {
            RunCount++;
            Emit(Slots.Numbers, new List<int> { 1 + _offset, 2 + _offset, 3 + _offset });
        }

        protected override void Teardown() => TeardownCount++;
    }

    internal sealed class Doubler : StepBase
    {
        private List<int> _in;
        public int RunCount;

        protected override void Declare()
        {
            Consume(Slots.Numbers, v => _in = v);
            Produce(Slots.Doubled);
        }

        protected override void Run()
        {
            RunCount++;
            var outList = new List<int>(_in.Count);
            for (int i = 0; i < _in.Count; i++) outList.Add(_in[i] * 2);
            Emit(Slots.Doubled, outList);
        }
    }

    internal sealed class Summer : StepBase
    {
        private List<int> _in;

        protected override void Declare()
        {
            Consume(Slots.Doubled, v => _in = v);
            Produce(Slots.Total);
        }

        protected override void Run()
        {
            int sum = 0;
            for (int i = 0; i < _in.Count; i++) sum += _in[i];
            Emit(Slots.Total, sum);
        }
    }

    // ===================== 异常场景步骤 =====================

    internal sealed class SilentSource : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override void Run() { /* 故意不 Emit */ }
    }

    /// <summary>只在第一轮写值，之后故意不写。用来验证上一轮的残留不会被当成本轮的值。</summary>
    internal sealed class OnceSource : StepBase
    {
        private int _n;

        protected override void Declare() => Produce(Slots.Numbers);

        protected override void Run()
        {
            _n++;
            if (_n == 1) Emit(Slots.Numbers, new List<int> { 1, 2, 3 });
        }
    }

    internal sealed class NeedsNumbers : StepBase
    {
        private List<int> _in;
        protected override void Declare()
        {
            Consume(Slots.Numbers, v => _in = v);
            Produce(Slots.Total);
        }
        protected override void Run() => Emit(Slots.Total, _in.Count);
    }

    internal sealed class BadEmit : StepBase
    {
        protected override void Declare() { /* 什么都没声明 */ }
        protected override void Run() => Emit(Slots.Numbers, new List<int> { 9 });
    }

    internal sealed class OrphanConsumer : StepBase
    {
        protected override void Declare() => Consume(Slots.Text, _ => { });
        protected override void Run() { }
    }

    internal sealed class DuplicateA : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override void Run() => Emit(Slots.Numbers, new List<int> { 1 });
    }

    internal sealed class DuplicateB : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override void Run() => Emit(Slots.Numbers, new List<int> { 2 });
    }

    // 环：A 消费 B 的产出，B 消费 A 的产出
    internal sealed class CycleA : StepBase
    {
        protected override void Declare()
        {
            Consume(Slots.Text, _ => { });
            Produce(Slots.Numbers);
        }
        protected override void Run() => Emit(Slots.Numbers, new List<int> { 1 });
    }

    internal sealed class CycleB : StepBase
    {
        protected override void Declare()
        {
            Consume(Slots.Numbers, _ => { });
            Produce(Slots.Text);
        }
        protected override void Run() => Emit(Slots.Text, "x");
    }

    // ===================== 可选读 =====================

    /// <summary>可选读 Text：有就 1，没有就 0。写进 Total 方便断言。</summary>
    internal sealed class OptionalReader : StepBase
    {
        private Optional<string> _text;

        protected override void Declare()
        {
            Produce(Slots.Total);
            ConsumeOptional(Slots.Text, o => _text = o);
        }

        protected override void Run() => Emit(Slots.Total, _text.HasValue ? 1 : 0);
    }

    internal sealed class TextSource : StepBase
    {
        protected override void Declare() => Produce(Slots.Text);
        protected override void Run() => Emit(Slots.Text, "hi");
    }

    /// <summary>只在第一轮写 Text。</summary>
    internal sealed class OnceTextSource : StepBase
    {
        private int _n;

        protected override void Declare() => Produce(Slots.Text);

        protected override void Run()
        {
            _n++;
            if (_n == 1) Emit(Slots.Text, "hi");
        }
    }
}
