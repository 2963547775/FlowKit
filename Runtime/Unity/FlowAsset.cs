using System.Collections.Generic;
using UnityEngine;

namespace FlowKit.Unity
{
    /// <summary>
    /// 把一条流程的步骤清单单独存成资产，让多个场景/多个宿主共用同一份配置。
    ///
    /// 用法：`PipelineHost.asset` 指向这个资产，装配时从资产里取步骤。
    /// 每次装配都会克隆一套新实例——否则第二个宿主会撞上
    ///「步骤已属于另一条 Pipeline」。
    ///
    /// 注意它**不解决** `[SerializeReference]` 在脚本重编译后丢值的问题：
    /// 资产里存的仍然是 managed reference。要完全不依赖它，用
    /// `PipelineHost.ConfigureSteps` 在代码里 new 步骤。
    /// </summary>
    [CreateAssetMenu(fileName = "Flow", menuName = "FlowKit/流程资产", order = 80)]
    public class FlowAsset : ScriptableObject
    {
        [Tooltip("这条流程由哪些步骤组成。顺序无所谓，框架会按声明重排。")]
        [SerializeReference]
        private List<StepBase> _steps = new List<StepBase>();

        /// <summary>资产里配的步骤（只读，不要直接拿去 Add 到 Pipeline）。</summary>
        public IReadOnlyList<StepBase> Steps => _steps;

        /// <summary>
        /// 造一套属于调用者的独立实例。
        ///
        /// 如果 Unity 没有把 managed reference 深拷贝（不同版本行为有差异），
        /// 返回的会是资产里的原实例——那时第二个宿主装配会明确抛出
        ///「步骤已属于另一条 Pipeline」，不会静默出错。
        /// </summary>
        public List<StepBase> CreateSteps()
        {
            var copy = Instantiate(this);

            var list = new List<StepBase>(copy._steps.Count);
            for (int i = 0; i < copy._steps.Count; i++)
                list.Add(copy._steps[i]);

            // 副本只是个中转容器，步骤实例已经被取出来了，可以立刻销毁
            if (Application.isPlaying) Destroy(copy);
            else DestroyImmediate(copy);

            return list;
        }
    }
}
