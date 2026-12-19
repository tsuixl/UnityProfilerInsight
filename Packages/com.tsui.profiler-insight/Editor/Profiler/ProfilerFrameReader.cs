using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;
using UnityEditor.Profiling;

namespace Tsui.ProfilerInsight.Profiler
{
    internal static class ProfilerFrameReader
    {
        internal const int MaxNodeCount = 20000;
        // UI Toolkit 构建和展开树时也会递归，限制深度以避免深度录制导致栈溢出。
        private const int MaxTreeDepth = 256;

        public static FrameSnapshot Read(HierarchyFrameDataView view, FrameTiming timing, int excludedRootMarkerId)
        {
            var rootId = view.GetRootItemID();
            if (rootId == HierarchyFrameDataView.invalidSampleId)
                return null;

            var rootChildren = new List<int>();
            view.GetItemChildren(rootId, rootChildren);
            if (excludedRootMarkerId != FrameDataView.invalidMarkerId)
                rootChildren.RemoveAll(id => view.GetItemMarkerID(id) == excludedRootMarkerId);

            long gcAllocBytes = 0;
            foreach (var id in rootChildren)
                gcAllocBytes += ReadGcAlloc(view, id);

            var remainingNodes = MaxNodeCount;
            var isTruncated = false;
            var roots = ReadNodes(view, rootChildren, 1, ref remainingNodes, ref isTruncated);
            return new FrameSnapshot
            {
                FrameIndex = view.frameIndex,
                FrameMs = timing.FrameMs,
                FrameStartMs = timing.FrameStartMs,
                EditorLoopMs = timing.EditorLoopMs,
                GcAllocBytes = gcAllocBytes,
                Roots = roots,
                IsTruncated = isTruncated
            };
        }

        private static List<SampleNode> ReadNodes(HierarchyFrameDataView view, List<int> ids, int depth,
            ref int remainingNodes, ref bool isTruncated)
        {
            var nodes = new List<SampleNode>();
            // 视图已按 Total 时间降序排列，优先保留较重的分支。
            foreach (var id in ids)
            {
                if (remainingNodes == 0)
                {
                    isTruncated = true;
                    break;
                }

                remainingNodes--;
                var node = new SampleNode
                {
                    Name = view.GetItemName(id),
                    TotalMs = view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnTotalTime),
                    SelfMs = view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnSelfTime),
                    Calls = (int)view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnCalls),
                    GcAllocBytes = ReadGcAlloc(view, id)
                };
                nodes.Add(node);

                if (!view.HasItemChildren(id))
                    continue;

                if (depth == MaxTreeDepth || remainingNodes == 0)
                {
                    isTruncated = true;
                    continue;
                }

                var children = new List<int>();
                view.GetItemChildren(id, children);
                node.Children = ReadNodes(view, children, depth + 1, ref remainingNodes, ref isTruncated);
            }

            return nodes;
        }

        private static long ReadGcAlloc(HierarchyFrameDataView view, int id)
        {
            return (long)view.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnGcMemory);
        }
    }
}
