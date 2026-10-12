namespace AICore.Tests;

public class UpdateTaskTests
{
    [Fact]
    public void Immediate_task_is_due_now()
    {
        var ran = false;
        var task = new UpdateTaskTime(() => 5f, () => ran = true, startImmediately: true);
        Assert.Equal(UnityEngine.Time.realtimeSinceStartup, task.nextUpdateTime);
        task.action();
        Assert.True(ran);
    }

    [Fact]
    public void Deferred_task_waits_one_interval()
    {
        var task = new UpdateTaskTime(() => 5f, () => { }, startImmediately: false);
        Assert.Equal(UnityEngine.Time.realtimeSinceStartup + 5f, task.nextUpdateTime);
    }
}
