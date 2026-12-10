using System;

namespace FlowKit
{
    /// <summary>
    /// 诊断快照的一行：某条全局槽此刻是谁发的、多久之前发的。
    /// 只读，只给编辑器面板和日志用，不进任何热路径。
    ///
    /// 时间戳用 Environment.TickCount 而不是 Time.frameCount，是因为 Core 目录
    /// 刻意不依赖 UnityEngine（见 FlowGlobals 的注释）。
    /// </summary>
    public readonly struct GlobalSlotInfo
    {
        /// <summary>哪条槽。面板点一行可以用它定位。</summary>
        public readonly SlotBase Slot;

        /// <summary>值的类型。</summary>
        public readonly Type ValueType;

        /// <summary>写者的步骤名。不会为 null（写者被销毁时条目已被撤走）。</summary>
        public readonly string OwnerName;

        /// <summary>发布时刻，Environment.TickCount 的毫秒值。</summary>
        public readonly int PublishedAtMilliseconds;

        public GlobalSlotInfo(SlotBase slot, Type valueType, string ownerName, int publishedAtMilliseconds)
        {
            Slot = slot;
            ValueType = valueType;
            OwnerName = ownerName;
            PublishedAtMilliseconds = publishedAtMilliseconds;
        }

        /// <summary>槽名。</summary>
        public string Name => Slot != null ? Slot.Name : "(空)";

        /// <summary>发布至今多少毫秒。差得远说明这是个旧值。</summary>
        public int AgeMilliseconds => unchecked(Environment.TickCount - PublishedAtMilliseconds);

        public override string ToString() =>
            $"{Name} : {ValueType?.Name ?? "?"} ← {OwnerName}，{AgeMilliseconds} ms 前";
    }
}