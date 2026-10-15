using UnityEngine;
using Verse;

namespace AICore;

// What the player reads before a hosted provider is used: what leaves the computer, whose terms apply, that the
// plan is their own and the mod charges nothing, and the one choice they make here, whether memories may be
// sorted on their own while they play. Shown once per notice version; a newer version shows again.
public sealed class ProviderNotice : Notice
{
    public const int Version = 1;

    private readonly AICoreSettings settings;
    private readonly Action onContinue;
    private bool allowBackground;

    public ProviderNotice(ModelProvider provider, AICoreSettings settings, Action onContinue)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
        this.onContinue = onContinue;
        allowBackground = settings.AllowBackgroundProviderUse;
        var name = ProviderName(provider);
        Title = "RWAI_ProviderNoticeTitle".Translate(PlanName(provider));
        Body = "RWAI_ProviderNoticeBody".Translate(name, TermsFor(provider), name);
        Buttons =
        [
            new NoticeButton(ContinueLabel(provider), Accept),
            new NoticeButton("RWAI_Cancel".Translate(), () => { }),
        ];
    }

    public override Vector2 InitialSize => new(640f, 620f);
    protected override string? Title { get; }
    protected override string Body { get; }
    protected override float ExtraContentHeight => 32f;
    protected override IReadOnlyList<NoticeButton> Buttons { get; }
    protected override NoticeButton? CancelButton => Buttons[^1];

    // Whether the player still has to read this version before the provider is used.
    public static bool Needed(AICoreSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.AcceptedProviderNotice < Version;
    }

    public static void Show(ModelProvider provider, AICoreSettings settings, Action onContinue) =>
        Find.WindowStack.Add(new ProviderNotice(provider, settings, onContinue));

    public static string ProviderName(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "ChatGPT",
        ModelProvider.ClaudeCode => "Claude Code",
        _ => "RWAI_ProviderLocal".Translate(),
    };

    // What the player pays for, as the title names it.
    public static string PlanName(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "RWAI_ProviderPlanChatGpt".Translate(),
        ModelProvider.ClaudeCode => "RWAI_ProviderPlanClaude".Translate(),
        _ => "RWAI_ProviderLocal".Translate(),
    };

    // OpenAI's guidelines name the button; other providers get the plain word.
    public static string ContinueLabel(ModelProvider provider) =>
        provider == ModelProvider.ChatGpt ? "RWAI_ContinueWithChatGpt".Translate() : "RWAI_Continue".Translate();

    private static string TermsFor(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "RWAI_ProviderTermsChatGpt".Translate(),
        ModelProvider.ClaudeCode => "RWAI_ProviderTermsClaudeCode".Translate(),
        _ => "",
    };

    protected override void DoExtraContents(Rect rect) =>
        Widgets.CheckboxLabeled(rect, "RWAI_ProviderNoticeConsent".Translate(), ref allowBackground);

    private void Accept()
    {
        settings.AllowBackgroundProviderUse = allowBackground;
        settings.AcceptedProviderNotice = Version;
        settings.Write();
        onContinue();
    }
}
