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

        Assert.Equal(["seq", "eventSeq", "score", "decay", "openness", "reason"], Keys(salience));
        Assert.All(Keys(stored), key => Assert.True(char.IsLower(key[0]), key));
    }}

public class ConversationShapeTests
{
    [Fact]
    public void A_conversation_reads_as_lines_with_the_speakers_names()
    {
        var payload = new EventPayload.Conversation("interaction", "DeepTalk", 77, 90, new PawnRef(1, "Ada"), [new PawnRef(1, "Ada"), new PawnRef(2, "Bo")],
            null, "Evening.", [new ConversationLine(0, "Sit, \u27e6pawn:2|Bo\u27e7."), new ConversationLine(1, "Thanks."), new ConversationLine(0, "Good.", Thought: true)], [new ConversationSide(1, 0, "deep_talk", 8)], "none");
        var stored = new StoredEvent(5, "t", 100, EventKind.Conversation, 3, 1, payload.ToJson()) { Pawns = [new EventPawn(1, PawnRole.Doer), new EventPawn(2, PawnRole.Subject)] };

        var json = JsonSerializer.Serialize(RwaiBridgeTools.ShapeConversation(stored));

        Assert.Contains("\"lines\":[\"Ada: Sit, Bo.\",\"Bo: Thanks.\",\"Ada (thought): Good.\"]", json, StringComparison.Ordinal);
        Assert.Contains("\"logId\":77", json, StringComparison.Ordinal);
        Assert.Contains("\"from\":\"Bo\",\"to\":\"Ada\"", json, StringComparison.Ordinal);
        Assert.Contains("\"ending\":null", json, StringComparison.Ordinal);
    }
}
