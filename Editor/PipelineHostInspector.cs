using System;
using System.Collections.Generic;
using System.Text;
using FlowKit.Unity;
using UnityEditor;
using UnityEngine;

namespace FlowKit.Editor
{
    /// <summary>
    /// PipelineHost 面板。
    /// 步骤列表自己画：每个元素显示类型名、可展开改参数、可上移下移删除；
    /// 底部「添加步骤」弹出 Unity 原生右键菜单，点类型名就加进去。
    /// 不用 Unity 自带的 SerializeReference 圆点（Unity 6 里常常不出现）。
    /// </summary>
    [CustomEditor(typeof(PipelineHost), true)]
    public class PipelineHostInspector : UnityEditor.Editor
    {
        private static readonly GUIContent StatusLabel = new GUIContent("状态");
        private static readonly GUIContent StepsLabel = new GUIContent("步骤数");
        private static readonly GUIContent TimingLabel = new GUIContent("时序", "本帧花了多少、切成几片、跨没跨帧。数字全是只读观测。");

        // 条与配色。深色/浅色皮肤都能看清，不做皮肤分支。
        private static readonly Color TrackColor = new Color(0f, 0f, 0f, 0.18f);
        private static readonly Color NormalColor = new Color(0.25f, 0.55f, 0.90f);
        private static readonly Color WarnColor = new Color(0.95f, 0.72f, 0.20f);
        private static readonly Color OverColor = new Color(0.86f, 0.28f, 0.22f);
        private static readonly Color DisabledColor = new Color(0.45f, 0.45f, 0.45f);
        private static readonly GUIContent StageLabel = new GUIContent("阶段数");

        private static Type[] _stepTypes;
        private static string[] _stepNames;

        /// <summary>菜单里点完后，下一帧真正插入的类型。</summary>
        private Type _pendingAdd;

        /// <summary>拖动滑条时会连续改值，静默这么久再重算。</summary>
        private const double RerunDelay = 0.3;

        /// <summary>自动重绘的最小间隔。连续运行每 tick 都在动，不节流会一直重画整个面板。</summary>
        private const double AutoRepaintInterval = 0.1;

        private static double _lastAutoRepaint;

