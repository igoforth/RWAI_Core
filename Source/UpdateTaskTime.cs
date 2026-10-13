using UnityEngine;

namespace AICore;

// A recurring action on the game thread, scheduled by real time.
// - updateIntervalFunc returns the seconds between invocations
// - startImmediately runs the action on the first tick instead of after one interval
public sealed class UpdateTaskTime(Func<float> updateIntervalFunc, Action action, bool startImmediately)
{
    public float NextUpdateTime { get; set; } = startImmediately
        ? Time.realtimeSinceStartup
        : Time.realtimeSinceStartup + updateIntervalFunc();
    public Func<float> UpdateIntervalFunc { get; } = updateIntervalFunc;
    public Action Action { get; } = action;
}
