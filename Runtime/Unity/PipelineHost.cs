using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;

namespace FlowKit.Unity
{
    /// <summary>什么时候跑。</summary>
    public enum RunMode
    {
        /// <summary>不自动跑。由外部调 RunAll / RunNextStage。</summary>
        Manual = 0,

        /// <summary>Start 里一口气跑完整条流程。步骤少、耗时可忽略时用这个。</summary>
        OnStart = 1,

        /// <summary>Start 里开始，每帧跑固定数量的阶段，跑完为止。步骤多时用这个，避免掉帧。</summary>
        AcrossFrames = 2,
    }

    /// <summary>
    /// 把一条 Pipeline 挂到场景里的宿主。
    /// 步骤在 Inspector 里配置（[SerializeReference]，支持同一个类型挂多次），
    /// 生命周期跟着 MonoBehaviour 走：Awake 装配，Start 起跑，OnDestroy 释放。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("FlowKit/Pipeline Host")]
    public class PipelineHost : MonoBehaviour
    {
        [Tooltip("可选。填了就用资产里的步骤，忽略下面直接配的 _steps。")]
        public FlowAsset asset;

        [Tooltip("按顺序列出步骤。同一个类型可以挂多次，每次是独立实例。列表顺序就是执行顺序。")]
        [SerializeReference]
        private List<StepBase> _steps = new List<StepBase>();

        [Tooltip("什么时候开始跑。Manual 表示由外部调 RunAll 或 RunNextStage。")]
        public RunMode mode = RunMode.OnStart;

        [Tooltip("AcrossFrames 模式下每帧跑几个阶段。1 最稳，越大越快但越容易掉帧。")]
        [Min(1)]
        public int stagesPerFrame = 1;

        [Tooltip("跑完时把耗时报告打到 Console。")]
        public bool logReportOnComplete;

        private Pipeline _pipeline;
        private Coroutine _frameLoop;
        private bool _profilingOn;

        /// <summary>装配好的 Pipeline。Awake 之后可用。</summary>
        public Pipeline Pipeline => _pipeline;

        /// <summary>装配成功、可以跑。</summary>
        public bool IsReady => _pipeline != null && _pipeline.IsSetup;

        /// <summary>本轮进度 0~1。</summary>
        public float Progress => _pipeline != null ? _pipeline.Progress : 0f;

        /// <summary>本轮是否已跑完。</summary>
        public bool IsRunComplete => _pipeline != null && _pipeline.IsRunComplete;

        /// <summary>装配失败时的错误文本，供 Inspector 显示。成功时为 null。</summary>
        public string SetupError { get; private set; }

        /// <summary>上一次运行失败的错误文本，供 Inspector 显示。成功时为 null。</summary>
        public string RunError { get; private set; }

        /// <summary>装配完成。参数是刚建好的 Pipeline。</summary>
        public event Action<Pipeline> SetupCompleted;

        /// <summary>每轮跑完触发。</summary>
        public event Action<Pipeline> RunCompleted;

        /// <summary>
        /// 在装配之前调用，返回的物体会作为 Pipeline 的 Context（步骤里用 GetContext&lt;T&gt; 取）。
        /// 默认返回 null。需要在 Setup 之前把外部依赖递进流程时重写这个方法。
        /// </summary>
        protected virtual object BuildContext() => null;

        /// <summary>
        /// 决定这条 Pipeline 由哪些步骤组成。默认把 Inspector 里配的 _steps 全加进来，顺序照列表。
        /// 想在代码里定顺序就重写这个方法。
        /// </summary>
        protected virtual void ConfigureSteps(List<StepBase> into)
        {
            // 有资产就从资产取（每次克隆一套新实例），否则用 Inspector 里直接配的
            if (asset != null)
            {
                into.AddRange(asset.CreateSteps());
                return;
            }

            for (int i = 0; i < _steps.Count; i++)
                into.Add(_steps[i]);
        }

        // ============================ 生命周期 ============================

        protected virtual void Awake()
        {
            Build();
        }

        protected virtual void Start()
        {
            if (!IsReady) return;

            switch (mode)
            {
                case RunMode.OnStart:
                    RunAll();
                    break;

                case RunMode.AcrossFrames:
                    _frameLoop = StartCoroutine(RunAcrossFrames(stagesPerFrame));
                    break;

                case RunMode.Manual:
                default:
                    break;
            }
        }

        protected virtual void OnDisable()
        {
            // 运行期交给 OnDestroy；编辑器里对象不销毁，禁用或脚本重编译时要先把
            // GPU 缓冲区这类资源放掉，否则会一直挂到域重载。
            if (Application.isPlaying) return;

            if (_frameLoop != null)
            {
                StopCoroutine(_frameLoop);
                _frameLoop = null;
            }

            Unhook();
            if (_pipeline != null)
            {
                _pipeline.Dispose();
                _pipeline = null;
            }
        }

        protected virtual void OnDestroy()
        {
            if (_frameLoop != null)
            {
                StopCoroutine(_frameLoop);
                _frameLoop = null;
            }

            Unhook();
            if (_pipeline != null)
            {
                _pipeline.Dispose();
                _pipeline = null;
            }
        }

        // ============================ 装配 ============================

