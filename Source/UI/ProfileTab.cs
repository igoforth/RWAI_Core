using AICore.Profiles;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// Where the profile tab's parts go for a given content rect: the pawn's name, the line that says whether its profile
// is being written, and the scrolled sections filling the rest. Each section opens with a header row: the heading on
// the left, its button against the right edge.
public sealed record ProfileTabLayout(Rect Title, Rect Status, Rect Body)
{
    public const float TitleHeight = 32f;
    public const float StatusHeight = 24f;
    public const float Gap = 8f;
    public const float HeaderHeight = 28f;
    public const float SmallButtonWidth = 80f;
    public const float ScrollbarWidth = 16f;

    public static ProfileTabLayout Compute(Rect inRect)
    {
        Rect title = new(inRect.x, inRect.y, inRect.width, TitleHeight);
        Rect status = new(inRect.x, title.yMax, inRect.width, StatusHeight);
        var bodyTop = status.yMax + Gap;
        Rect body = new(inRect.x, bodyTop, inRect.width, Math.Max(0f, inRect.yMax - bodyTop));
        return new ProfileTabLayout(title, status, body);
    }

    // The heading and the button of a section header at y in a view of the given width.
    public static (Rect Label, Rect Button) Header(float width, float y)
    {
        Rect button = new(Math.Max(0f, width - SmallButtonWidth), y + 2f, Math.Min(width, SmallButtonWidth), HeaderHeight - 4f);
        Rect label = new(0f, y, Math.Max(0f, button.x - Gap), HeaderHeight);
        return (label, button);
    }
}

// The Profile tab on every humanlike pawn and its corpse: the pawn's origin (one paragraph), its saga oldest
// first and its persona, each with who wrote it and an Edit button, and the player's notes where an earlier version
// of the tab kept some. Without a part, a plain note and a Write button. It reads through the profile service's
// cache, so a just-saved edit shows at once.
public sealed class ITab_Profile : ITab
{
    public const float Width = 520f;
    public const float Height = 520f;
    public const float Margin = 17f;

    private Vector2 scroll;
    private float contentHeight;

    public ITab_Profile()
    {
        labelKey = "RWAI_ProfileTab";
        size = new Vector2(Width, Height);
    }

    private Pawn? Shown => SelPawn ?? (SelThing as Corpse)?.InnerPawn;

    public override bool IsVisible => Shown is { } pawn && ProfileService.Eligible(pawn) && AICoreMod.Profiles is not null;

    public override void FillTab()
    {
        if (Shown is not { } pawn || AICoreMod.Profiles is not { } profiles) return;
        var layout = ProfileTabLayout.Compute(new Rect(0f, 0f, size.x, size.y).ContractedBy(Margin));
        var id = pawn.thingIDNumber;
        var name = pawn.Name?.ToStringFull ?? pawn.LabelCap;
        // the parts show as stored; any in another language than the game's is queued for its translation
        profiles.Translations.Notice(id);
        var origin = profiles.Origin(id);
        var persona = profiles.Persona(id);
        var saga = profiles.Saga(id);
        var notes = profiles.Notes(id);

        var font = Text.Font;
        Text.Font = GameFont.Medium;
        Widgets.Label(layout.Title, name);
        Text.Font = GameFont.Small;
        GUI.color = Color.gray;
        Widgets.Label(layout.Status, StatusLine(profiles, id, name, origin is null && persona is null && saga is null));
        GUI.color = Color.white;

        var width = layout.Body.width - ProfileTabLayout.ScrollbarWidth;
        Rect view = new(0f, 0f, width, Math.Max(contentHeight, layout.Body.height));
        Widgets.BeginScrollView(layout.Body, ref scroll, view);
        var y = 0f;
        y = DrawOrigin(pawn, name, origin, width, y);
        y = DrawSaga(pawn, name, saga, width, y);
        y = DrawPersona(pawn, name, persona, width, y);
        if (notes is not null) y = DrawNotes(pawn, name, notes, width, y);
        y = ProfileTabSections.Draw(pawn, width, y);
        contentHeight = y;
        Widgets.EndScrollView();
        Text.Font = font;
    }

