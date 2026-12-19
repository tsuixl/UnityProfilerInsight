// 在 Play Mode 中定期制造卡顿，供手动验证 Profiler Insight。
using System;
using System.Diagnostics;
using UnityEngine;

public sealed class StutterGenerator : MonoBehaviour
{
    private const float IntervalSeconds = 3;
    private const int SingleFrameMs = 80;
    private const int ConsecutiveFrameCount = 3;
    private const int ConsecutiveFrameMs = 60;
    private const int AllocationFrameMs = 40;
    private const int AllocationBytes = 8 * 1024 * 1024;
    private const int AllocationStride = 4096;

    private float nextStutterTime;
    private int nextPattern;
    private int consecutiveFramesRemaining;

    [RuntimeInitializeOnLoadMethod]
    private static void Create()
    {
        var generator = new GameObject(nameof(StutterGenerator), typeof(StutterGenerator));
        DontDestroyOnLoad(generator);
    }

    private void OnEnable()
    {
        nextStutterTime = Time.realtimeSinceStartup + IntervalSeconds;
    }

    private void Update()
    {
        if (consecutiveFramesRemaining > 0)
        {
            consecutiveFramesRemaining--;
            BusyWait(ConsecutiveFrameMs);
            return;
        }

        if (Time.realtimeSinceStartup < nextStutterTime)
            return;

        nextStutterTime = Time.realtimeSinceStartup + IntervalSeconds;
        switch (nextPattern)
        {
            case 0:
                BusyWait(SingleFrameMs);
                break;
            case 1:
                consecutiveFramesRemaining = ConsecutiveFrameCount - 1;
                BusyWait(ConsecutiveFrameMs);
                break;
            case 2:
                var memory = new byte[AllocationBytes];
                for (var offset = 0; offset < memory.Length; offset += AllocationStride)
                    memory[offset] = 1;
                BusyWait(AllocationFrameMs);
                GC.KeepAlive(memory);
                break;
        }

        nextPattern = (nextPattern + 1) % 3;
    }

    private static void BusyWait(int milliseconds)
    {
        var end = Stopwatch.GetTimestamp() + (long)(milliseconds * (Stopwatch.Frequency / 1000.0));
        while (Stopwatch.GetTimestamp() < end)
        {
        }
    }
}
