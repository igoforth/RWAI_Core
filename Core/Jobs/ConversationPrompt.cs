using AICore.Conversations;

namespace AICore.Jobs;

// The facts of the moment, in the game's language (CONVERSATION.md 23): the cards, where and when, how each speaker
// stands and how one sees another, the pair's past talks and what each might bring up as numbered items, what
// happens and how it ends, and the escalations when there is a choice of one. The reactions and opinion ranges live in
// the shape alone, never here.
public static class ConversationPrompt
{
    public static string Build(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var parts = new[] { Cards(facts), Now(facts), Topics(facts), Moment(facts), Escalations(facts) };
        return string.Join("\n\n", parts.Where(part => part.Length > 0)).Trim();
    }

    // Each speaker's card, by pawn id, then the one spoken of who takes no part, with who it is to the colony and what it
    // did just before.
    public static string Cards(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var blocks = new List<string>();
        foreach (var (speaker, i) in facts.Speakers.Select((s, i) => (s, i)).OrderBy(pair => pair.s.Pawn))
        {
            var card = facts.Render(speaker.Card);
            blocks.Add(card.Length > 0
                ? Prompts.Text(Prompts.Talk.ConverseCard, facts.Label(i), speaker.Gender ?? "-", speaker.Age, card)
                : Prompts.Text(Prompts.Talk.ConverseCardBare, facts.Label(i), speaker.Gender ?? "-", speaker.Age));
        }
        if (facts.Trigger.About is { } about)
        {
            var name = about.Name.Trim();
            var card = facts.Render(about.Card);
            if (card.Length == 0) card = "-";
            var lines = new List<string>
            {
                string.IsNullOrEmpty(about.Gender)
                    ? Prompts.Text(Prompts.Talk.ConverseAbout, name, card)
                    : Prompts.Text(Prompts.Talk.ConverseAboutGender, name, about.Gender, card),
            };
            if (facts.Render(about.Side) is { Length: > 0 } side) lines.Add(Prompts.Text(Prompts.Talk.ConverseAboutSide, name, side));
            if (about.Did is { Count: > 0 } did) lines.Add(Prompts.Text(Prompts.Talk.ConverseAboutDid, name, Prompts.ListAnd(did.Select(facts.Render))));
            blocks.Add(string.Join('\n', lines));
        }
        return string.Join("\n\n", blocks);
    }

    // The scene, what the speakers lately shared, how each is right now, and how one sees another.
    public static string Now(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var lines = new List<string>();
        if (facts.Render(facts.Job.Scene) is { Length: > 0 } scene) lines.Add(Prompts.Text(Prompts.Talk.ConverseScene, scene));
        if (facts.Render(facts.Job.Shared) is { Length: > 0 } shared) lines.Add(Prompts.Text(Prompts.Talk.ConverseShared, shared));
        for (var i = 0; i < facts.Speakers.Count; i++)
        {
            if (facts.Render(facts.Speakers[i].Situation) is { Length: > 0 } situation)
                lines.Add(Prompts.Text(Prompts.Talk.ConverseSituation, facts.Label(i), situation));
        }
        foreach (var impression in facts.Job.Impressions ?? [])
            lines.Add(Prompts.Text(Prompts.Talk.ConverseImpression, facts.Label(impression.From), facts.Label(impression.To), facts.Render(impression.Text)));
        return string.Join('\n', lines);
    }

    // The pair's past talks, then for each speaker who has any the items it might bring up, all numbered as the reply's
    // topics names them.
    public static string Topics(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var blocks = new List<string>();
        if (facts.Talked.Count > 0)
        {
            var shown = facts.Talked.Select((text, k) => Prompts.Text(Prompts.Talk.ConverseTalkedItem, facts.TalkedIds[k], text));
            blocks.Add(string.Join('\n', shown.Prepend(Prompts.Text(Prompts.Talk.ConverseTalkedHead))));
        }
        for (var speaker = 0; speaker < facts.Speakers.Count; speaker++)
        {
            var shown = new List<string>();
            for (var k = 0; k < facts.TopicOrder.Count; k++)
            {
                var topic = facts.Topics[facts.TopicOrder[k]];
                if (topic.Speaker != speaker) continue;
                var label = facts.Render(topic.Label);
                var text = facts.Render(topic.Text);
                shown.Add(label.Length > 0
                    ? Prompts.Text(Prompts.Talk.ConverseTopic, facts.TopicIds[k], label, text)
                    : Prompts.Text(Prompts.Talk.ConverseTopicBare, facts.TopicIds[k], text));
            }
            if (shown.Count > 0) blocks.Add(string.Join('\n', shown.Prepend(Prompts.Text(Prompts.Talk.ConverseTopicsHead, facts.Label(speaker)))));
        }
        return string.Join("\n\n", blocks);
    }

