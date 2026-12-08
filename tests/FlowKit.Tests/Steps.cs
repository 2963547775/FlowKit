using System;
using System.Collections.Generic;
using System.Collections;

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

        protected override IEnumerator Run()
        {
            RunCount++;
            Emit(Slots.Numbers, new List<int> { 1 + _offset, 2 + _offset, 3 + _offset });
            yield break;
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

        protected override IEnumerator Run()
        {
            RunCount++;
            var outList = new List<int>(_in.Count);
            for (int i = 0; i < _in.Count; i++) outList.Add(_in[i] * 2);
            Emit(Slots.Doubled, outList);
            yield break;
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

        protected override IEnumerator Run()
        {
            int sum = 0;
            for (int i = 0; i < _in.Count; i++) sum += _in[i];
            Emit(Slots.Total, sum);
            yield break;
            }
    }

    // ===================== 异常场景步骤 =====================

    internal sealed class SilentSource : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override IEnumerator Run() { /* 故意不 Emit */ yield break; }
    }

    /// <summary>只在第一轮写值，之后故意不写。用来验证上一轮的残留不会被当成本轮的值。</summary>
    internal sealed class OnceSource : StepBase
    {
        private int _n;

        protected override void Declare() => Produce(Slots.Numbers);

        protected override IEnumerator Run()
        {
            _n++;
            if (_n == 1) Emit(Slots.Numbers, new List<int> { 1, 2, 3 });
            yield break;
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
        protected override IEnumerator Run() { Emit(Slots.Total, _in.Count); yield break; }
    }

    internal sealed class BadEmit : StepBase
    {
        protected override void Declare() { /* 什么都没声明 */ }
        protected override IEnumerator Run() { Emit(Slots.Numbers, new List<int> { 9 }); yield break; }
    }

    internal sealed class OrphanConsumer : StepBase
    {
        protected override void Declare() => Consume(Slots.Text, _ => { });
        protected override IEnumerator Run() { yield break; }
    }

    internal sealed class DuplicateA : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override IEnumerator Run() { Emit(Slots.Numbers, new List<int> { 1 }); yield break; }
    }

    internal sealed class DuplicateB : StepBase
    {
        protected override void Declare() => Produce(Slots.Numbers);
        protected override IEnumerator Run() { Emit(Slots.Numbers, new List<int> { 2 }); yield break; }
    }

    // 环：A 消费 B 的产出，B 消费 A 的产出
    internal sealed class CycleA : StepBase
    {
        protected override void Declare()
        {
            Consume(Slots.Text, _ => { });
            Produce(Slots.Numbers);
        }
        protected override IEnumerator Run() { Emit(Slots.Numbers, new List<int> { 1 }); yield break; }
    }

    internal sealed class CycleB : StepBase
    {
        protected override void Declare()
        {
            Consume(Slots.Numbers, _ => { });
            Produce(Slots.Text);
        }
        protected override IEnumerator Run() { Emit(Slots.Text, "x"); yield break; }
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

        protected override IEnumerator Run() { Emit(Slots.Total, _text.HasValue ? 1 : 0); yield break; }
    }

    internal sealed class TextSource : StepBase
    {
        protected override void Declare() => Produce(Slots.Text);
        protected override IEnumerator Run() { Emit(Slots.Text, "hi"); yield break; }
    }

    /// <summary>只在第一轮写 Text。</summary>
    internal sealed class OnceTextSource : StepBase
    {
        private int _n;

        protected override void Declare() => Produce(Slots.Text);

        protected override IEnumerator Run()
        {
            _n++;
            if (_n == 1) Emit(Slots.Text, "hi");
            yield break;
            }
    }
}
