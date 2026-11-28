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
    }
}
