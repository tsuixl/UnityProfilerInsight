using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Profiler;
using Unity.Profiling;
using Unity.Profiling.Editor;

namespace Tsui.ProfilerInsight.UI
{
    [ProfilerModuleMetadata("Insight")]
    public sealed class InsightProfilerModule : ProfilerModule
    {
        private readonly IInsightDataProvider data = new ProfilerInsightDataProvider(new UnityProfilerDataSource());

        public InsightProfilerModule()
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
