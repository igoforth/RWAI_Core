using System.Collections.Concurrent;
using Verse;

namespace AICore;

// Game-thread dispatcher. Work queued here runs on the next UIRootUpdate (see GenerallTimeUpdates_Patch).
public static class GameThread
{
    private static readonly ConcurrentQueue<Action> actions = new();

    public static Task Perform(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (UnityData.IsInMainThread)
        {
            action();
            return Task.CompletedTask;
        }

        TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        actions.Enqueue(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public static Task<T> Perform<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (UnityData.IsInMainThread)
            return Task.FromResult(action());

        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        actions.Enqueue(() =>
        {
            try
            {
                tcs.SetResult(action());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    internal static void Drain()
    {
        while (actions.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogTool.Error($"Queued game-thread action failed: {ex}");
            }
        }
    }
}