    private static string StatusLine(ProfileService profiles, int pawn, string name, bool empty)
    {
        if (profiles.IsWriting(pawn)) return "RWAI_ProfileWriting".Translate(name);
        if (profiles.Backlog.IsPending(pawn)) return "RWAI_ProfileWaiting".Translate(name);
        if (profiles.WritingSaga(pawn)) return "RWAI_ProfileSagaWriting".Translate(name);
        return empty ? "RWAI_ProfileNone".Translate(name) : "";
    }

    public static string WrittenBy(ProfileSource source, long tick)
    {
        var when = GameTime.Ago(Math.Max(0, Find.TickManager.TicksGame - tick), DraftLabels.Time);
        return (source == ProfileSource.Player ? "RWAI_ProfileByPlayer" : "RWAI_ProfileByStoryteller").Translate(when);
    }

    // A section header: the heading and, when given, a button; returns whether it was clicked and the y below it.
    public static (bool Clicked, float Y) Header(string heading, string? button, float width, float y)
    {
        var (label, buttonRect) = ProfileTabLayout.Header(width, y);
        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(label, heading);
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        var clicked = button is not null && Widgets.ButtonText(buttonRect, button);
        return (clicked, y + ProfileTabLayout.HeaderHeight);
    }

    public static float Paragraph(string text, float width, float y, bool gray = false)
    {
        var height = Text.CalcHeight(text, width);
        if (gray) GUI.color = Color.gray;
        Widgets.Label(new Rect(0f, y, width, height), text);
        GUI.color = Color.white;
        return y + height;
    }

    private static float DrawOrigin(Pawn pawn, string name, PawnOrigin? origin, float width, float y)
    {
        var (clicked, next) = Header("RWAI_ProfileOrigin".Translate(), (origin is null ? "RWAI_ProfileWrite" : "RWAI_ProfileEdit").Translate(), width, y);
        y = next;
        if (clicked) EditOrigin(pawn, name, origin);
        if (origin is null) return Paragraph("RWAI_ProfileOriginNone".Translate(), width, y, gray: true) + ProfileTabLayout.Gap * 2f;
        y = Paragraph(WrittenBy(origin.Source, origin.Tick), width, y, gray: true);
        y = Paragraph(origin.Text, width, y + 4f);
        return y + ProfileTabLayout.Gap * 2f;
    }