    // What happens, how each speaker of a remark took it in, who else hears it, and the ending the game decided.
    public static string Moment(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var trigger = facts.Trigger;
        var lines = new List<string> { Prompts.Text(Prompts.Talk.ConverseSeed, facts.Render(trigger.Seed)) };
        foreach (var perceived in trigger.Perceived ?? [])
        {
            var key = perceived.Felt ? Prompts.Talk.ConverseFelt : perceived.Saw ? Prompts.Talk.ConverseSaw : Prompts.Talk.ConverseHeard;
            lines.Add(Prompts.Text(key, facts.Label(perceived.Speaker)));
        }
        if (facts.Job.Listeners.Count > 0)
        {
            var heard = facts.Job.Listeners.Select(listener =>
            {
                var note = facts.Render(listener.Note);
                return note.Length > 0 ? $"{listener.Name.Trim()} ({note})" : listener.Name.Trim();
            });
            lines.Add(Prompts.Text(Prompts.Talk.ConverseHearing, Prompts.ListComma(heard)));
        }
        if (trigger.Ending is { } ending)
            lines.Add(Ending(ending, facts.Label(0), facts.Label(facts.Labels.Count > 1 ? 1 : 0)));
        return string.Join('\n', lines);
    }

    // How it ends, stated with the names: the initiator is the one who started the talk, the recipient the other.
    public static string Ending(ConversationEnding ending, string initiator, string recipient) => ending switch
    {
        ConversationEnding.SocialFight => Prompts.Text(Prompts.Talk.ConverseEndingBlows),
        ConversationEnding.RomanceAccepted => Prompts.Text(Prompts.Talk.ConverseEndingRomanceAccepted, recipient, initiator),
        ConversationEnding.RomanceRebuffed => Prompts.Text(Prompts.Talk.ConverseEndingRomanceRebuffed, recipient, initiator),
        ConversationEnding.ProposalAccepted => Prompts.Text(Prompts.Talk.ConverseEndingProposalAccepted, initiator, recipient),
        ConversationEnding.ProposalRejected => Prompts.Text(Prompts.Talk.ConverseEndingProposalRejected, initiator, recipient),
        ConversationEnding.BrokeUp => Prompts.Text(Prompts.Talk.ConverseEndingBrokeUp, initiator, recipient),
        ConversationEnding.TalkedOut => Prompts.Text(Prompts.Talk.ConverseEndingTalkedOut, initiator, recipient),
        ConversationEnding.Recruited => Prompts.Text(Prompts.Talk.ConverseEndingRecruited, recipient),
        ConversationEnding.ResistanceBroken => Prompts.Text(Prompts.Talk.ConverseEndingResistanceBroken, recipient),
        ConversationEnding.ResistanceWorn => Prompts.Text(Prompts.Talk.ConverseEndingResistanceWorn, recipient),
        _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, "unknown ending"),
    };

    // The escalations to choose from with what each means, or nothing when there is no choice of one.
    public static string Escalations(ConversationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.AsksEscalation) return "";
        var words = facts.Trigger.Escalations.Select(escalation => "- " + Prompts.Text(escalation switch
        {
            ConversationEscalation.ColdShoulder => Prompts.Talk.ConverseColdShoulder,
            ConversationEscalation.SocialFight => Prompts.Talk.ConverseSocialFight,
            _ => Prompts.Talk.ConverseNone,
        }, ConversationWords.Of(escalation)));
        return string.Join('\n', words.Prepend(Prompts.Text(Prompts.Talk.ConverseEscalationsHead)));
    }
}
