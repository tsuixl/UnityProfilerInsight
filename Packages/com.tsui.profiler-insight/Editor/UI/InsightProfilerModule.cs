using Tsui.ProfilerInsight.Core;
using Unity.Profiling;
using Unity.Profiling.Editor;

namespace Tsui.ProfilerInsight.UI
{
    [ProfilerModuleMetadata("Insight")]
    public sealed class InsightProfilerModule : ProfilerModule
    {
        public InsightProfilerModule()
            : base(new[]
                {
                    new ProfilerCounterDescriptor("CPU Time", ProfilerCategory.Scripts),
                    new ProfilerCounterDescriptor("Stutter", ProfilerCategory.Scripts)
                },
                ProfilerModuleChartType.StackedTimeArea)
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
