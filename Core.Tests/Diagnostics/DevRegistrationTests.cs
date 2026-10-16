using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

// The feed's registration points: what a mod hands the feed and takes back, and how the feed uses it.
public class DevRegistrationTests
{
    [Fact]
    public void A_category_made_without_a_ring_captures_nothing_until_it_has_one()
    {
        var category = new TraceCategory("Unattached");

        Assert.Null(category.Ring);
        Assert.Equal(LogLevel.Off, category.MinLevel);
        Assert.Equal(0, category.Write(LogLevel.Error, "dropped"));
        using (var span = category.Operation($"nothing"))
        {
            Assert.Equal(0, span.Id);
        }
    }

    [Fact]
    public void Enable_returns_one_ring_and_opens_the_categories()
    {
        var ring = DevLog.Enable();
        var category = DevLog.Category("DevRegistrationTests.Enable");

        Assert.Same(ring, DevLog.Enable());
        Assert.Same(ring, DevLog.Ring);
        Assert.True(DevLog.Enabled);
        Assert.Same(ring, category.Ring);
        Assert.NotEqual(LogLevel.Off, category.MinLevel);
    }

    [Fact]
    public void A_board_is_listed_until_its_registration_is_disposed()
    {
        var cancelled = new List<string>();
        DevBoardRow row = new("7", "Kind", "Subject", "12:00:00", "1.0ms", DevBoardOutcome.Pending, "");
        var registration = DevLog.RegisterBoard("DevRegistrationTests.Board", () => new DevBoard([row], null, [], "one queued"), cancelled.Add);

        var board = Assert.Single(DevLog.Boards, b => b.Name == "DevRegistrationTests.Board");
        Assert.Equal("one queued", board.Read().Status);
        Assert.Same(row, board.Read().Queued[0]);
        board.Cancel!("7");
        Assert.Equal(["7"], cancelled);

        registration.Dispose();
        registration.Dispose();
        Assert.DoesNotContain(DevLog.Boards, b => b.Name == "DevRegistrationTests.Board");
    }

    [Fact]
    public void The_header_is_the_feed_line_then_each_section_indented()
    {
        var ring = new TraceRing(8) { Tick = 300 };
        DevBundleSection runtime = new("Runtime", () => ["Online", "tier Small"]);
        DevBundleSection broken = new("Broken", () => throw new InvalidOperationException("no game"));

        var header = DevLogExport.Header(new DateTime(2026, 10, 16, 9, 30, 0, DateTimeKind.Utc), ring, [runtime, broken]);

        Assert.Equal(
        [
            "Exported 2026-10-16 09:30:00Z, game tick 300, ring 8 records, 0 dropped",
            "Runtime",
            "  Online",
            "  tier Small",
            "Broken",
            "  (failed: InvalidOperationException: no game)",
        ], header);
    }

    [Fact]
    public void A_section_is_in_the_bundle_list_until_disposed()
    {
        using (DevLog.RegisterBundleSection("DevRegistrationTests.Section", () => ["line"]))
        {
            Assert.Contains(DevLog.BundleSections, s => s.Title == "DevRegistrationTests.Section");
        }
        Assert.DoesNotContain(DevLog.BundleSections, s => s.Title == "DevRegistrationTests.Section");
    }

    [Fact]
    public async Task Export_writes_the_ring_under_the_sections_into_the_registered_folder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rwai-devreg-" + Guid.NewGuid().ToString("N"));
        var category = DevLog.Category("DevRegistrationTests.Export");
        _ = DevLog.Enable();
        category.MinLevel = LogLevel.Trace;
        try
        {
            using var folder = DevLog.RegisterExportFolder(() => directory);
            using var section = DevLog.RegisterBundleSection("DevRegistrationTests.Export section", () => ["from the mod"]);
            category.Info($"exported record");

            var path = await DevLogExport.Export(DateTime.UtcNow);

            Assert.Equal(directory, Path.GetDirectoryName(path));
            var text = await File.ReadAllTextAsync(path);
            Assert.Contains("DevRegistrationTests.Export section\n  from the mod\n", text, StringComparison.Ordinal);
            Assert.Contains("DevRegistrationTests.Export INFO exported record", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_newest_export_folder_wins_and_disposing_it_restores_the_previous()
    {
        var before = DevLog.ExportFolder;
        Func<string> first = () => "first";
        Func<string> second = () => "second";
        using (DevLog.RegisterExportFolder(first))
        {
            using (DevLog.RegisterExportFolder(second))
            {
                Assert.Same(second, DevLog.ExportFolder);
            }
            Assert.Same(first, DevLog.ExportFolder);
        }
        Assert.Same(before, DevLog.ExportFolder);
    }
}
