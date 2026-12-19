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
        private InsightRootView root;
        private IVisualElementScheduledItem frameRangeUpdate;

        public InsightViewController(ProfilerWindow profilerWindow, IInsightDataProvider data)
            : base(profilerWindow)
        {
            this.data = data;
        }

        protected override VisualElement CreateView()
        {
            root = new InsightRootView(data);
            if (root.Element is HelpBox)
                return root.Element;

            root.GoToFrameRequested += GoToFrame;
            ProfilerWindow.SelectedFrameIndexChanged += root.SetSelectedFrame;
            root.SetSelectedFrame(ProfilerWindow.selectedFrameIndex);
            RefreshFrameRange();
            // 用户锁定选中帧时，录制仍可能覆盖掉更早的帧。
            frameRangeUpdate = root.Element.schedule.Execute(RefreshFrameRange).Every(250);
            return root.Element;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && root != null)
            {
                frameRangeUpdate?.Pause();
                ProfilerWindow.SelectedFrameIndexChanged -= root.SetSelectedFrame;
                root.GoToFrameRequested -= GoToFrame;
                root = null;
            }

            base.Dispose(disposing);
        }

        private void RefreshFrameRange()
        {
            root.SetAvailableFrames(ProfilerWindow.firstAvailableFrameIndex, ProfilerWindow.lastAvailableFrameIndex);
        }

        private void GoToFrame(long frameIndex)
        {
            RefreshFrameRange();
            if (root.CanGoToFrame(frameIndex))
                ProfilerWindow.selectedFrameIndex = frameIndex;
        }
    }
}
