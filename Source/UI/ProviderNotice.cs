using UnityEngine;
using Verse;

namespace AICore;

// What the player reads before a hosted provider is used: what leaves the computer, whose terms apply, that the
// plan is their own and the mod charges nothing, and that requests go out on their own while they play, which
// Continue allows. Shown once per notice version; a newer version shows again.
public sealed class ProviderNotice : Notice
{
    public const int Version = 6;

    // The first versions that name a kind of data: colonist memories (1), the stories of people (origin, persona, saga),
    // then the artist of an artwork with their story, then a book's texts and what reading it does, and the one who lies
    // in a sarcophagus with their story, then an epitaph's dead with how they died, and a relic with its ideoligion, then
    // colonist conversations. A job that sends one waits on its version, not on a later one that added something else.
    public const int MemoriesVersion = 1;
    public const int StoriesVersion = 2;
    public const int ArtistsVersion = 3;
    public const int BooksVersion = 4;
    public const int BuriedVersion = 4;
    public const int EpitaphsVersion = 5;
    public const int RelicsVersion = 5;
    public const int ConversationsVersion = 6;

    private readonly AICoreSettings settings;
    private readonly Action onContinue;

    public ProviderNotice(ModelProvider provider, AICoreSettings settings, Action onContinue)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
        this.onContinue = onContinue;
        var name = ProviderName(provider);
        Title = "RWAI_ProviderNoticeTitle".Translate(PlanName(provider));
        Body = (provider == ModelProvider.CustomServer ? "RWAI_ProviderNoticeBodyCustom" : "RWAI_ProviderNoticeBody").Translate(name, TermsFor(provider), name);
        Buttons =
        [
            new NoticeButton(ContinueLabel(provider), Accept),
            new NoticeButton("RWAI_Cancel".Translate(), () => { }),
        ];
    }

    public override Vector2 InitialSize => new(640f, 600f);
    protected override string? Title { get; }
    protected override string Body { get; }
    protected override IReadOnlyList<NoticeButton> Buttons { get; }
    protected override NoticeButton? CancelButton => Buttons[^1];

    // Whether the player still has to read this version before the provider is used.
    public static bool Needed(AICoreSettings settings) => !Read(settings, Version);

    // Whether the player has read a version at least as new as this one.
    public static bool Read(AICoreSettings settings, int version)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.AcceptedProviderNotice >= version;
    }

    public static void Show(ModelProvider provider, AICoreSettings settings, Action onContinue) =>
        Find.WindowStack.Add(new ProviderNotice(provider, settings, onContinue));

    public static string ProviderName(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "ChatGPT",
        ModelProvider.ClaudeCode => "Claude Code",
        ModelProvider.CustomServer => "RWAI_ProviderCustom".Translate(),
        _ => "RWAI_ProviderLocal".Translate(),
    };

    // The provider as the object of a sentence ("requests to ...").
    public static string ProviderNameInSentence(ModelProvider provider) =>
        provider == ModelProvider.CustomServer ? "RWAI_ProviderCustomInSentence".Translate() : ProviderName(provider);

    // What the player pays for or runs, as the title names it.
    public static string PlanName(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "RWAI_ProviderPlanChatGpt".Translate(),
        ModelProvider.ClaudeCode => "RWAI_ProviderPlanClaude".Translate(),
        ModelProvider.CustomServer => "RWAI_ProviderPlanCustom".Translate(),
        _ => "RWAI_ProviderLocal".Translate(),
    };

    // OpenAI's guidelines name the button; other providers get the plain word.
    public static string ContinueLabel(ModelProvider provider) =>
        provider == ModelProvider.ChatGpt ? "RWAI_ContinueWithChatGpt".Translate() : "RWAI_Continue".Translate();

    private static string TermsFor(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "RWAI_ProviderTermsChatGpt".Translate(),
        ModelProvider.ClaudeCode => "RWAI_ProviderTermsClaudeCode".Translate(),
        ModelProvider.CustomServer => "RWAI_ProviderTermsCustom".Translate(),
        _ => "",
    };

    private void Accept()
    {
        settings.AcceptedProviderNotice = Version;
        settings.Write();
        onContinue();
    }
}