    private static float DrawSaga(Pawn pawn, string name, PawnSaga? saga, float width, float y)
    {
        var entries = saga?.Entries ?? [];
        var canAdd = entries.Count < SagaLimits.MaxEntries;
        var (clicked, next) = Header("RWAI_ProfileSaga".Translate(), canAdd ? "RWAI_ProfileAdd".Translate() : null, width, y);
        y = next;
        if (clicked) Find.WindowStack.Add(ProfileEditor.SagaEntry(pawn.thingIDNumber, name, null));
        if (entries.Count == 0) return Paragraph("RWAI_ProfileSagaNone".Translate(), width, y, gray: true) + ProfileTabLayout.Gap * 2f;
        foreach (var entry in entries.OrderBy(e => e.Tick))
        {
            var (_, button) = ProfileTabLayout.Header(width, y);
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y, button.x, ProfileTabLayout.HeaderHeight), GameTime.Ago(Math.Max(0, Find.TickManager.TicksGame - entry.Tick), DraftLabels.Time).CapitalizeFirst());
            GUI.color = Color.white;
            if (Widgets.ButtonText(button, "RWAI_ProfileEdit".Translate())) Find.WindowStack.Add(ProfileEditor.SagaEntry(pawn.thingIDNumber, name, entry));
            y = Paragraph(entry.Text, width, y + ProfileTabLayout.HeaderHeight) + ProfileTabLayout.Gap;
        }
        return y + ProfileTabLayout.Gap;
    }

    private static float DrawPersona(Pawn pawn, string name, Persona? persona, float width, float y)
    {
        var (clicked, next) = Header("RWAI_ProfilePersona".Translate(), (persona is null ? "RWAI_ProfileWrite" : "RWAI_ProfileEdit").Translate(), width, y);
        y = next;
        if (clicked) Find.WindowStack.Add(ProfileEditor.Persona(pawn.thingIDNumber, name, persona));
        if (persona is null) return Paragraph("RWAI_ProfilePersonaNone".Translate(), width, y, gray: true) + ProfileTabLayout.Gap * 2f;
        y = Paragraph(WrittenBy(persona.Source, persona.Tick), width, y, gray: true);
        y = Paragraph("RWAI_ProfilePersonaLine".Translate(persona.Temperament, persona.Speech, persona.Outlook), width, y + 4f);
        var separator = CardLabels.Current.PhraseSeparator;
        if (persona.Wants.Count > 0) y = Paragraph("RWAI_ProfileWants".Translate() + " " + string.Join(separator, persona.Wants.Select(w => w.Text)), width, y);
        if (persona.Fears.Count > 0) y = Paragraph("RWAI_ProfileFears".Translate() + " " + string.Join(separator, persona.Fears.Select(f => f.Text)), width, y);
        if (persona.Habit.Text.Length > 0) y = Paragraph("RWAI_ProfileHabit".Translate() + " " + persona.Habit.Text, width, y);
        if (persona.Secret.Length > 0) y = Paragraph("RWAI_ProfileSecret".Translate() + " " + persona.Secret, width, y);
        return y + ProfileTabLayout.Gap * 2f;
    }

    private static float DrawNotes(Pawn pawn, string name, ProfileRow notes, float width, float y)
    {
        var (clicked, next) = Header("RWAI_ProfileNotes".Translate(), "RWAI_ProfileEdit".Translate(), width, y);
        y = next;
        if (clicked) Find.WindowStack.Add(ProfileEditor.Notes(pawn.thingIDNumber, name, notes.Text));
        y = Paragraph(WrittenBy(notes.Source, notes.Tick), width, y, gray: true);
        return Paragraph(notes.Text, width, y + 4f) + ProfileTabLayout.Gap * 2f;
    }

    private static void EditOrigin(Pawn pawn, string name, PawnOrigin? origin) =>
        Find.WindowStack.Add(ProfileEditor.Origin(pawn.thingIDNumber, name, origin));
}

// A part a feature mod adds to the Profile tab, drawn below the tab's own sections with ITab_Profile.Header and
// Paragraph so it reads like them (AIConversations lists a pawn's recent conversations). Game thread; a section reads
// only what it holds in memory.
public interface IProfileTabSection
{
    // Draws the section for the pawn at y in a view of the given width and returns the y below it.
    float Draw(Pawn pawn, float width, float y);
}

public static class ProfileTabSections
{
    private static readonly List<IProfileTabSection> sections = [];
    private static readonly HashSet<IProfileTabSection> failed = [];

    public static void Add(IProfileTabSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (!sections.Contains(section)) sections.Add(section);
    }

    // Every section in the order added; one that throws is logged once and left out from then on.
    internal static float Draw(Pawn pawn, float width, float y)
    {
        foreach (var section in sections)
        {
            if (failed.Contains(section)) continue;
            try
            {
                y = section.Draw(pawn, width, y);
            }
            catch (Exception ex)
            {
                _ = failed.Add(section);
                LogTool.Core.Error($"A Profile tab section ({section.GetType().FullName}) failed and is left out: {ex}");
            }
        }
        return y;
    }
}

// One text the editor edits: its label, the text it starts from, the stored cap, and whether it takes several lines.
public sealed record EditorField(string Label, string Text, int MaxLength, bool Multiline);

// The editor: one or more labelled fields, each held to its cap as it is typed, with Save and Cancel. Save hands the
// texts to the part's writer, which stores them as a new version with the player as its source; Cancel and Escape
// drop the edit.
public sealed class ProfileEditor(string title, IReadOnlyList<EditorField> fields, Func<IReadOnlyList<string>, bool> save) : Window
{
    private const float LabelHeight = 24f;
    private const float LineHeight = 30f;
    private const float AreaLines = 4f;

    private readonly string[] texts = [.. fields.Select(f => f.Text.Length <= f.MaxLength ? f.Text : f.Text[..f.MaxLength])];
    private Vector2 scroll;

    public override Vector2 InitialSize => new(600f, 560f);