        /// <summary>重建 Pipeline。会先释放旧的。</summary>
        public void Build()
        {
            Unhook();
            if (_pipeline != null)
            {
                _pipeline.Dispose();
                _pipeline = null;
            }

            SetupError = null;
            RunError = null;

            var p = new Pipeline();

            // 整段装配一起兜住：任何一步失败都要 p.Dispose() 把已绑住的步骤解绑，
            // 否则下次 Build 会因为"步骤已属于另一条 Pipeline"而失败。
            try
            {
                var list = new List<StepBase>();
                ConfigureSteps(list);

                for (int i = 0; i < list.Count; i++)
                {
                    var step = list[i];
                    if (step == null)
                    {
                        Debug.LogWarning($"[FlowKit] {name}：第 {i} 个步骤是空的，已跳过。", this);
                        continue;
                    }
                    p.Add(step);
                }

                var ctx = BuildContext();
                if (ctx != null) p.SetContext(ctx);

                Hook(p);
                p.Setup();
            }
            catch (Exception e)
            {
                SetupError = e.Message;
                Debug.LogError($"[FlowKit] {name} 装配失败：\n{e.Message}", this);
                p.Dispose();          // 未 Setup 时也会解绑步骤
                enabled = false;
                return;
            }

            _pipeline = p;
            SetupCompleted?.Invoke(p);
        }

        // ============================ 运行 ============================

        /// <summary>一口气跑完本轮。会在当前这一帧卡住直到跑完。</summary>
        public void RunAll()
        {
            if (!IsReady)
            {
                Debug.LogError($"[FlowKit] {name} 还没装配好，不能跑。", this);
                return;
            }
            RunError = null;

            try
            {
                _pipeline.Run();
            }
            catch (Exception e)
            {
                // 运行期失败不能往上抛：抛进 Inspector 的 IMGUI 会每帧刷一次，
                // 而且状态会永远停在"进行中"，看不出是跑炸了。
                RunError = e.Message;
                Debug.LogError($"[FlowKit] {name} 运行失败，本轮已中止：\n{e.Message}", this);
                Debug.LogException(e, this);
            }
        }

        /// <summary>开始新一轮，之后每帧自己调 RunNextStage。</summary>
        public void BeginRun()
        {
            if (!IsReady) return;
            _pipeline.BeginRun();
        }

        /// <summary>
        /// 编辑器调参用：只重算这一步及其下游，上游沿用上一次运行的值。
        /// 失败时把原因写进 RunError，不往上抛——调用方多在 IMGUI 里，抛出去会每帧刷屏。
        /// </summary>
        public bool RunFrom(StepBase start)
        {
            if (!IsReady)
            {
                RunError = "还没装配好，不能局部重算。";
                return false;
            }

            RunError = null;
            try
            {
                _pipeline.RunFrom(start);
                return true;
            }
            catch (Exception e)
            {
                RunError = e.Message;
                Debug.LogError($"[FlowKit] {name} 局部重算失败：\n{e.Message}", this);
                Debug.LogException(e, this);
                return false;
            }
        }

        /// <summary>往下跑一个阶段。返回 false 表示本轮已经跑完或没得跑。</summary>
        public bool RunNextStage()
        {
            if (!IsReady) return false;
            return _pipeline.RunNextStage();
        }

        /// <summary>放弃本轮。</summary>
        public void AbortRun()
        {
            if (_pipeline == null) return;
            _pipeline.AbortRun();
        }

        /// <summary>按每帧 N 个阶段跑完本轮。供外部用协程驱动时调用。</summary>
        public IEnumerator RunAcrossFrames(int stagesPerFrame_ = 1)
        {
            if (!IsReady) yield break;

            int perFrame = Mathf.Max(1, stagesPerFrame_);
            if (!_pipeline.IsRunning) _pipeline.BeginRun();

            while (_pipeline.IsRunning)
            {
                try
                {
                    _pipeline.RunStages(perFrame);
                }
                catch (Exception e)
                {
                    RunError = e.Message;
                    Debug.LogError($"[FlowKit] {name} 运行失败，本轮已中止：\n{e.Message}", this);
                    Debug.LogException(e, this);
                    yield break;
                }

                if (_pipeline.IsRunComplete) break;
                yield return null;   // 让出一帧
            }
        }

        // ============================ Profiler 与事件 ============================

        private void Hook(Pipeline p)
        {
            p.StepStarted += OnStepStarted;
            p.StepFinished += OnStepFinished;
            p.RunCompleted += OnPipelineRunCompleted;
        }

        private void Unhook()
        {
            if (_pipeline == null) return;
            _pipeline.StepStarted -= OnStepStarted;
            _pipeline.StepFinished -= OnStepFinished;
            _pipeline.RunCompleted -= OnPipelineRunCompleted;
        }

        private void OnStepStarted(StepBase step)
        {
            // 一轮开始时 Pipeline 会传 null，这时不该开 Profiler 采样
            if (step == null) return;
            Profiler.BeginSample(step.Name);
            _profilingOn = true;
        }

        private void OnStepFinished(StepBase step)
        {
            if (step == null || !_profilingOn) return;
            Profiler.EndSample();
            _profilingOn = false;
        }

        private void OnPipelineRunCompleted()
        {
            if (logReportOnComplete && _pipeline != null)
                Debug.Log(_pipeline.GetReport(), this);

            RunCompleted?.Invoke(_pipeline);
        }

        // ============================ Inspector 辅助 ============================

        private void Reset()
        {
            mode = RunMode.OnStart;
            stagesPerFrame = 1;
        }

#if UNITY_EDITOR
        /// <summary>编辑器里手动触发一次装配，方便不运行也能看见校验错误。</summary>
        [ContextMenu("FlowKit/重新装配")]
        private void EditorRebuild()
        {
            if (!Application.isPlaying) return;
            Build();
        }

        [ContextMenu("FlowKit/跑一次")]
        private void EditorRunOnce()
        {
            if (!Application.isPlaying) return;
            RunAll();
        }
#endif
    }
}
