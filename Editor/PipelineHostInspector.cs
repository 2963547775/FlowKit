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
        private static readonly GUIContent StageLabel = new GUIContent("阶段数");

        private static Type[] _stepTypes;
        private static string[] _stepNames;

        /// <summary>菜单里点完后，下一帧真正插入的类型。</summary>
        private Type _pendingAdd;

        /// <summary>拖动滑条时会连续改值，静默这么久再重算。</summary>
        private const double RerunDelay = 0.3;

        private double _lastChangeAt;
        private StepBase _pendingStep;
        private bool _pendingStructural;
        private bool _pendingAny;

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
            EditorGUILayout.PropertyField(serializedObject.FindProperty("stagesPerFrame"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("logReportOnComplete"));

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

        // ============================ 运行状态（只读） ============================

        private void DrawRuntimeStatus(PipelineHost host)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("FlowKit 运行状态", EditorStyles.boldLabel);

            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "编辑器模式：点下面的按钮装配并跑一次，不用进 Play。\n" +
                    "结果会留在场景里，再点一次会先释放上一次再重建。",
                    MessageType.Info);

                if (GUILayout.Button("编辑器里装配并跑一次", GUILayout.Height(24)))
                {
                    host.Build();
                    if (host.IsReady) host.RunAll();
                    Repaint();
                }
            }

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

            DrawSummary(p);
            EditorGUILayout.Space(4);
            DrawStages(p);
            DrawFooter(p, host);

            if (Application.isPlaying && p.IsRunning) Repaint();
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

            for (int s = 0; s < stages.Count; s++)
            {
                bool current = p.IsRunning && p.CurrentStage == s;
                bool done = p.IsRunComplete || (p.IsRunning && p.CurrentStage > s);

                string mark = current ? "→" : done ? "✓" : " ";
                EditorGUILayout.LabelField(mark + " 阶段 " + s, EditorStyles.boldLabel);

                var steps = stages[s];
                EditorGUI.indentLevel++;
                for (int i = 0; i < steps.Count; i++)
                    DrawStep(steps[i]);
                EditorGUI.indentLevel--;
            }
        }

        private static void DrawStep(StepBase step)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(step.Name, GUILayout.Width(160));
                GUILayout.Label(step.LastMilliseconds.ToString("F3") + " ms", EditorStyles.miniLabel, GUILayout.Width(84));
                GUILayout.Label(DescribeSlots(step), EditorStyles.miniLabel);
            }
        }

        private static string DescribeSlots(StepBase step)
        {
            var sb = new StringBuilder(64);

            sb.Append("读[");
            AppendNames(sb, step.Reads, step);
            sb.Append("]  写[");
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