    // The origin paragraph only: the Bio tab's two texts are split from it again once it is saved.
    public static ProfileEditor Origin(int pawn, string name, PawnOrigin? origin) => new(
        "RWAI_ProfileEditOrigin".Translate(name),
        [new("RWAI_ProfileOrigin".Translate(), origin?.Text ?? "", ProfileLimits.MaxOrigin, Multiline: true)],
        texts => AICoreMod.Profiles?.WriteOrigin(pawn, texts[0]) ?? false);

    // The three words, one line per want and per fear (up to ProfileLimits.MaxPersonaItems each; an empty line is
    // dropped), the habit and the secret. Whom the pawn would tell each phrase stays behind the scenes: an unchanged
    // phrase keeps it, a changed or new one counts by its kind (Persona.Edited).
    public static ProfileEditor Persona(int pawn, string name, Persona? persona)
    {
        const int Items = ProfileLimits.MaxPersonaItems;
        List<EditorField> fields =
        [
            new("RWAI_ProfileTemperament".Translate(), persona?.Temperament ?? "", ProfileLimits.MaxPersonaWord, Multiline: false),
            new("RWAI_ProfileSpeech".Translate(), persona?.Speech ?? "", ProfileLimits.MaxPersonaWord, Multiline: false),
            new("RWAI_ProfileOutlook".Translate(), persona?.Outlook ?? "", ProfileLimits.MaxPersonaWord, Multiline: false),
        ];
        for (var i = 0; i < Items; i++)
            fields.Add(new("RWAI_ProfileWantLine".Translate(i + 1), persona is not null && i < persona.Wants.Count ? persona.Wants[i].Text : "", ProfileLimits.MaxPersonaPhrase, Multiline: false));
        for (var i = 0; i < Items; i++)
            fields.Add(new("RWAI_ProfileFearLine".Translate(i + 1), persona is not null && i < persona.Fears.Count ? persona.Fears[i].Text : "", ProfileLimits.MaxPersonaPhrase, Multiline: false));
        fields.Add(new("RWAI_ProfileHabit".Translate(), persona?.Habit.Text ?? "", ProfileLimits.MaxPersonaPhrase, Multiline: false));
        fields.Add(new("RWAI_ProfileSecret".Translate(), persona?.Secret ?? "", ProfileLimits.MaxPersonaPhrase, Multiline: false));
        return new("RWAI_ProfileEditPersona".Translate(name), fields, texts => AICoreMod.Profiles?.WritePersona(pawn,
            Profiles.Persona.Edited(persona, texts[0], texts[1], texts[2], texts.Skip(3).Take(Items), texts.Skip(3 + Items).Take(Items), texts[3 + (2 * Items)], texts[4 + (2 * Items)])) ?? false);
    }

    // An entry to change (emptied, it is removed), or a new one when entry is null.
    public static ProfileEditor SagaEntry(int pawn, string name, SagaEntry? entry) => new(
        (entry is null ? "RWAI_ProfileAddSaga" : "RWAI_ProfileEditSaga").Translate(name),
        [new((entry is null ? "RWAI_ProfileSagaEntry" : "RWAI_ProfileSagaEntryRemove").Translate(), entry?.Text ?? "", ProfileLimits.MaxSagaEntry, Multiline: true)],
        texts =>
        {
            if (AICoreMod.Profiles is not { } profiles) return false;
            var current = profiles.Saga(pawn);
            var now = (long)Find.TickManager.TicksGame;
            var language = UpdateLanguage.ActiveLanguage;
            var changed = entry is null
                ? SagaRules.Add(current, texts[0], now, language: language)
                : SagaRules.Edit(current, current?.Entries.ToList().IndexOf(entry) ?? -1, texts[0], now, language);
            return profiles.WriteSaga(pawn, changed);
        });

    public static ProfileEditor Notes(int pawn, string name, string text) => new(
        "RWAI_ProfileEditNotes".Translate(name),
        [new("RWAI_ProfileNotes".Translate(), text, ProfileLimits.MaxNotes, Multiline: true)],
        texts => AICoreMod.Profiles?.WriteNotes(pawn, texts[0]) ?? false);

