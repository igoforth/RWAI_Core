using AICore.Profiles;

namespace AICore.Tests;

public class StartingStoryLayoutTests
{
    [Fact]
    public void The_pulse_stays_visible()
    {
        for (var t = 0f; t < 5f; t += 0.05f)
        {
            var alpha = StartingStoryLayout.Pulse(t);
            Assert.InRange(alpha, 0.35f, 1f);
        }
    }
}
