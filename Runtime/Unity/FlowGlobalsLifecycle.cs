using UnityEngine;

namespace FlowKit.Unity
{
    /// <summary>
    /// 全局槽的引擎侧钩子。Core 目录不依赖 UnityEngine，所以"进 Play 清空"只能放这里。
    ///
    /// 为什么必须有：关掉域重载（Enter Play Mode Options 里取消 Reload Domain）时，
    /// 静态字段不会重置，上一次 Play 发布的条目会原样留着，里面的 GraphicsBuffer 之类的
    /// 句柄早就 Release 过了。不在这里清，表现就是第二次进 Play 草不显示、或者偶发崩溃。
    ///
    /// SubsystemRegistration 每次进入 Play 都会跑，早于任何 Awake。
    /// </summary>
    internal static class FlowGlobalsLifecycle
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnEnterPlayMode() => FlowGlobals.ClearAll();
    }
}