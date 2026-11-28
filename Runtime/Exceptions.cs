using System;
using System.Collections.Generic;

namespace FlowKit
{
    /// <summary>FlowKit 抛出的所有异常的基类。</summary>
    public class FlowException : Exception
    {
        public FlowException(string message) : base(message) { }
        public FlowException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>一个槽被两个步骤同时声明产出。</summary>
    public sealed class DuplicateProducerException : FlowException
    {
        public SlotBase Slot { get; }
        public string FirstStep { get; }
        public string SecondStep { get; }

        public DuplicateProducerException(SlotBase slot, string first, string second)
            : base($"槽 \"{slot.Name}\" 被两个步骤同时产出：{first} 和 {second}。一个槽只能有一个产出者。")
        {
            Slot = slot;
            FirstStep = first;
            SecondStep = second;
        }
    }

    /// <summary>有步骤消费了没人产出的槽。一次会把所有缺失都报出来。</summary>
    public sealed class MissingProducerException : FlowException
    {
        public IReadOnlyList<SlotBase> Slots { get; }

        public MissingProducerException(IReadOnlyList<string> lines, IReadOnlyList<SlotBase> slots)
            : base("有槽没有产出者：\n  " + string.Join("\n  ", lines))
        {
            Slots = slots;
        }
    }

    /// <summary>步骤之间的依赖成环，无法排出执行顺序。</summary>
    public sealed class DependencyCycleException : FlowException
    {
        public IReadOnlyList<string> Involved { get; }

        public DependencyCycleException(IReadOnlyList<string> involved)
            : base($"依赖成环，无法排序。涉及步骤：{string.Join("、", involved)}。")
        {
            Involved = involved;
        }
    }

    /// <summary>运行到某一步时，它要读的槽还没有值。</summary>
    public sealed class SlotValueMissingException : FlowException
    {
        public SlotBase Slot { get; }

        public SlotValueMissingException(SlotBase slot, string consumer)
            : base($"步骤 {consumer} 要读槽 \"{slot.Name}\"，但该槽在本次运行中还没有被写入。产出者是否漏了 Emit？")
        {
            Slot = slot;
        }
    }

    /// <summary>步骤写入了一个自己没声明产出的槽。</summary>
    public sealed class UndeclaredEmitException : FlowException
    {
        public UndeclaredEmitException(string step, SlotBase slot)
            : base($"步骤 {step} 写入了槽 \"{slot.Name}\"，但它没有在 Declare 里声明产出该槽。")
        {
        }
    }
}
