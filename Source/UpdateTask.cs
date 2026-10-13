using UnityEngine;

namespace AICore;

// A recurring action on the game thread, scheduled by real time.
// - updateIntervalFunc returns the seconds between invocations
// - startImmediately runs the action on the first tick instead of after one interval
public struct UpdateTaskTime(Func<float> updateIntervalFunc, Action action, bool startImmediately)
{
    public float nextUpdateTime = startImmediately
        ? Time.realtimeSinceStartup
        : Time.realtimeSinceStartup + updateIntervalFunc();
    public Func<float> updateIntervalFunc = updateIntervalFunc;
    public Action action = action;
}