        /// <summary>节流后的 Repaint，只给"状态在变所以想刷新"的地方用。</summary>
        private void AutoRepaint()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastAutoRepaint < AutoRepaintInterval) return;
            _lastAutoRepaint = now;
            Repaint();
        }

        private double _lastChangeAt;
        private StepBase _pendingStep;
        private bool _pendingStructural;
        private bool _pendingAny;

        /// <summary>全局槽面板的展开状态。进程级信息，折叠偏好跨宿主共用一份。</summary>
        private static bool _showGlobals;

        private void OnEnable()
        {
            EditorApplication.update += OnEditorUpdate;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
        }

        /// <summary>改参数后的防抖重算。不能每帧都跑，拖动滑条时每帧都在改值。</summary>
        private void OnEditorUpdate()
        {
            if (!_pendingAny) return;
            if (EditorApplication.timeSinceStartup - _lastChangeAt < RerunDelay) return;

            _pendingAny = false;

            var host = target as PipelineHost;
            bool structural = _pendingStructural;
            StepBase step = _pendingStep;
            _pendingStructural = false;
            _pendingStep = null;

            if (host == null || Application.isPlaying)
                return;

            // 参数变化要不要立刻重算，由步骤自己说了算；结构变化和「还没跑过」没得选。
            if (!structural && step != null && !step.livePreview)
                return;

            bool hasRun = host.Pipeline != null && host.Pipeline.RunCount > 0;
            bool rebuild = structural || step == null || step.rebuildOnPreview;

            if (host.mode == RunMode.Continuous)
            {
                // 连续运行由驱动推进，这里只负责重建，绝不插手 Run——
                // 半轮进行中调 RunAll 会撞上"本轮还没跑完"。
                host.ReleasePipeline();
                host.Build();
                if (host.IsReady) host.StartContinuous();
                Repaint();
                return;
            }

            if (rebuild || !hasRun || !host.IsReady)
            {
                // 结构变了、步骤要求改参数即重建、从没跑过，或还没装配：整条重建再跑。
                if (!host.IsReady || rebuild) host.Build();
                if (host.IsReady) host.RunAll();
            }
            else if (!host.RunFrom(step))
            {
                // 局部失败（比如这个步骤已经不属于当前流程），退回全量。
                host.Build();
                if (host.IsReady) host.RunAll();
            }

            Repaint();
        }

        private void MarkStepDirty(StepBase step)
        {
            _pendingStep = step;
            _pendingStructural = false;
            _pendingAny = true;
            _lastChangeAt = EditorApplication.timeSinceStartup;
        }

        private void MarkStructuralDirty()
        {
            _pendingStep = null;
            _pendingStructural = true;
            _pendingAny = true;
            _lastChangeAt = EditorApplication.timeSinceStartup;
        }

        /// <summary>扫一遍所有可用的步骤类型：继承 StepBase、非抽象、可序列化。</summary>
        private static void EnsureStepTypes()
        {
            if (_stepTypes != null) return;

            var all = UnityEditor.TypeCache.GetTypesDerivedFrom<StepBase>();
            var list = new List<Type>();

            for (int i = 0; i < all.Count; i++)
            {
                Type t = all[i];
                if (t.IsAbstract || !t.IsSerializable) continue;
                list.Add(t);
            }

            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

            _stepTypes = list.ToArray();
            _stepNames = new string[list.Count];
            for (int i = 0; i < list.Count; i++) _stepNames[i] = list[i].Name;
        }

        public override void OnInspectorGUI()
        {
            var host = (PipelineHost)target;
            EnsureStepTypes();

            serializedObject.Update();

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("asset"),
                new GUIContent("Asset", "可选。填了就跑资产里的步骤，忽略下面的列表。"));
            if (EditorGUI.EndChangeCheck())
                MarkStructuralDirty();

            DrawSteps();

            EditorGUILayout.Space(4);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("mode"));

            if (host.mode == RunMode.Continuous)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("roundsPerFrame"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("frameBudgetMs"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("roundInterval"));
            }
            else
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("stagesPerFrame"));
            }

            EditorGUILayout.PropertyField(serializedObject.FindProperty("logReportOnComplete"));

            // 宿主子类自己声明的字段（框架不认识的那些）补画在这里
            DrawExtraFields();

            // 菜单回调设下的类型，在这里插入
            if (_pendingAdd != null)
            {
                InsertStep(_pendingAdd);
                _pendingAdd = null;
                MarkStructuralDirty();
            }

            serializedObject.ApplyModifiedProperties();

            if (host.asset != null)
            {
                EditorGUILayout.HelpBox(
                    "步骤来自资产「" + host.asset.name + "」，上面的列表这次不生效。",
                    MessageType.None);
            }

            DrawRuntimeStatus(host);
        }

        // ============================ 步骤列表 ============================

        private void DrawSteps()
        {
            SerializedProperty steps = serializedObject.FindProperty("_steps");

            EditorGUILayout.LabelField(new GUIContent("步骤", "列表顺序就是执行顺序。"), EditorStyles.boldLabel);

            if (steps == null)
            {
                EditorGUILayout.HelpBox("找不到 _steps 字段，检查 PipelineHost 是否被改过。", MessageType.Error);
                return;
            }

            if (steps.arraySize == 0)
                EditorGUILayout.HelpBox("还没有步骤。点下面的「添加步骤」。", MessageType.Info);

            int removeAt = -1;
            int moveFrom = -1;
            int moveTo = -1;

            for (int i = 0; i < steps.arraySize; i++)
            {
                SerializedProperty elem = steps.GetArrayElementAtIndex(i);
                StepBase step = elem.managedReferenceValue as StepBase;

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(
                        (step != null ? step.GetType().Name : "（空）"),
                        EditorStyles.boldLabel, GUILayout.MinWidth(140));

                    if (GUILayout.Button("▲", EditorStyles.miniButtonLeft, GUILayout.Width(24)) && i > 0)
                    {
                        moveFrom = i;
                        moveTo = i - 1;
                    }

                    if (GUILayout.Button("▼", EditorStyles.miniButtonMid, GUILayout.Width(24)) && i < steps.arraySize - 1)
                    {
                        moveFrom = i;
                        moveTo = i + 1;
                    }

                    if (GUILayout.Button("✕", EditorStyles.miniButtonRight, GUILayout.Width(24)))
                        removeAt = i;
                }

                // 展开这一步自己的参数
                EditorGUI.indentLevel++;
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(elem, GUIContent.none, true);
                if (EditorGUI.EndChangeCheck() && step != null)
                    MarkStepDirty(step);
                EditorGUI.indentLevel--;
            }

            if (moveFrom >= 0)
            {
                steps.MoveArrayElement(moveFrom, moveTo);
                MarkStructuralDirty();
            }

            if (removeAt >= 0)
            {
                SerializedProperty e = steps.GetArrayElementAtIndex(removeAt);
                e.managedReferenceValue = null;
                steps.DeleteArrayElementAtIndex(removeAt);
                MarkStructuralDirty();
            }

            EditorGUILayout.Space(2);

            if (GUILayout.Button("＋ 添加步骤"))
                ShowAddMenu();
        }

        /// <summary>弹出 Unity 原生右键菜单，列出所有步骤类型。</summary>
        private void ShowAddMenu()
        {
            if (_stepTypes == null || _stepTypes.Length == 0)
            {
                Debug.LogWarning("[FlowKit] 没有可添加的步骤类型：需要继承 StepBase 并标 [Serializable]。");
                return;
            }

            var menu = new GenericMenu();
            for (int i = 0; i < _stepTypes.Length; i++)
            {
                Type t = _stepTypes[i];
                menu.AddItem(new GUIContent(t.Name), false, () =>
                {
                    _pendingAdd = t;
                    Repaint();
                });
            }
            menu.ShowAsContext();
        }

        private void InsertStep(Type t)
        {
            SerializedProperty steps = serializedObject.FindProperty("_steps");
            if (steps == null) return;

            int idx = steps.arraySize;
            steps.InsertArrayElementAtIndex(idx);

            StepBase instance;
            try
            {
                instance = (StepBase)Activator.CreateInstance(t);
            }
            catch (Exception e)
            {
                Debug.LogError("[FlowKit] 创建步骤失败：" + e.Message);
                steps.DeleteArrayElementAtIndex(idx);
                return;
            }

            steps.GetArrayElementAtIndex(idx).managedReferenceValue = instance;
        }

        // ============================ 子类字段 ============================

        /// <summary>已经由本面板亲手画过的字段，补画时要跳过。</summary>
        private static readonly string[] KnownFields =
        {
            "m_Script", "asset", "_steps", "mode", "stagesPerFrame",
            "roundsPerFrame", "frameBudgetMs", "roundInterval", "logReportOnComplete",
        };

        /// <summary>
        /// 把宿主子类自己声明的字段补画出来。
        ///
        /// 本面板是手写的，字段一个个 PropertyField 硬编码画，所以子类新加的字段（比如
        /// SurfaceHost 的相机槽）默认永远不出现——现象是"明明写了 public 字段，面板上没有"，
        /// 而且很容易被误判成没编译。这里统一兜底：除已画的几个之外，顶层字段一律画出来。
        /// 只取顶层（propertyPath 带点的是嵌套或数组元素，交给 PropertyField 自己展开）。
        /// </summary>
        private void DrawExtraFields()
        {
            SerializedProperty it = serializedObject.GetIterator();
            bool any = false;

            while (it.NextVisible(true))
            {
                if (it.propertyPath.IndexOf('.') >= 0) continue;
                if (Array.IndexOf(KnownFields, it.name) >= 0) continue;

                if (!any)
                {
                    EditorGUILayout.Space(4);
                    EditorGUILayout.LabelField("宿主设置", EditorStyles.boldLabel);
                    any = true;
                }

                EditorGUILayout.PropertyField(it, true);
            }
        }

        // ============================ 运行状态（只读） ============================

        /// <summary>编辑器驱动是否在跑这个宿主，以及没跑的原因。</summary>
        private void DrawEditorDriverStatus(PipelineHost host)
        {
            bool driverOn = PipelineHostEditorDriver.Enabled;
            bool willDrive = driverOn && host.isActiveAndEnabled;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("编辑器每帧驱动", GUILayout.Width(120));
                bool on = EditorGUILayout.Toggle(driverOn, GUILayout.Width(20));
                if (on != driverOn)
                {
                    PipelineHostEditorDriver.Enabled = on;
                    PipelineHostEditorDriver.InvalidateCache();
                }
                GUILayout.Label(on ? "开" : "关（Tools/FlowKit/编辑器驱动）", EditorStyles.miniLabel);
            }

            if (host.mode != RunMode.Continuous)
            {
                EditorGUILayout.HelpBox("mode 不是 Continuous，编辑器驱动不会推它。", MessageType.None);
                return;
            }

            if (!willDrive)
                EditorGUILayout.HelpBox("没在跑：组件未启用，或全局驱动开关是关的。", MessageType.None);
        }

        /// <summary>连续运行状态：轮数、是否挂起、停在哪一步。</summary>
        private static void DrawContinuousStatus(PipelineHost host)
        {
            var p = host.Pipeline;
            if (p == null || host.mode != RunMode.Continuous) return;

            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField("连续运行", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("轮数", host.RoundCount.ToString());
            EditorGUILayout.LabelField("状态",
                !host.IsContinuousActive ? "未启动" :
                host.IsPaused ? "已挂起（等 RequestUpdate）" : "运行中");

            // 挂在哪、跨没跨帧由下面的「时序」块回答，这里不再重复。

            if (p.SuspendWasRejected)
                EditorGUILayout.HelpBox(
                    "有步骤请求 Suspend 但被忽略：当前是同步运行或无限预算，没有\"下一次\"可去。",
                    MessageType.Warning);

            if (p.LastRoundSkipped)
                EditorGUILayout.LabelField("上一轮", "被步骤请求提前结束：" + p.LastFlow);

            if (p.SkipWasRejected)
                EditorGUILayout.HelpBox(
                    "有一次 SkipRound 被忽略：下游还有必需读的槽没值。原因：" + p.LastFlowReason, MessageType.Warning);
        }

        private void DrawRuntimeStatus(PipelineHost host)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("FlowKit 运行状态", EditorStyles.boldLabel);

            if (!Application.isPlaying)
            {
                DrawEditorDriverStatus(host);

                if (GUILayout.Button("编辑器里装配并跑一次", GUILayout.Height(24)))
                {
                    host.Build();
                    if (host.IsReady) host.RunAll();
                    Repaint();
                }
            }

            DrawContinuousStatus(host);

            if (!string.IsNullOrEmpty(host.SetupError))
            {
                EditorGUILayout.HelpBox("装配失败：\n" + host.SetupError, MessageType.Error);
                return;
            }

            if (!string.IsNullOrEmpty(host.RunError))
                EditorGUILayout.HelpBox("上次运行失败，本轮已中止：\n" + host.RunError, MessageType.Error);

            var p = host.Pipeline;
            if (p == null)
            {
                EditorGUILayout.HelpBox(
                    Application.isPlaying ? "还没有 Pipeline（Awake 之后才会装配）。" : "还没装配。点上面的按钮。",
                    MessageType.Info);
                return;
            }

            DrawTiming(host, p);
            DrawSummary(p);
            EditorGUILayout.Space(4);
            DrawStages(p);
            DrawGlobals();
            DrawFooter(p, host);

            if (host.IsContinuousActive || (Application.isPlaying && p.IsRunning)) AutoRepaint();
        }

        private static void DrawTiming(PipelineHost host, Pipeline p)
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(TimingLabel, EditorStyles.boldLabel);

            double budget = host.LastTickBudgetMilliseconds;
            double used = host.LastTickMilliseconds;
            int slices = host.LastTickSlices;

            // 跨帧是谁：停在步骤内部，还是停在步骤之间。
            string who = null;
            if (p.SuspendedStep != null)
                who = p.SuspendedStep.Name + " 第 " + Mathf.Max(1, p.SuspendedStep.RunCountThisRound) + " 片";
            else if (p.IsMidRound && p.NextStep != null)
                who = p.NextStep.Name + "（步骤之间）";

            bool sliced = slices > 1 || p.IsMidRound;
            string verdict = sliced
                ? "跨帧：是" + (string.IsNullOrEmpty(who) ? "" : "（" + who + "）")
                : "跨帧：否";

            string text = budget > 0
                ? $"本帧 {used:F2} / {budget:F1} ms　{Mathf.Max(slices, 1)} 片　{verdict}"
                : $"本帧 {used:F2} ms（不限预算）　{Mathf.Max(slices, 1)} 片　{verdict}";

            // 超预算 = 有个不可切的块把这一帧拖长了，这是唯一需要报警的情况。
            var type = (budget > 0 && used > budget) ? MessageType.Warning : MessageType.None;
            EditorGUILayout.HelpBox(text, type);

            float ratio = budget > 0 ? (float)(used / budget) : (used > 0 ? 1f : 0f);
            Color fill = budget <= 0 ? DisabledColor
                : ratio > 0.98f ? OverColor
                : ratio > 0.85f ? WarnColor
                : NormalColor;

            Rect rect = GUILayoutUtility.GetRect(1f, 16f, GUILayout.ExpandWidth(true));
            rect.xMin += 2f; rect.xMax -= 2f; rect.yMin += 2f; rect.yMax -= 2f;
            DrawBar(rect, ratio, fill);

            string detail =
                $"预算 {(budget > 0 ? budget.ToString("F1") + " ms" : "不限")} · 上一片 {p.LastSliceMilliseconds:F2} ms · 本轮 {p.SlicesThisRound} 片 · 本帧 {host.LastTickRounds} 轮 / {host.LastTickSteps} 步";
            EditorGUILayout.LabelField(detail, EditorStyles.miniLabel);

            if (p.SuspendedStep != null && !string.IsNullOrEmpty(p.SuspendedReason)
                && p.SuspendedReason != p.SuspendedStep.Name)
                EditorGUILayout.LabelField("挂起原因：" + p.SuspendedReason, EditorStyles.miniLabel);
        }

        /// <summary>一条横杠。ratio 超出 1 时画满，不溢出。</summary>
        private static void DrawBar(Rect rect, float ratio, Color fill)
        {
            EditorGUI.DrawRect(rect, TrackColor);

            float w = Mathf.Clamp01(ratio) * rect.width;
            if (w > 0f) EditorGUI.DrawRect(new Rect(rect.x, rect.y, w, rect.height), fill);
        }

        private static void DrawSummary(Pipeline p)
        {
            string state;
            if (p.IsRunComplete)
                state = "已完成，共 " + p.RunCount + " 轮";
            else if (p.IsRunning)
                state = "进行中  阶段 " + p.CurrentStage + "/" + p.StageCount + "  进度 " + p.Progress.ToString("P0");
            else
                state = "已装配，尚未开始";

            EditorGUILayout.LabelField(StatusLabel, new GUIContent(state));
            EditorGUILayout.LabelField(StepsLabel, new GUIContent(p.Steps.Count.ToString()));
            EditorGUILayout.LabelField(StageLabel, new GUIContent(p.StageCount.ToString()));
        }

        private static void DrawStages(Pipeline p)
        {
            var stages = p.Stages;

            // 每步耗时占本轮总耗时的比例，用来画条。分母只算本轮真跑过的步。
            double totalMs = 0d;
            for (int s = 0; s < p.Steps.Count; s++) totalMs += p.Steps[s].TotalMillisecondsThisRound;

            for (int s = 0; s < stages.Count; s++)
            {
                bool current = p.IsRunning && p.CurrentStage == s;
                bool done = p.IsRunComplete || (p.IsRunning && p.CurrentStage > s);

                string mark = current ? "→" : done ? "✓" : " ";
                EditorGUILayout.LabelField(mark + " 阶段 " + s, EditorStyles.boldLabel);

                var steps = stages[s];
                EditorGUI.indentLevel++;
                for (int i = 0; i < steps.Count; i++)
                    DrawStep(steps[i], p, totalMs);
                EditorGUI.indentLevel--;
            }
        }

        private static void DrawStep(StepBase step, Pipeline p, double totalMs)
        {
            bool suspended = ReferenceEquals(p.SuspendedStep, step);
            int entries = step.RunCountThisRound;

            using (new EditorGUILayout.HorizontalScope())
            {
                float ratio = totalMs > 0d ? (float)(step.TotalMillisecondsThisRound / totalMs) : 0f;
                Rect barRect = GUILayoutUtility.GetRect(52f, 12f, GUILayout.Width(52f), GUILayout.Height(12f));
                barRect.y += (EditorGUIUtility.singleLineHeight - barRect.height) * 0.5f;
                DrawBar(barRect, ratio, entries > 1 ? WarnColor : NormalColor);

                string name = (suspended ? "█ " : "") + step.Name;
                EditorGUILayout.LabelField(name, suspended ? EditorStyles.boldLabel : EditorStyles.label,
                    GUILayout.Width(150));

                GUILayout.Label(step.TotalMillisecondsThisRound.ToString("F2") + " ms",
                    EditorStyles.miniLabel, GUILayout.Width(62));

                string sliceText = entries <= 0 ? "—" : "×" + entries + (entries > 1 ? "片 ⟳" : "片");
                GUILayout.Label(sliceText, EditorStyles.miniLabel, GUILayout.Width(58));

                string slots = DescribeSlots(step);
                if (suspended) slots += "   ← 挂起中（第 " + Mathf.Max(1, step.SuspendCount) + " 次）";
                GUILayout.Label(slots, EditorStyles.miniLabel);
            }
        }

        private static string DescribeSlots(StepBase step)
        {
            var sb = new StringBuilder(64);

            sb.Append("读[");
            AppendNames(sb, step.Reads, step);
            sb.Append(']');

            // 全局槽单列一组：它不是图上的边，混在读[]里会让人以为有顺序保证
            if (step.ReadsExternal.Count > 0)
            {
                sb.Append("  外[");
                for (int i = 0; i < step.ReadsExternal.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(step.ReadsExternal[i].Name);
                }
                sb.Append(']');
            }

            sb.Append("  写[");
            AppendNames(sb, step.Writes, null);
            sb.Append(']');

            return sb.ToString();
        }

        private static void AppendNames(
            StringBuilder sb,
            System.Collections.Generic.IReadOnlyList<SlotBase> slots,
            StepBase owner)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var slot = slots[i];
                sb.Append(owner != null && owner.IsOptionalRead(slot) ? slot.Name + "?" : slot.Name);
            }
        }

        /// <summary>
        /// 全局槽是进程级的，不属于某一条流程，但没有别的地方能看它。
        /// 只读 + 一个手动清空按钮：编辑器预览不走 RuntimeInitializeOnLoadMethod，需要这个出口。
        /// </summary>
        private void DrawGlobals()
        {
            EditorGUILayout.Space(6);

            GlobalSlotInfo[] rows = FlowGlobals.Snapshot();

            using (new EditorGUILayout.HorizontalScope())
            {
                string title = rows.Length > 0 ? "全局槽（进程级）  " + rows.Length + " 条" : "全局槽（进程级）  空";
                _showGlobals = EditorGUILayout.Foldout(_showGlobals, title, true);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("清空", EditorStyles.miniButton, GUILayout.Width(48f)))
                {
                    FlowGlobals.ClearAll();
                    Repaint();
                }
            }

            if (!_showGlobals) return;

            if (rows.Length == 0)
            {
                EditorGUILayout.LabelField("还没有流程发布全局槽。", EditorStyles.miniLabel);
                return;
            }

            EditorGUI.indentLevel++;
            for (int i = 0; i < rows.Length; i++)
            {
                GlobalSlotInfo row = rows[i];
                int age = row.AgeMilliseconds;
                string ageText = age < 2000 ? age + " ms 前" : (age / 1000f).ToString("F1") + " s 前";

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(row.Name, GUILayout.Width(170f));
                    EditorGUILayout.LabelField(row.ValueType != null ? row.ValueType.Name : "?",
                        EditorStyles.miniLabel, GUILayout.Width(120f));
                    GUILayout.Label("← " + row.OwnerName, EditorStyles.miniLabel, GUILayout.Width(150f));
                    GUILayout.Label(ageText, EditorStyles.miniLabel);
                }
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.LabelField("只读。写入只能由步骤 Publish；写者 Teardown 时条目自动撤走。", EditorStyles.miniLabel);
        }

        private static void DrawFooter(Pipeline p, PipelineHost host)
        {
            EditorGUILayout.Space(6);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("复制报告"))
                    GUIUtility.systemCopyBuffer = p.GetReport();

                if (GUILayout.Button("打印到 Console"))
                    Debug.Log(p.GetReport(), host);
            }
        }
    }
}
