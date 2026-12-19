using System;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.UI.Views;
using Unity.Profiling.Editor;
using UnityEditor;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI
{
    internal sealed class InsightViewController : ProfilerModuleViewController
    {
        private readonly IInsightDataProvider data;
        private readonly Func<bool> getMonitoringEnabled;
        private readonly Action<bool> setMonitoringEnabled;
        private InsightRootView root;
        private IVisualElementScheduledItem controlsUpdate;

        public InsightViewController(ProfilerWindow profilerWindow, IInsightDataProvider data,
            Func<bool> getMonitoringEnabled, Action<bool> setMonitoringEnabled)
            : base(profilerWindow)
        {
            this.data = data;
            this.getMonitoringEnabled = getMonitoringEnabled;
            this.setMonitoringEnabled = setMonitoringEnabled;
        }

        protected override VisualElement CreateView()
        {
            root = new InsightRootView(data, getMonitoringEnabled, setMonitoringEnabled);
            if (root.Element is HelpBox)
                return root.Element;

            root.GoToFrameRequested += GoToFrame;
            ProfilerWindow.SelectedFrameIndexChanged += root.SetSelectedFrame;
            root.SetSelectedFrame(ProfilerWindow.selectedFrameIndex);
            // 用户锁定选中帧时，录制仍可能覆盖掉更早的帧。
            controlsUpdate = root.Element.schedule.Execute(root.RefreshControls).Every(250);
            return root.Element;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && root != null)
            {
                controlsUpdate?.Pause();
                ProfilerWindow.SelectedFrameIndexChanged -= root.SetSelectedFrame;
                root.GoToFrameRequested -= GoToFrame;
                root.Dispose();
                root = null;
            }

            base.Dispose(disposing);
        }

        private void GoToFrame(long frameIndex)
        {
            ProfilerWindow.selectedFrameIndex = frameIndex;
        }
    }
}
