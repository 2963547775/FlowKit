using System;
using System.Collections;
using System.Diagnostics;

namespace FlowKit.Tests
{
    internal static class Program
    {
        private static int Main()
        {
            Console.WriteLine("FlowKit 自测");
            Console.WriteLine();

            Chain();
            ReverseRegistration();
            Cycle();
            MissingProducer();
            DuplicateProducer();
            SlotWithoutValue();
            UndeclaredEmit();
            Lifecycle();
            MultiInstance();
            StepReuse();
            Report();
            FrameSplit();
            FrameBudget();
            RunWholeRound();
            BeginRunTwice();
            AbortAndRestart();
            DisposeAfterFailedSetup();
            StaleValue();
            StagesExposed();
            OptionalSlot();
            Timing();
            GlobalSlotTests.Run();

            return Check.Summary();
        }

        // ------------------------------------------------------------

        private static void Chain()
        {
            Check.Case("链式三阶段：值正确", () =>
            {
                using var p = new Pipeline()
                    .Add(new NumberSource())
                    .Add(new Doubler())
                    .Add(new Summer());
                p.Setup();
                p.Run();

                Check.Seq(new[] { 1, 2, 3 }, p.Read(Slots.Numbers), "Numbers");
                Check.Seq(new[] { 2, 4, 6 }, p.Read(Slots.Doubled), "Doubled");
                Check.Eq(12, p.Read(Slots.Total), "Total");
                Check.Eq(1, p.RunCount, "RunCount");
            });
        }

        private static void ReverseRegistration()
        {
            Check.Case("逆序注册，靠声明自动排出顺序", () =>
            {
                using var p = new Pipeline()
                    .Add(new Summer())
                    .Add(new Doubler())
                    .Add(new NumberSource());
                p.Setup();
                p.Run();

                Check.Eq(12, p.Read(Slots.Total), "Total");
            });
        }

        private static void Cycle()
        {
            Check.Case("依赖成环 → DependencyCycleException", () =>
            {
                var p = new Pipeline().Add(new CycleA()).Add(new CycleB());
                Check.Throws<DependencyCycleException>(() => p.Setup(), "环检测");
            });
        }

        private static void MissingProducer()
        {
            Check.Case("消费了没人产出的槽 → MissingProducerException", () =>
            {
                var p = new Pipeline().Add(new OrphanConsumer());
                Check.Throws<MissingProducerException>(() => p.Setup(), "缺失产出");
            });
        }

        private static void DuplicateProducer()
        {
            Check.Case("两个步骤产出同一槽 → DuplicateProducerException", () =>
            {
                var p = new Pipeline().Add(new DuplicateA()).Add(new DuplicateB());
                Check.Throws<DuplicateProducerException>(() => p.Setup(), "重复产出");
            });
        }

        private static void SlotWithoutValue()
        {
            Check.Case("产出者没写值，消费者读取 → SlotValueMissingException", () =>
            {
                var p = new Pipeline().Add(new SilentSource()).Add(new NeedsNumbers());
                p.Setup();
                Check.Throws<SlotValueMissingException>(() => p.Run(), "读空槽");
            });
        }

        private static void UndeclaredEmit()
        {
            Check.Case("写入未声明的槽 → UndeclaredEmitException", () =>
            {
                var p = new Pipeline().Add(new BadEmit());
                p.Setup();
                Check.Throws<UndeclaredEmitException>(() => p.Run(), "未声明 Emit");
            });
        }

        private static void Lifecycle()
        {
            Check.Case("生命周期：Setup 一次 / Run 两次 / Teardown 一次", () =>
            {
                var s = new NumberSource();
                var p = new Pipeline().Add(s).Add(new Doubler()).Add(new Summer());

                p.Setup();
                Check.Eq(1, s.SetupCount, "Setup 次数");

                p.Run();
                p.Run();
                Check.Eq(2, s.RunCount, "Run 次数");
                Check.Eq(2, p.RunCount, "Pipeline.RunCount");

                p.Dispose();
                Check.Eq(1, s.TeardownCount, "Teardown 次数");
                Check.True(!p.IsSetup, "Dispose 之后不再是 Setup 状态");
            });
        }

