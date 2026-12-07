using System;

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
    }
}
