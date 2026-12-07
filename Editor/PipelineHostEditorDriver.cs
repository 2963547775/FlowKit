using System;
using System.Collections.Generic;
using FlowKit.Unity;
using UnityEditor;
using UnityEngine;

namespace FlowKit.Editor
{
    /// <summary>
    /// 编辑器模式的每帧驱动。
    ///
    /// 为什么需要它：PipelineHost 是普通 MonoBehaviour，没有 [ExecuteAlways]，
    /// Edit 模式下 Awake/Start/OnDisable 都不会触发；就算加了，Edit 模式的 Update
    /// 也只在场景变化时调一次，不是心跳。所以 Edit 模式的心跳只能由这里提供。
    ///
    /// 它接管了三件事（Edit 模式下没有 MonoBehaviour 生命周期可用）：
    ///   装配  —— 发现 !IsReady 就调 host.Build()
    ///   推进  —— EditorApplication.update 里调 host.TickContinuous()
    ///   释放  —— 域重载 / 进 Play / 退出编辑器 三个时机调 host.ReleasePipeline()
    ///
    /// 释放这三个钩子一个都不能少：ComputeShaderBridge 的 GPU buffer 是原生资源，
    /// 不 Dispose 就会一直挂到进程退出。
    /// </summary>
    [InitializeOnLoad]
    public static class PipelineHostEditorDriver
    {
        private const string EnabledKey = "FlowKit.EditorDriver.Enabled";
        private const double RepaintInterval = 1.0 / 30.0;
        private const int MaxConsecutiveFailures = 3;

        private static readonly List<PipelineHost> Hosts = new List<PipelineHost>();
        private static readonly Dictionary<PipelineHost, int> Failures = new Dictionary<PipelineHost, int>();

        private static bool _cacheValid;
        private static double _lastRepaint;

        static PipelineHostEditorDriver()
        {
            EditorApplication.update += Tick;
            EditorApplication.hierarchyChanged += InvalidateCache;
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseAll;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.quitting += ReleaseAll;
        }

        /// <summary>全局开关。关掉之后编辑器里不再自动推进任何宿主。</summary>
        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledKey, true);
            set => EditorPrefs.SetBool(EnabledKey, value);
        }

        [MenuItem("Tools/FlowKit/编辑器驱动/开启", false, 200)]
        private static void EnableDriver() => Enabled = true;

        [MenuItem("Tools/FlowKit/编辑器驱动/开启", true)]
        private static bool EnableDriverValidate() => !Enabled;

        [MenuItem("Tools/FlowKit/编辑器驱动/关闭", false, 201)]
        private static void DisableDriver() => Enabled = false;

        [MenuItem("Tools/FlowKit/编辑器驱动/关闭", true)]
        private static bool DisableDriverValidate() => Enabled;

        /// <summary>缓存失效，下一次 tick 重新扫场景。</summary>
        public static void InvalidateCache()
        {
            _cacheValid = false;
        }

        private static void EnsureHosts()
        {
            if (_cacheValid) return;

            Hosts.Clear();
            Failures.Clear();

            var found = UnityEngine.Object.FindObjectsByType<PipelineHost>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);

            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] != null) Hosts.Add(found[i]);
            }

            _cacheValid = true;
        }

        private static void Tick()
        {
            if (!Enabled) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            EnsureHosts();

            double now = EditorApplication.timeSinceStartup;
            bool worked = false;

            for (int i = Hosts.Count - 1; i >= 0; i--)
            {
                var host = Hosts[i];

                if (host == null)
                {
                    Hosts.RemoveAt(i);
                    continue;
                }

                if (!host.isActiveAndEnabled) continue;
                if (host.mode != RunMode.Continuous) continue;
                if (IsBlocked(host)) continue;

                try
                {
                    if (!host.IsReady) host.Build();
                    if (!host.IsReady) continue;

                    // Edit 模式没有 Start，连续运行得由这里启动。
                    if (!host.IsContinuousActive)
                    {
                        if (host.IsStoppedByError) continue;   // 出错停掉的别每 tick 重启刷屏
                        host.StartContinuous();
                    }

                    host.TickContinuous(now, host.frameBudgetMs);
                    if (host.LastTickSteps > 0) worked = true;
                }
                catch (Exception e)
                {
                    RegisterFailure(host, e);
                }
            }

            if (worked && now - _lastRepaint >= RepaintInterval)
            {
                _lastRepaint = now;
                SceneView.RepaintAll();
            }
        }

        private static bool IsBlocked(PipelineHost host)
        {
            int count;
            return Failures.TryGetValue(host, out count) && count >= MaxConsecutiveFailures;
        }

        private static void RegisterFailure(PipelineHost host, Exception e)
        {
            int count;
            Failures.TryGetValue(host, out count);
            count++;
            Failures[host] = count;

            if (count < MaxConsecutiveFailures)
            {
                Debug.LogWarning($"[FlowKit] {host.name} 编辑器驱动这一 tick 失败（{count}/{MaxConsecutiveFailures}）：{e.Message}", host);
                return;
            }

            Debug.LogError(
                $"[FlowKit] {host.name} 连续 {count} 次失败，本次编辑器会话不再驱动它。" +
                $"把 mode 改成 Manual 再改回来，或重新打开场景可解除。\n{e}", host);
        }

        /// <summary>放掉所有宿主的 Pipeline。域重载前、进 Play 前、退出编辑器时调。</summary>
        private static void ReleaseAll()
        {
            for (int i = 0; i < Hosts.Count; i++)
            {
                var host = Hosts[i];
                if (host == null || !host.IsReady) continue;

                try
                {
                    host.ReleasePipeline();
                }
                catch (Exception e)
                {
                    Debug.LogError($"[FlowKit] {host.name} 释放失败：{e.Message}", host);
                }
            }

            Failures.Clear();
            _cacheValid = false;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            switch (state)
            {
                case PlayModeStateChange.ExitingEditMode:
                    // 进 Play 之前把编辑模式那一套放掉，避免两套同时推
                    ReleaseAll();
                    break;

                case PlayModeStateChange.EnteredEditMode:
                    InvalidateCache();
                    break;
            }
        }
    }
}