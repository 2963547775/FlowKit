using System;
using System.Collections.Generic;

namespace FlowKit
{
    /// <summary>
    /// 由声明推导出来的执行阶梯。
    /// Build 会完成三件事：查缺失产出、拓扑排序、按层分阶段。
    /// </summary>
    internal sealed class Graph
    {
        /// <summary>排好序的步骤，下标即执行顺序。</summary>
        public readonly List<StepBase> Ordered = new List<StepBase>();

        /// <summary>按依赖层级分组，同一组内互不依赖。</summary>
        public readonly List<List<StepBase>> Stages = new List<List<StepBase>>();

        /// <summary>每个步骤的层级，用于报告。</summary>
        public readonly Dictionary<StepBase, int> Level = new Dictionary<StepBase, int>();

        /// <summary>
        /// 产出者 → 消费者。局部重算沿它做下游闭包。
        /// 可选读不建边，所以可选消费者不在里面。
        /// </summary>
        public readonly Dictionary<StepBase, List<StepBase>> Dependents =
            new Dictionary<StepBase, List<StepBase>>();

        public static Graph Build(List<StepBase> steps, Dictionary<SlotBase, StepBase> producers)
        {
            var g = new Graph();
            if (steps.Count == 0) return g;

            // ---------- 1. 检查缺失产出 ----------
            var missingLines = new List<string>();
            var missingSlots = new List<SlotBase>();
            var seenMissing = new HashSet<SlotBase>();

            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                for (int k = 0; k < s.ConsumesList.Count; k++)
                {
                    var slot = s.ConsumesList[k];
                    // 可选读：允许全图没人产出它
                    if (s.OptionalConsumes.Contains(slot)) continue;
                    if (producers.ContainsKey(slot)) continue;
                    if (seenMissing.Add(slot))
                        missingSlots.Add(slot);
                    missingLines.Add($"{s.Name} 消费 \"{slot.Name}\"，但没有步骤产出它");
                }
            }
            if (missingLines.Count > 0)
                throw new MissingProducerException(missingLines, missingSlots);

            // ---------- 2. 建边：产出者 → 消费者 ----------
            var index = new Dictionary<StepBase, int>();
            for (int i = 0; i < steps.Count; i++) index[steps[i]] = i;

            var indegree = new Dictionary<StepBase, int>();
            for (int i = 0; i < steps.Count; i++)
            {
                indegree[steps[i]] = 0;
                g.Dependents[steps[i]] = new List<StepBase>();
            }

            for (int i = 0; i < steps.Count; i++)
            {
                var consumer = steps[i];
                var deps = new HashSet<StepBase>();
                for (int k = 0; k < consumer.ConsumesList.Count; k++)
                {
                    var slot = consumer.ConsumesList[k];
                    // 可选读不建边：即便有生产者，也不保证先后顺序
                    if (consumer.OptionalConsumes.Contains(slot)) continue;
                    var p = producers[slot];
                    if (p == consumer) continue;   // 自消费自成环，交给下面的环检测报
                    deps.Add(p);
                }

                indegree[consumer] = deps.Count;
                foreach (var p in deps) g.Dependents[p].Add(consumer);
            }

            // 自环单独处理：某步骤消费自己产出的槽，拓扑排序里会表现为 indegree 永不为 0
            // （上面 continue 掉了，所以这里补一条明确判断）
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                for (int k = 0; k < s.ConsumesList.Count; k++)
                {
                    var slot = s.ConsumesList[k];
                    if (s.OptionalConsumes.Contains(slot)) continue;
                    if (producers[slot] == s)
                        throw new DependencyCycleException(new[] { s.Name });
                }
            }

            // ---------- 3. Kahn 排序，tie-break 用注册顺序 ----------
            var ready = new List<StepBase>();
            for (int i = 0; i < steps.Count; i++)
                if (indegree[steps[i]] == 0) ready.Add(steps[i]);

            while (ready.Count > 0)
            {
                // 取注册顺序最靠前的那个，保证结果确定
                int pick = 0;
                for (int i = 1; i < ready.Count; i++)
                    if (index[ready[i]] < index[ready[pick]]) pick = i;

                var s = ready[pick];
                ready.RemoveAt(pick);
                g.Ordered.Add(s);

                int lv = 0;
                for (int k = 0; k < s.ConsumesList.Count; k++)
                {
                    var slot = s.ConsumesList[k];
                    if (s.OptionalConsumes.Contains(slot)) continue;
                    var p = producers[slot];
                    if (p != s && g.Level.TryGetValue(p, out var pl) && pl + 1 > lv) lv = pl + 1;
                }
                g.Level[s] = lv;

                var ds = g.Dependents[s];
                for (int k = 0; k < ds.Count; k++)
                {
                    var d = ds[k];
                    indegree[d]--;
                    if (indegree[d] == 0) ready.Add(d);
                }
            }

            if (g.Ordered.Count < steps.Count)
            {
                var left = new List<string>();
                for (int i = 0; i < steps.Count; i++)
                    if (!g.Level.ContainsKey(steps[i])) left.Add(steps[i].Name);
                throw new DependencyCycleException(left);
            }

            // ---------- 4. 按层级分阶段 ----------
            int maxLevel = 0;
            foreach (var kv in g.Level) if (kv.Value > maxLevel) maxLevel = kv.Value;

            for (int i = 0; i <= maxLevel; i++) g.Stages.Add(new List<StepBase>());
            for (int i = 0; i < g.Ordered.Count; i++)
            {
                var s = g.Ordered[i];
                g.Stages[g.Level[s]].Add(s);
            }

            // 去掉空阶段（理论上不会有，防御性）
            g.Stages.RemoveAll(st => st.Count == 0);

            return g;
        }
    }
}
