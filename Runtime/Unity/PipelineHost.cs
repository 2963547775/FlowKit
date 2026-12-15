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

        /// <summary>每一步走固定数量的阶段，跑完为止。步骤多时用这个，避免掉帧。</summary>
        AcrossFrames = 2,

        /// <summary>
        /// 每帧连续推进整轮，跑完一轮接着下一轮，直到 StopContinuous。
        /// 每帧按 frameBudgetMs 切，超了就地挂起，下一帧从同一步继续。
        /// 步骤可以调 SkipRound 声明"这轮没活"，或用 HaltUntilUpdate 让运行挂起。
        /// </summary>
        Continuous = 3,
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

        [Tooltip("Continuous 模式下每帧最多跑几轮。一轮 = 整条流程跑一次。")]
        [Min(1)]
        public int roundsPerFrame = 1;

        [Tooltip("Continuous 模式下每帧的时间预算（毫秒）。每跑完一步检查一次累计耗时，超了就挂起，" +
                 "下一帧从同一步继续。0 表示不限预算。\n" +
                 "粒度是步骤：单步耗时超过预算时它仍会独占一帧，切不进步骤内部。")]
        [Min(0f)]
        public float frameBudgetMs = 8f;

        [Tooltip("Continuous 模式下两轮之间的最小间隔（秒）。0 表示不限。")]
        [Min(0f)]
        public float roundInterval = 0f;

        [Tooltip("跑完时把耗时报告打到 Console。")]
        public bool logReportOnComplete;

        private Pipeline _pipeline;
        private Coroutine _frameLoop;
        private bool _profilingOn;

        private readonly System.Diagnostics.Stopwatch _tickSw = new System.Diagnostics.Stopwatch();
        private bool _continuousActive;
        private bool _paused;
        private bool _errorLogged;
        private bool _stoppedByError;
        private double _nextRoundAt;

        /// <summary>连续运行是否在跑（被 Stop 请求挂起时仍为 true）。</summary>
        public bool IsContinuousActive => _continuousActive;

        /// <summary>连续运行被步骤请求挂起了，等 RequestUpdate()。</summary>
        public bool IsPaused => _paused;

        /// <summary>连续运行是因为上次出错停掉的。编辑器驱动据此不再自动重启，免得每 tick 刷一条错误。</summary>
        public bool IsStoppedByError => _stoppedByError;

        /// <summary>已完整跑完的轮数（不含挂起中的半轮）。</summary>
        public int RoundCount { get; private set; }

        /// <summary>上一次推进实际跑了几步。编辑器驱动靠它决定要不要重绘。</summary>
        public int LastTickSteps { get; private set; }

        /// <summary>上一次推进总共花了多少毫秒（所有片合计）。</summary>
        public double LastTickMilliseconds { get; private set; }

        /// <summary>上一次推进跑了几片。大于 1 说明那一帧发生了跨片。</summary>
        public int LastTickSlices { get; private set; }

        /// <summary>上一次推进跑完了几轮（通常 0 或 1，roundsPerFrame 大时可能更多）。</summary>
        public int LastTickRounds { get; private set; }

        /// <summary>上一次推进的预算（毫秒）。0 = 不限。</summary>
        public double LastTickBudgetMilliseconds { get; private set; }

        /// <summary>一整轮跑完时触发。第二个参数：本轮是否被步骤请求提前结束。</summary>
        public event Action<Pipeline, bool> RoundCompleted;

        /// <summary>连续运行停止时触发（手动停、出错停、事件停都算）。</summary>
        public event Action<Pipeline> ContinuousStopped;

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

                case RunMode.Continuous:
                    StartContinuous();
                    break;

                case RunMode.Manual:
                default:
                    break;
            }
        }

        protected virtual void Update()
        {
            if (mode != RunMode.Continuous) return;
            TickContinuous(Time.unscaledTimeAsDouble, frameBudgetMs);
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

            ReleasePipeline();
        }

        protected virtual void OnDestroy()
        {
            if (_frameLoop != null)
            {
                StopCoroutine(_frameLoop);
                _frameLoop = null;
            }

            ReleasePipeline();
        }

        /// <summary>
        /// 放掉已装配的 Pipeline。Play 模式由 OnDisable/OnDestroy 调；
        /// 编辑器模式没有这些回调，由编辑器的驱动在域重载/进 Play 前调。
        /// </summary>
        public void ReleasePipeline()
        {
            _continuousActive = false;
            _paused = false;
            _stoppedByError = false;
            _nextRoundAt = 0;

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
            // 装配失败会把组件禁用；重建成功要恢复启用，否则修好配置后流程也不会跑。
            enabled = true;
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

        // ============================ 连续运行 ============================

        /// <summary>开始连续运行。Continuous 模式下 Start 会自动调；其他模式想手动驱动时也可以调。</summary>
        public void StartContinuous()
        {
            if (!IsReady)
            {
                Debug.LogError($"[FlowKit] {name} 还没装配好，不能连续运行。", this);
                return;
            }

            _continuousActive = true;
            _paused = false;
            _nextRoundAt = 0;
            _errorLogged = false;
            _stoppedByError = false;
            RoundCount = 0;
            RunError = null;
        }

        /// <summary>停止连续运行。已在跑的那一轮会被放弃。</summary>
        public void StopContinuous()
        {
            if (!_continuousActive) return;

            _continuousActive = false;
            _paused = false;
            AbortRun();
            ContinuousStopped?.Invoke(_pipeline);
        }

        /// <summary>出错停：多记一个标记，编辑器驱动看到它就不再自动重启。</summary>
        private void StopByError()
        {
            _stoppedByError = true;
            StopContinuous();
        }

        /// <summary>解除挂起。步骤调 HaltUntilUpdate 之后必须调这个，否则流程不会动。</summary>
        public void RequestUpdate()
        {
            _paused = false;
            _nextRoundAt = 0;
        }

        /// <summary>
        /// 推进一次连续运行。Play 模式由 Update 每帧调；编辑器模式的每帧由编辑器驱动调。
        ///
        /// nowSeconds：当前时间（秒），用来算 roundInterval。
        /// budgetMs：本次调用的时间预算（毫秒），0 = 不限。
        /// </summary>
        public void TickContinuous(double nowSeconds, double budgetMs)
        {
            LastTickSteps = 0;

            if (!IsReady || mode != RunMode.Continuous) return;
            if (!_continuousActive || _paused) return;
            if (roundInterval > 0 && nowSeconds < _nextRoundAt) return;

            if (_pipeline.IsMidRound == false && _pipeline.RunError != null)
            {
                // 上一轮炸了：报一次，然后停。不报每次都刷屏。
                RunError = _pipeline.RunError.Message;
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    Debug.LogError($"[FlowKit] {name} 连续运行中止：\n{RunError}", this);
                    Debug.LogException(_pipeline.RunError, this);
                }
                StopByError();
                return;
            }

            _tickSw.Restart();
            LastTickSteps = 0;
            LastTickSlices = 0;
            LastTickRounds = 0;
            LastTickBudgetMilliseconds = budgetMs > 0 ? budgetMs : 0;

            int maxRounds = Mathf.Max(1, roundsPerFrame);
            for (int i = 0; i < maxRounds; i++)
            {
                double remaining = budgetMs > 0 ? budgetMs - _tickSw.Elapsed.TotalMilliseconds : 0;
                if (i > 0 && budgetMs > 0 && remaining <= 0) break;

                int slicesBefore = _pipeline.SlicesThisRound;
                int stepsBefore = _pipeline.StepsDoneThisRound;

                var result = _pipeline.RunSlice(remaining);

                // 这一片里可能刚好开了新一轮（RunSlice 内部会 BeginRun 并把计数归零），
                // 此时差值会是负数，直接取新值。
                int slices = _pipeline.SlicesThisRound - slicesBefore;
                if (slices < 0) slices = _pipeline.SlicesThisRound;
                int steps = _pipeline.StepsDoneThisRound - stepsBefore;
                if (steps < 0) steps = _pipeline.StepsDoneThisRound;

                LastTickSlices += slices;
                LastTickSteps += steps;

                if (result == SliceResult.Failed)
                {
                    RunError = _pipeline.RunError != null ? _pipeline.RunError.Message : "运行失败。";
                    if (!_errorLogged)
                    {
                        _errorLogged = true;
                        Debug.LogError($"[FlowKit] {name} 连续运行中止：\n{RunError}", this);
                        if (_pipeline.RunError != null) Debug.LogException(_pipeline.RunError, this);
                    }
                    StopByError();
                    break;
                }

                if (result == SliceResult.Suspended)
                {
                    // 本轮没跑完，游标留在 Pipeline 里，下一帧接着来。
                    break;
                }

                // 一轮完整跑完
                RoundCount++;
                LastTickRounds++;
                RoundCompleted?.Invoke(_pipeline, _pipeline.LastRoundSkipped);

                if (_pipeline.TakeStopRequest())
                {
                    _paused = true;
                    break;
                }

                _nextRoundAt = nowSeconds + roundInterval;

                if (budgetMs > 0 && _tickSw.Elapsed.TotalMilliseconds >= budgetMs) break;
                if (roundInterval > 0) break;
            }

            _tickSw.Stop();
            LastTickMilliseconds = _tickSw.Elapsed.TotalMilliseconds;
        }

        /// <summary>上一次推进是否发生了跨片（同一轮被切成多片）。</summary>
        public bool LastTickSliced => LastTickSlices > 1;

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
            if (step == null) return;
            LastTickSteps++;

            if (_profilingOn)
            {
                Profiler.EndSample();
                _profilingOn = false;
            }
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
            // Play 下 Start 不会再跑：Continuous 要重新起跑，否则组件启用了也没人推进。
            if (IsReady && mode == RunMode.Continuous) StartContinuous();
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
