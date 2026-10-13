namespace AICore;

public static class Tools
{
    // Fire-and-forget for background work whose failure should be logged, never thrown.
    public static void SafeAsync(Func<Task> function)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await function().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogTool.Error(ex.ToString());
            }
        });
    }
}
