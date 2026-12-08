namespace FlowKit
{
    /// <summary>
    /// 步骤在一轮里对流程的请求。由步骤在 Run 里发起，Pipeline 在该步骤跑完后立刻处理。
    /// 一轮内以第一个请求为准，后面的忽略。
    /// </summary>
    public enum StepFlow
    {
        /// <summary>什么都不做，照常往下跑。</summary>
        Continue = 0,

        /// <summary>
        /// 本轮到此为止：剩余步骤不跑，槽保留上一轮的值。
        /// 不算错误。若剩余步骤还有必需消费的槽没值，请求会被忽略并继续跑。
        /// </summary>
        SkipRound = 1,

        /// <summary>
        /// 本轮到此为止，并且连续运行转入挂起状态，等 RequestUpdate() 再继续。
        /// </summary>
        Stop = 2,

        /// <summary>
        /// 让出执行权，但**本轮没结束**：游标留在本步骤，下一次 slice 从同一步、重新进 Run 继续。
        /// 步骤自己保存进度（游标、缓冲下标之类），框架不代管。
        /// 只在有预算的切片执行里有效（RunSlice）；同步 Run / RunAll 下请求会被忽略。
        /// </summary>
        Suspend = 3,
    }

    /// <summary>一次「按预算推进」的结果。</summary>
    public enum SliceResult
    {
        /// <summary>本轮跑完了。</summary>
        Completed = 0,

        /// <summary>预算用尽，本轮还没跑完。游标留在 Pipeline 里，下次接着跑。</summary>
        Suspended = 1,

        /// <summary>某个步骤抛了异常，本轮已中止。原因见 Pipeline.RunError。</summary>
        Failed = 2,
    }
}