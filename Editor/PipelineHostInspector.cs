using System.Text;
using FlowKit.Unity;
using UnityEditor;
using UnityEngine;

namespace FlowKit.Editor
{
    /// <summary>
    /// PipelineHost 的只读面板：按阶段展示步骤、耗时、读写了哪些槽。
    /// 不改任何状态，也不提供运行按钮——跑不跑由宿主组件自己决定。
    /// </summary>
    [CustomEditor(typeof(PipelineHost), true)]
    public class PipelineHostInspector : UnityEditor.Editor
    {
        private static readonly GUIContent StatusLabel = new GUIContent("状态");
        private static readonly GUIContent StepsLabel = new GUIContent("步骤数");
        private static readonly GUIContent StageLabel = new GUIContent("阶段数");

        public override void OnInspectorGUI()
        {
            var host = (PipelineHost)target;

            // 先让 mode / stagesPerFrame / logReportOnComplete / _steps 按默认方式画
            DrawDefaultInspector();

            if (host.asset != null)
            {
                EditorGUILayout.HelpBox(
                    $"步骤来自资产「{host.asset.name}」，上面直接配的步骤列表这次被忽略。",
                    MessageType.None);
            }

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("FlowKit 运行状态（只读）", EditorStyles.boldLabel);

            if (!string.IsNullOrEmpty(host.SetupError))
            {
                EditorGUILayout.HelpBox("装配失败：\n" + host.SetupError, MessageType.Error);
                return;
            }

            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "阶段划分与每步耗时只在 Play 模式下可见。\n" +
                    "上面列的是你在 Inspector 里配置的步骤；实际执行顺序由框架按声明重排，不是你写的顺序。",
                    MessageType.Info);
                return;
            }

            var p = host.Pipeline;
            if (p == null)
            {
                EditorGUILayout.HelpBox("还没有 Pipeline（Awake 之后才会装配）。", MessageType.Info);
                return;
            }

            DrawSummary(p);
            EditorGUILayout.Space(4);
            DrawStages(p);
            DrawFooter(p, host);

            // 只在真正跨帧跑的时候持续刷新，避免空转重绘整个 Inspector
            if (p.IsRunning) Repaint();
        }

        private static void DrawSummary(Pipeline p)
        {
            string state;
            if (p.IsRunComplete)
                state = $"已完成，共 {p.RunCount} 轮";
            else if (p.IsRunning)
                state = $"进行中  阶段 {p.CurrentStage}/{p.StageCount}  进度 {p.Progress:P0}";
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
                EditorGUILayout.LabelField($"{mark} 阶段 {s}", EditorStyles.boldLabel);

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
                GUILayout.Label($"{step.LastMilliseconds,8:F3} ms", EditorStyles.miniLabel, GUILayout.Width(84));
                GUILayout.Label(DescribeSlots(step), EditorStyles.miniLabel);
            }
        }

        /// <summary>把"读[..] 写[..]"拼成一行，空的一侧照样显示，方便看出这是纯源或纯汇。</summary>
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

        /// <summary>owner 非空时给可选读的槽加 ? 后缀。</summary>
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
