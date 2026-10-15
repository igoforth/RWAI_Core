namespace AICore;

// A recurring action on the game thread, scheduled by real time.
// - updateIntervalFunc returns the seconds between invocations
// - startImmediately runs the action on the first tick instead of after one interval
// - now is the clock the scheduler compares NextUpdateTime against, in seconds
public sealed class UpdateTaskTime(Func<float> updateIntervalFunc, Action action, bool startImmediately, float now)
{
    public float NextUpdateTime { get; set; } = startImmediately ? now : now + updateIntervalFunc();
    public Func<float> UpdateIntervalFunc { get; } = updateIntervalFunc;
    public Action Action { get; } = action;
}
