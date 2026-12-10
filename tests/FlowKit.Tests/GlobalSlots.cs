using System;
using System.Collections;

namespace FlowKit.Tests
{
    /// <summary>
    /// 全局槽（GlobalSlot）的行为测试。
    ///
    /// 全部走公开面：步骤用 StepBase.Publish 发布，外部用 GlobalSlot.TryGet / FlowGlobals 读。
    /// 注意 FlowGlobals 是进程级静态状态，所以每个用例开头都 ClearAll()，
    /// 否则前一个用例的残留会让后一个用例读到自己没发过的值。
    /// </summary>
    internal static class GlobalSlotTests
    {
        public static readonly GlobalSlot<int> Count = new GlobalSlot<int>("测试.全局.计数");
        public static readonly GlobalSlot<string> Text = new GlobalSlot<string>("测试.全局.文本");
        public static readonly GlobalSlot<int> Other = new GlobalSlot<int>("测试.全局.另一条");

        public static void Run()
        {
            PublishAndRead();
            Overwrite();
            StealRejected();
            NullRevokes();
            TeardownBeforeRelease();
            DisposeClearsOwn();
            HalfSetupLeavesNothing();
            SnapshotShape();
            GetThrowsWhenEmpty();
            ClearAllWipes();
        }

        private static void PublishAndRead()
        {
            Check.Case("全局槽：一条流程发布，外部读到", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher { Global = Count, Value = 42 };
                using var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                Check.Eq(1, FlowGlobals.Count, "注册表条目数");
                Check.True(Count.TryGet(out int v) && v == 42, "TryGet 读到 42");
                Check.True(Count.HasValue, "HasValue");
            });
        }

