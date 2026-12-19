using UnityEditor;

namespace Tsui.ProfilerInsight.Tests.Preview
{
    internal sealed class InsightTestWindow : EditorWindow
    {
        private static readonly string[] PositionSuffixes = { "x", "y", "w", "h", "z" };

        // Unity 关闭窗口时会把位置写入 EditorPrefs，测试后需删除，避免在本机留下记录。
        public static void CloseAndForget(InsightTestWindow window)
        {
            window.Close();
            var name = typeof(InsightTestWindow).FullName;
            foreach (var suffix in PositionSuffixes)
            {
                EditorPrefs.DeleteKey(name + suffix);
            }
        }
    }
}
