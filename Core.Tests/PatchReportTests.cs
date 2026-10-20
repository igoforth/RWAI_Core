namespace AICore.Tests;

public class PatchReportTests
{
    [Fact]
    public void A_report_without_failures_names_nothing()
    {
        var report = new PatchReport();
        report.Succeeded();
        Assert.False(report.Failed);
        Assert.Equal(1, report.Applied);
        Assert.Null(report.FeatureList(key => key));
    }

    [Fact]
    public void Failed_features_are_named_once_in_the_order_they_failed()
    {
        var report = new PatchReport();
        report.Add(new PatchFailure("A_Patch", "Verse.Pawn.Kill", "Memories", "boom"));
        report.Add(new PatchFailure("B_Patch", "RimWorld.GlobalControls.GlobalControlsOnGUI", "Badge", "boom"));
        report.Add(new PatchFailure("C_Patch", "RimWorld.Archive.Add", "Memories", "boom"));

        Assert.True(report.Failed);
        Assert.Equal(["Memories", "Badge"], report.Features);
        Assert.True(report.FeatureFailed("Badge"));
        Assert.False(report.FeatureFailed("BioTab"));
        Assert.Equal("memories, badge", report.FeatureList(key => key.ToLowerInvariant()));
    }
}