        private static void MultiInstance()
        {
            Check.Case("两条 Pipeline 并存，数据不串", () =>
            {
                var p1 = new Pipeline().Add(new NumberSource(0)).Add(new Doubler()).Add(new Summer());
                var p2 = new Pipeline().Add(new NumberSource(100)).Add(new Doubler()).Add(new Summer());

                p1.Setup();
                p2.Setup();
                p1.Run();
                p2.Run();

                Check.Eq(12, p1.Read(Slots.Total), "p1 Total");
                Check.Eq(612, p2.Read(Slots.Total), "p2 Total");

                p1.Dispose();
                p2.Dispose();
            });
        }

        private static void StepReuse()
        {
            Check.Case("同一个步骤实例不能加到两条 Pipeline", () =>
            {
                var s = new NumberSource();
                var p1 = new Pipeline().Add(s);
                p1.Setup();

                var p2 = new Pipeline();
                Check.Throws<FlowException>(() => p2.Add(s), "跨 Pipeline 复用");

                p1.Dispose();
            });
        }

        private static void Report()
        {
            Check.Case("报告能列出阶段与步骤名", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();
                p.Run();

                var text = p.GetReport();
                Check.True(text.Contains("阶段 0"), "报告含阶段行");
                Check.True(text.Contains(nameof(NumberSource)), "报告含步骤名");

                p.Dispose();
            });
        }

        // ------------------------------------------------------------ 分帧

