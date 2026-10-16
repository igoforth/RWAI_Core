using System.Text.Json;
using AICore.Bridge;
using AICore.Ledger;

namespace AICore.Bridge.Tests;

public class ReplyShapeTests
{
    private static List<string> Keys(object shape)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(shape));
        return [.. document.RootElement.EnumerateObject().Select(p => p.Name)];
    }

    [Fact]
    public void An_event_carries_its_pawns_by_id_and_role_name()
    {
        var stored = new StoredEvent(5, "t", 100, EventKind.Death, 7, 1, "{}") { Pawns = [new EventPawn(12, PawnRole.Victim), new EventPawn(13, PawnRole.Witness)] };

        var json = JsonSerializer.Serialize(RwaiBridgeTools.ShapeEvent(stored));

        Assert.Contains("\"pawns\":[{\"id\":12,\"role\":\"Victim\"},{\"id\":13,\"role\":\"Witness\"}]", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Ledger_rows_serialise_with_camel_case_keys()
    {
        var salience = RwaiBridgeTools.ShapeSalience(new SalienceRow(9, "t", 12, 5, 6, MemoryDecay.Lasting, "it mattered"));
        var stored = RwaiBridgeTools.ShapeEvent(new StoredEvent(5, "t", 100, EventKind.Death, 7, 1, "{}"));

        Assert.Equal(["seq", "eventSeq", "score", "decay", "reason"], Keys(salience));
        Assert.All(Keys(stored), key => Assert.True(char.IsLower(key[0]), key));
    }
}