        private static void Overwrite()
        {
            Check.Case("全局槽：同一个写者重复发布是覆盖，不是报错", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher { Global = Count, Value = 1 };
                using var p = new Pipeline().Add(step);
                p.Setup();

                p.Run();
                Check.True(Count.TryGet(out int first) && first == 1, "第 1 轮是 1");

                step.Value = 2;
                p.Run();
                Check.True(Count.TryGet(out int second) && second == 2, "第 2 轮覆盖成 2");
                Check.Eq(1, FlowGlobals.Count, "覆盖不新增条目");
            });
        }

        private static void StealRejected()
        {
            Check.Case("全局槽：第二个写者抢写 → FlowException，文案点名两条流程", () =>
            {
                FlowGlobals.ClearAll();

                var owner = new GlobalPublisher { Global = Count, Value = 1 };
                var thief = new GlobalPublisher { Global = Count, Value = 2 };

                using var p = new Pipeline().Add(owner).Add(thief);
                p.Setup();

                var ex = Check.ThrowsAndReturns<FlowException>(() => p.Run(), "抢写同一全局槽");
                Check.True(ex.Message.Contains(Count.Name), "文案含槽名");
                Check.True(ex.Message.Contains(nameof(GlobalPublisher)), "文案含占用人");
                Check.True(Count.TryGet(out int v) && v == 1, "抢写失败后原值不变");
            });
        }

        private static void NullRevokes()
        {
            Check.Case("全局槽：发布 null 等于撤销，读回来是 false 而不是空值", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher2 { Global = Text, Value = "hi" };
                using var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                Check.True(Text.TryGet(out string s) && s == "hi", "先有值");

                step.Value = null;
                p.Run();

                Check.True(!Text.TryGet(out string _), "发布 null 之后读不到");
                Check.Eq(0, FlowGlobals.Count, "撤销后注册表为空");
            });
        }

        private static void TeardownBeforeRelease()
        {
            Check.Case("全局槽：Teardown 执行时已经读不到（撤牌早于释放）", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher { Global = Count, Value = 7 };
                var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                Check.True(Count.TryGet(out int v) && v == 7, "Dispose 之前有值");
                Check.True(step.SawValueInTeardown == null, "Teardown 还没跑");

                p.Dispose();

                Check.True(step.TeardownRan, "Teardown 跑了");
                Check.True(step.SawValueInTeardown == false,
                    $"Teardown 里应当读不到，实际读到 {step.SawValueInTeardown}");
            });
        }

        private static void DisposeClearsOwn()
        {
            Check.Case("全局槽：只撤自己的，不误伤另一条流程发布的槽", () =>
            {
                FlowGlobals.ClearAll();

                var a = new GlobalPublisher { Global = Count, Value = 1 };
                var b = new GlobalPublisher { Global = Other, Value = 2 };

                var pipelineA = new Pipeline().Add(a);
                pipelineA.Setup();
                pipelineA.Run();

                using var pipelineB = new Pipeline().Add(b);
                pipelineB.Setup();
                pipelineB.Run();

                Check.Eq(2, FlowGlobals.Count, "两条槽都在");

                pipelineA.Dispose();

                Check.True(!Count.TryGet(out int _), "A 的槽被撤掉");
                Check.True(Other.TryGet(out int other) && other == 2, "B 的槽还在");
                Check.Eq(1, FlowGlobals.Count, "只剩一条");
            });
        }

        private static void HalfSetupLeavesNothing()
        {
            Check.Case("全局槽：Setup 里发布后抛异常，Dispose 也不留残留", () =>
            {
                FlowGlobals.ClearAll();

                var ghost = new GlobalGhost { Global = Count };
                var p = new Pipeline().Add(ghost);

                Check.Throws<InvalidOperationException>(() => p.Setup(), "Setup 故意抛");
                Check.True(ghost.PublishedBeforeThrow, "它确实在抛之前发布了");
                Check.True(Count.TryGet(out int _), "此刻注册表里真的有这条残留");

                p.Dispose();

                Check.True(!Count.TryGet(out int _), "半装配分支也撤了牌");
                Check.Eq(0, FlowGlobals.Count, "注册表清空");
            });
        }

        private static void SnapshotShape()
        {
            Check.Case("全局槽：诊断快照给出槽名 / 类型 / 写者 / 年龄", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher { Global = Count, Value = 3 };
                using var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                GlobalSlotInfo[] snap = FlowGlobals.Snapshot();
                Check.Eq(1, snap.Length, "快照行数");
                Check.Eq(Count.Name, snap[0].Name, "槽名");
                Check.Eq(typeof(int), snap[0].ValueType, "值的类型");
                Check.Eq(nameof(GlobalPublisher), snap[0].OwnerName, "写者");
                Check.True(snap[0].AgeMilliseconds >= 0, "年龄非负");

                FlowGlobals.ClearAll();
                GlobalSlotInfo[] empty = FlowGlobals.Snapshot();
                Check.True(empty != null && empty.Length == 0, "空快照不是 null");
            });
        }

        private static void GetThrowsWhenEmpty()
        {
            Check.Case("全局槽：Get() 没值就抛，有值直接给", () =>
            {
                FlowGlobals.ClearAll();

                Check.Throws<FlowException>(() => Count.Get(), "空槽 Get");

                var step = new GlobalPublisher { Global = Count, Value = 9 };
                using var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                Check.Eq(9, Count.Get(), "有值时 Get");
            });
        }

        private static void ClearAllWipes()
        {
            Check.Case("全局槽：ClearAll 一并清空（对应进 Play 的钩子）", () =>
            {
                FlowGlobals.ClearAll();

                var step = new GlobalPublisher { Global = Count, Value = 5 };
                using var p = new Pipeline().Add(step);
                p.Setup();
                p.Run();

                Check.Eq(1, FlowGlobals.Count, "先有一条");

                FlowGlobals.ClearAll();

                Check.Eq(0, FlowGlobals.Count, "清空后为 0");
                Check.True(!Count.TryGet(out int _), "读不到");
            });
        }
    }

    // ===================== 测试用步骤 =====================

    internal sealed class GlobalPublisher : StepBase
    {
        public GlobalSlot<int> Global;
        public int Value;

        public bool TeardownRan;

        /// <summary>null = Teardown 还没跑；false = 跑的时候已经读不到。</summary>
        public bool? SawValueInTeardown;

        protected override void Declare() { }

        protected override IEnumerator Run()
        {
            Publish(Global, Value);
            yield break;
        }

        protected override void Teardown()
        {
            TeardownRan = true;
            SawValueInTeardown = Global != null && Global.TryGet(out int _);
        }
    }

    internal sealed class GlobalPublisher2 : StepBase
    {
        public GlobalSlot<string> Global;
        public string Value;

        protected override void Declare() { }

        protected override IEnumerator Run()
        {
            Publish(Global, Value);
            yield break;
        }
    }

    /// <summary>在 Setup 里就发布，然后抛——用来构造"半装配残留"这个场景。</summary>
    internal sealed class GlobalGhost : StepBase
    {
        public GlobalSlot<int> Global;
        public bool PublishedBeforeThrow;

        protected override void Declare() { }

        protected override void Setup()
        {
            Publish(Global, 99);
            PublishedBeforeThrow = true;
            throw new InvalidOperationException("故意在 Setup 里抛");
        }

        protected override IEnumerator Run() { yield break; }
    }
}