    public override void PreOpen()
    {
        base.PreOpen();
        layer = WindowLayer.Dialog;
        absorbInputAroundWindow = true;
        forcePause = true;
        doCloseX = false;
        closeOnCancel = true;
        closeOnAccept = false;
    }

    private float FieldHeight(int index, float width)
    {
        var field = fields[index];
        if (!field.Multiline) return LabelHeight + LineHeight;
        return LabelHeight + Math.Max(Text.LineHeight * AreaLines, Text.CalcHeight(texts[index], width) + 12f);
    }

    public override void DoWindowContents(Rect inRect)
    {
        var layout = NoticeLayout.Compute(inRect, null, hasTitle: true, 0f, ["", ""], _ => 0f);
        var font = Text.Font;
        Text.Font = GameFont.Medium;
        Widgets.Label(layout.Title, title);
        Text.Font = GameFont.Small;

        var width = layout.Body.width - ProfileTabLayout.ScrollbarWidth;
        var total = 0f;
        for (var i = 0; i < fields.Count; i++) total += FieldHeight(i, width) + ProfileTabLayout.Gap;
        Rect view = new(0f, 0f, width, Math.Max(layout.Body.height, total));
        Widgets.BeginScrollView(layout.Body, ref scroll, view);
        var y = 0f;
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var height = FieldHeight(i, width);
            Widgets.Label(new Rect(0f, y, width, LabelHeight), field.Label);
            GUI.color = Color.gray;
            Text.Anchor = TextAnchor.UpperRight;
            Widgets.Label(new Rect(0f, y, width, LabelHeight), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{texts[i].Length}/{field.MaxLength}"));
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
            Rect box = new(0f, y + LabelHeight, width, height - LabelHeight);
            var typed = field.Multiline ? Widgets.TextArea(box, texts[i]) : Widgets.TextField(box, texts[i]);
            texts[i] = typed.Length <= field.MaxLength ? typed : typed[..field.MaxLength];
            y += height + ProfileTabLayout.Gap;
        }
        Widgets.EndScrollView();

        var canSave = AICoreMod.Profiles?.Session is not null;
        if (Widgets.ButtonText(layout.Buttons[0], "RWAI_ProfileSave".Translate(), active: canSave) && canSave)
        {
            _ = save(texts);
            Close();
        }
        if (Widgets.ButtonText(layout.Buttons[1], "RWAI_Cancel".Translate())) Close();
        if (!canSave)
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(inRect.x, layout.Buttons[0].y - 24f, inRect.width, 24f), "RWAI_ProfileUnavailable".Translate());
            GUI.color = Color.white;
        }
        Text.Font = font;
    }
}

// Adds the Profile tab to every humanlike race and its corpse in code, after the defs have resolved their tabs, so
// races that replace the inherited tab list are covered too. It runs after every load of the game's data, the first at
// startup and again after a language change, which loads every def anew (a static constructor would run only once).
[PatchFeature("RWAI_FeatureProfileTab")]
[HarmonyPatch(typeof(StaticConstructorOnStartupUtility), nameof(StaticConstructorOnStartupUtility.CallAll))]
public static class ProfileTabs
{
    public static void Postfix() => Install(DefDatabase<ThingDef>.AllDefsListForReading);

    public static int Install(IEnumerable<ThingDef> defs)
    {
        ArgumentNullException.ThrowIfNull(defs);
        var added = 0;
        foreach (var def in defs)
        {
            if (def.race is null || !ProfileService.RaceEligible(def)) continue;
            if (Add(def)) added++;
            if (def.race.corpseDef is { } corpse && Add(corpse)) added++;
        }
        LogTool.Debug($"Profile tab added to {added} defs");
        return added;
    }

    private static bool Add(ThingDef def)
    {
        def.inspectorTabs ??= [];
        if (def.inspectorTabs.Contains(typeof(ITab_Profile))) return false;
        def.inspectorTabs.Add(typeof(ITab_Profile));
        def.inspectorTabsResolved ??= [];
        def.inspectorTabsResolved.Add(InspectTabManager.GetSharedInstance(typeof(ITab_Profile)));
        return true;
    }
}