        private static void FrameSplit()
        {
            Check.Case("分帧：每帧一个阶段，结果与一口气跑完一致", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();

                Check.Eq(3, p.StageCount, "StageCount");
                Check.True(!p.IsRunComplete, "刚 Setup 时不算跑完");

                Check.True(p.RunNextStage(), "第 1 阶段返回 true");
                Check.True(p.IsRunning, "跑一半仍在进行");
                Check.True(!p.IsRunComplete, "跑一半不算跑完");
                Check.Eq(1, p.CurrentStage, "CurrentStage");
                Check.Seq(new[] { 1, 2, 3 }, p.Read(Slots.Numbers), "中途可读已产出的值");

                Check.True(p.RunNextStage(), "第 2 阶段返回 true");
                Check.True(p.RunNextStage(), "第 3 阶段返回 true");
                Check.True(!p.RunNextStage(), "跑完后不再返回 true");

                Check.True(p.IsRunComplete, "已跑完");
                Check.True(!p.IsRunning, "跑完后不在进行中");
                Check.Eq(1, p.RunCount, "RunCount");
                Check.Eq(12, p.Read(Slots.Total), "Total");
                Check.Eq(1f, p.Progress, "Progress");

                p.Dispose();
            });
        }

        private static void FrameBudget()
        {
            Check.Case("分帧：一次跑 N 个阶段，返回值是实际跑了几个", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();

                Check.Eq(2, p.RunStages(2), "第一次跑 2 个阶段");
                Check.Eq(2, p.CurrentStage, "CurrentStage=2");
                Check.True(Math.Abs(p.Progress - 2f / 3f) < 1e-6, "中途进度");

                Check.Eq(1, p.RunStages(5), "只剩 1 个阶段，多要也只跑 1 个");
                Check.True(p.IsRunComplete, "跑完");
                Check.Eq(12, p.Read(Slots.Total), "Total");

                p.Dispose();
            });
        }

        private static void RunWholeRound()
        {
            Check.Case("Run() 一口气跑完要收尾：状态为已完成，能直接再跑一轮", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();

                p.Run();

                // Run() 用 RunStages(StageCount) 推，阶段数刚好等于上限，
                // 曾经在"推进到末尾"那一步被上限提前拦住，收尾没做：游标到头、
                // 进度 100%，但一直是"进行中"，下一次 Run 直接抛"本轮还没跑完"。
                Check.Eq(3, p.CurrentStage, "CurrentStage 停在末尾");
                Check.True(!p.IsRunning, "跑完不在进行中");
                Check.True(p.IsRunComplete, "跑完算已完成");
                Check.Eq(1f, p.Progress, "Progress=1");

                p.Run();
                Check.Eq(2, p.RunCount, "可以直接再跑一轮");
                Check.Eq(12, p.Read(Slots.Total), "第二轮 Total 正确");

                p.Dispose();
            });
        }

        private static void BeginRunTwice()
        {
            Check.Case("本轮没跑完就再次 BeginRun → FlowException", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();
                p.BeginRun();

                Check.Throws<FlowException>(() => p.BeginRun(), "重复 BeginRun");

                p.Dispose();
            });
        }

        private static void AbortAndRestart()
        {
            Check.Case("AbortRun 后从头重跑，只算完整的一轮", () =>
            {
                var p = new Pipeline().Add(new NumberSource()).Add(new Doubler()).Add(new Summer());
                p.Setup();

                p.BeginRun();
                Check.True(p.RunNextStage(), "只跑第 1 阶段");
                Check.Eq(1, p.CurrentStage, "CurrentStage=1");

                p.AbortRun();
                Check.Eq(0, p.CurrentStage, "Abort 后回到起点");
                Check.True(!p.IsRunning, "Abort 后不在进行中");
                Check.Eq(0, p.RunCount, "放弃的半轮不计入 RunCount");

                p.Run();
                Check.Eq(1, p.RunCount, "重跑后 RunCount=1");
                Check.Eq(12, p.Read(Slots.Total), "重跑 Total 正确");

                p.Dispose();
            });
        }

        private static void DisposeAfterFailedSetup()
        {
            Check.Case("Setup 失败后 Dispose 能解绑步骤，实例可被别的 Pipeline 复用", () =>
            {
                var numbers = new NumberSource();
                var dup = new DuplicateA();

                // 两个都产 Numbers，Setup 必失败
                var bad = new Pipeline().Add(numbers).Add(dup);
                Check.Throws<DuplicateProducerException>(() => bad.Setup(), "重复产出");

                Check.True(numbers.Owner != null, "失败后步骤仍被绑在坏 Pipeline 上（这是原状态）");
                bad.Dispose();
                Check.True(numbers.Owner == null, "Dispose 之后已解绑");
                Check.True(dup.Owner == null, "Dispose 之后第二个步骤也解绑");

                // 解绑后应该能装进另一条 Pipeline
                var good = new Pipeline().Add(numbers).Add(new Doubler()).Add(new Summer());
                good.Setup();
                good.Run();
                Check.Eq(12, good.Read(Slots.Total), "复用后 Total");
                good.Dispose();
            });
        }

        private static void StaleValue()
        {
            Check.Case("第二轮生产者没写值 → 报错，不拿上一轮的残留", () =>
            {
                var p = new Pipeline().Add(new OnceSource()).Add(new NeedsNumbers());
                p.Setup();

                p.Run();
                Check.Eq(3, p.Read(Slots.Total), "第一轮 Total");

                // 第二轮 OnceSource 不写，NeedsNumbers 注入时应该抛，而不是读到第一轮的 Numbers
                Check.Throws<SlotValueMissingException>(() => p.Run(), "第二轮读空槽");

                int stale;
                Check.True(!p.TryRead(Slots.Total, out stale), "第二轮后 Total 不算本轮产物");
                Check.Throws<FlowException>(() => p.Read(Slots.Total), "本轮没产出的槽读不到");

                p.Dispose();
            });
        }

        private static void StagesExposed()
        {
            Check.Case("Stages / Reads / Writes 对外可读", () =>
            {
                var src = new NumberSource();
                var dbl = new Doubler();
                var sum = new Summer();

                var p = new Pipeline().Add(sum).Add(dbl).Add(src);   // 故意乱序

                Check.Eq(0, p.Stages.Count, "Setup 前 Stages 为空");

                p.Setup();

                Check.Eq(3, p.StageCount, "三个阶段");
                Check.Eq(3, p.Stages.Count, "Stages 与实际阶段数一致");
                Check.Eq(1, p.Stages[0].Count, "阶段 0 只有源");
                Check.Eq("NumberSource", p.Stages[0][0].Name, "阶段 0 是源");
                Check.Eq("Summer", p.Stages[2][0].Name, "阶段 2 是汇");

                Check.Eq(0, src.Reads.Count, "源不读");
                Check.Eq(1, src.Writes.Count, "源写一个");
                Check.Eq(1, dbl.Reads.Count, "Doubler 读一个");
                Check.Eq(1, dbl.Writes.Count, "Doubler 写一个");

                p.Run();
                Check.True(src.LastMilliseconds >= 0, "LastMilliseconds 对外可读");

                p.Dispose();
            });
        }

        private static void OptionalSlot()
        {
            Check.Case("可选读：全图没有产出者也能 Setup，注入 None", () =>
            {
                var reader = new OptionalReader();
                var p = new Pipeline().Add(reader);   // 没有任何步骤产出 Text
                p.Setup();

                Check.True(reader.IsOptionalRead(Slots.Text), "IsOptionalRead 为 true");

                p.Run();
                Check.Eq(0, p.Read(Slots.Total), "没有值 → 走 None 分支");
                Check.True(p.GetReport().Contains("Text?"), "报告里用 ? 标可选读");

                p.Dispose();
            });

            Check.Case("可选读不参与排序：谁先跑由注册顺序决定", () =>
            {
                var p1 = new Pipeline().Add(new OptionalReader()).Add(new TextSource());
                p1.Setup();
                p1.Run();
                Check.Eq(0, p1.Read(Slots.Total), "读者注册在前 → 先跑 → 还没人写");
                p1.Dispose();

                var p2 = new Pipeline().Add(new TextSource()).Add(new OptionalReader());
                p2.Setup();
                p2.Run();
                Check.Eq(1, p2.Read(Slots.Total), "产出者注册在前 → 先跑 → 有值");
                p2.Dispose();
            });

            Check.Case("可选读不会残留：第二轮没人写就是 None", () =>
            {
                var p = new Pipeline().Add(new OnceTextSource()).Add(new OptionalReader());
                p.Setup();

                p.Run();
                Check.Eq(1, p.Read(Slots.Total), "第一轮有值");

                p.Run();
                Check.Eq(0, p.Read(Slots.Total), "第二轮没写 → None，不是上一轮的 1");

                p.Dispose();
            });
        }
        // ------------------------------------------------------------
        // 0.7.1 观测：片数、片预算、每步累计耗时
        // ------------------------------------------------------------

        /// <summary>切片计时用：每轮活够 ms 毫秒再 yield 一次。用忙等而不是 Sleep，跟真实步骤的形态一致。</summary>
        private sealed class BurnStep : StepBase
        {
            private readonly int _iterations;
            private readonly double _ms;
            public int Loops;

            public BurnStep(int iterations, double ms) { _iterations = iterations; _ms = ms; }

            protected override void Declare() => Produce(Slots.Total);

            protected override IEnumerator Run()
            {
                long ticksPerLoop = (long)(_ms * Stopwatch.Frequency / 1000.0);
                int sum = 0;
                for (int i = 0; i < _iterations; i++)
                {
                    long until = Stopwatch.GetTimestamp() + ticksPerLoop;
                    while (Stopwatch.GetTimestamp() < until) { }
                    sum += i;
                    Loops++;
                    yield return null;
                }
                Emit(Slots.Total, sum);
            }
        }

        private static void Timing()
        {
            Check.Case("切片计时：预算用完就停在 yield 处，片数 = 进入次数", () =>
            {
                var step = new BurnStep(60, 0.25);
                var p = new Pipeline().Add(step);
                p.Setup();

                int slices = 0;
                while (!p.IsRunComplete && slices < 500) { p.RunSlice(1.2); slices++; }

                Check.True(slices > 1, $"被切成了多片（实际 {slices}）");
                Check.Eq(slices, p.SlicesThisRound, "SlicesThisRound 等于实际调用 RunSlice 的次数");
                Check.Eq(slices, step.RunCountThisRound, "每轮进入次数等于片数");
                Check.Eq(60, step.Loops, "60 轮全跑完");
                Check.True(step.TotalMillisecondsThisRound >= step.LastMilliseconds,
                    $"累计({step.TotalMillisecondsThisRound:F3}) ≥ 末片({step.LastMilliseconds:F3})");
                Check.True(Math.Abs(p.SliceBudgetMilliseconds - 1.2) < 1e-9, "SliceBudgetMilliseconds 记的是 1.2");

                p.Dispose();
            });

            Check.Case("切片计时：不限预算只切一片，预算记 0", () =>
            {
                var step = new BurnStep(20, 0.05);
                var p = new Pipeline().Add(step);
                p.Setup();

                p.Run();

                Check.Eq(1, p.SlicesThisRound, "不限预算 → 一片跑完");
                Check.Eq(0d, p.SliceBudgetMilliseconds, "预算记 0");
                Check.Eq(1, step.RunCountThisRound, "只进入一次");

                p.Dispose();
            });

            Check.Case("切片计时：新一轮把片数与每步累计全部归零", () =>
            {
                var step = new BurnStep(10, 0.2);
                var p = new Pipeline().Add(step);
                p.Setup();

                while (!p.IsRunComplete) p.RunSlice(0.5);
                Check.True(p.SlicesThisRound > 1, "第一轮被切开了");

                p.BeginRun();
                Check.Eq(0, p.SlicesThisRound, "新一轮片数归零");
                Check.Eq(0, step.RunCountThisRound, "新一轮每步进入次数归零");
                Check.Eq(0d, step.TotalMillisecondsThisRound, "新一轮每步累计归零");

                p.Dispose();
            });
        }
    }
}