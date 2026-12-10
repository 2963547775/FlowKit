using System;
using System.Collections.Generic;

namespace FlowKit
{
    /// <summary>
    /// 全局槽的承载者。进程级，整份注册表只有这一张。
    ///
    /// 为什么是静态类、不是 MonoBehaviour / ScriptableObject 单例：
    /// 单例需要人创建它（又回到"谁管生命周期"这个原问题）、绑场景要 DontDestroyOnLoad、
    /// 编辑器里还要防重复实例和预览残留。静态类本来就能全局访问，单例相对它唯一多出的能力
    /// 是"能在 Inspector 里配"，而这里没有可配的东西。
    ///
    /// 它保证三件事：单写者（抢写报错而不是静默覆盖）、撤销先于释放、进 Play 不残留。
    /// 它**不**保证值是否新鲜——那是生产者的责任（快照要不可变、要带内容版本号）。
    ///
    /// 本类型和整个 Core 目录一样不依赖 UnityEngine：时间戳用 Environment.TickCount，
    /// 进 Play 的清空钩子放在 Runtime/Unity/FlowGlobalsLifecycle.cs。
    /// </summary>
    public static class FlowGlobals
    {
        private sealed class Entry
        {
            public object Value;
            public StepBase Owner;
            public int PublishedAtMilliseconds;
        }

        private static readonly Dictionary<SlotBase, Entry> _entries = new Dictionary<SlotBase, Entry>();

        // 撤销时先收集再删，避免边遍历边改字典。只在主线程、只在撤销/诊断路径上使用。
        private static readonly List<SlotBase> _revokeScratch = new List<SlotBase>();

        /// <summary>当前有几条全局槽有值。</summary>
        public static int Count => _entries.Count;

        /// <summary>读。没发布过、或写者已经被撤销 → false，value 是 default(T)。</summary>
        public static bool TryRead<T>(GlobalSlot<T> slot, out T value)
        {
            if (slot != null && _entries.TryGetValue(slot, out Entry entry) && entry.Value is T typed)
            {
                value = typed;
                return true;
            }

            value = default;
            return false;
        }

        /// <summary>
        /// 发布或覆盖。只由 StepBase.Publish 调用——外部代码拿不到写入口，
        /// 因为只有步骤能被 Teardown 自动撤牌。
        ///
        /// 发布 null 等于撤销：免得"发布了空"和"没发布过"在 TryRead 那里混成两种 false。
        /// </summary>
        internal static void Publish<T>(GlobalSlot<T> slot, T value, StepBase owner)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));

            if (owner == null)
                throw new FlowException($"全局槽 \"{slot.Name}\" 没有写者。发布只能通过 StepBase.Publish 调用。");

            // 短路在前：值类型不会走到引用比较，避免每次发布都装箱一次。
            if (!typeof(T).IsValueType && ReferenceEquals(value, null))
            {
                Revoke(slot, owner);
                return;
            }

            if (_entries.TryGetValue(slot, out Entry existing) && existing.Owner != null && existing.Owner != owner)
            {
                throw new FlowException(
                    $"全局槽 \"{slot.Name}\" 已被 {Describe(existing.Owner)} 占用，{Describe(owner)} 不能写。" +
                    "同一个全局槽只允许一个写者——是不是同时开了两个预览宿主？");
            }

            _entries[slot] = new Entry
            {
                Value = value,
                Owner = owner,
                PublishedAtMilliseconds = Environment.TickCount,
            };
        }

        /// <summary>撤销某条槽。只有当前写者能撤；没发布过时静默返回。</summary>
        internal static void Revoke<T>(GlobalSlot<T> slot, StepBase owner)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (!_entries.TryGetValue(slot, out Entry entry)) return;

            if (entry.Owner != owner)
            {
                throw new FlowException(
                    $"全局槽 \"{slot.Name}\" 不是 {Describe(owner)} 发布的，它不能撤销。" +
                    $"当前写者是 {Describe(entry.Owner)}。");
            }

            _entries.Remove(slot);
        }

        /// <summary>
        /// 撤销某个步骤发布过的所有槽。框架在它 Teardown **之前**调用——
        /// 顺序反过来就会留下一个窗口，让别的流程读到已经 Release 掉的句柄。
        /// </summary>
        internal static void RevokeByOwner(StepBase owner)
        {
            if (owner == null || _entries.Count == 0) return;

            _revokeScratch.Clear();
            foreach (KeyValuePair<SlotBase, Entry> kv in _entries)
                if (kv.Value.Owner == owner) _revokeScratch.Add(kv.Key);

            if (_revokeScratch.Count == 0) return;

            for (int i = 0; i < _revokeScratch.Count; i++) _entries.Remove(_revokeScratch[i]);
            _revokeScratch.Clear();
        }

        /// <summary>
        /// 整体清空。进 Play 时由 FlowGlobalsLifecycle 自动调一次；
        /// 编辑器预览（不走 RuntimeInitializeOnLoadMethod）需要手动调。
        /// </summary>
        public static void ClearAll()
        {
            _entries.Clear();
            _revokeScratch.Clear();
        }

        /// <summary>
        /// 诊断快照：每条槽的名字、类型、写者、发布至今多久。
        /// 返回新数组而不是内部暂存列表——调用方（面板）可能跨帧持有它。
        /// </summary>
        public static GlobalSlotInfo[] Snapshot()
        {
            if (_entries.Count == 0) return Array.Empty<GlobalSlotInfo>();

            var result = new GlobalSlotInfo[_entries.Count];
            int i = 0;

            foreach (KeyValuePair<SlotBase, Entry> kv in _entries)
            {
                result[i++] = new GlobalSlotInfo(
                    kv.Key,
                    kv.Key.ValueType,
                    Describe(kv.Value.Owner),
                    kv.Value.PublishedAtMilliseconds);
            }

            return result;
        }

        private static string Describe(StepBase step) =>
            step == null ? "(已销毁)" : $"{step.Name}";
    }
}