using Tsui.ProfilerInsight.Preview;
using Unity.Profiling;
using Unity.Profiling.Editor;

namespace Tsui.ProfilerInsight.UI
{
    [ProfilerModuleMetadata("Insight")]
    public sealed class InsightProfilerModule : ProfilerModule
    {
        private readonly MockInsightDataProvider data = new MockInsightDataProvider();

        public InsightProfilerModule()
            // 预览暂用 Main Thread，真机连接时可用的计数器留到 M1 验证。
            : base(new[] { new ProfilerCounterDescriptor("Main Thread", ProfilerCategory.Internal) },
                ProfilerModuleChartType.Line)
        {
        }

        public override ProfilerModuleViewController CreateDetailsViewController()
        {
            return new InsightViewController(ProfilerWindow, data);
        }
    }
}
