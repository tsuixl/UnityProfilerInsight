using Tsui.ProfilerInsight.Core;
using Unity.Profiling;
using Unity.Profiling.Editor;

namespace Tsui.ProfilerInsight.UI
{
    [ProfilerModuleMetadata("Insight")]
    public sealed class InsightProfilerModule : ProfilerModule
    {
        public InsightProfilerModule()
            : base(new[] { new ProfilerCounterDescriptor("Main Thread", ProfilerCategory.Internal) },
                ProfilerModuleChartType.Line)
        {
        }

        public override ProfilerModuleViewController CreateDetailsViewController()
        {
            var session = InsightSession.Current;
            return new InsightViewController(ProfilerWindow, session.Data, () => session.MonitoringEnabled,
                enabled => session.MonitoringEnabled = enabled);
        }
    }
}
