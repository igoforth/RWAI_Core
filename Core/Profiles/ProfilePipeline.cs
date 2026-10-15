namespace AICore.Profiles;

// The sizes of each representation, in characters: the measure of what a tier's context must hold. The lab's
// tokenizer numbers for Cheda were raw 8,069, clean 2,973, digest 1,153 and draft 971 (Qwen vocabulary); without
// a tokenizer, characters are the proxy and the ratios are what to watch.
public sealed record ProfileMeasure(int Raw, int Clean, int Digest, int Draft);

// Every view of one pawn from one reflection: the raw key/value text, the clean tree and its text, the digest and
// its text, and the draft, with their sizes.
public sealed record ProfileViews(ReflectedNode Raw, string RawText, CleanPawn Clean, string CleanText, PawnDigest Digest, string DigestText, string DraftText)
{
    public ProfileMeasure Measure => new(RawText.Length, CleanText.Length, DigestText.Length, DraftText.Length);
}

// Runs the stages in order over the serializer's XML: parse, clean, digest, draft.
public static class ProfilePipeline
{
    public static ProfileViews Run(string xml, IProfileResolver resolver, Persona? persona = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(resolver);
        return Run(ReflectedNode.Parse(xml), resolver, persona);
    }

    public static ProfileViews Run(ReflectedNode raw, IProfileResolver resolver, Persona? persona = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(resolver);
        var clean = ProfileClean.Run(raw, resolver);
        var digest = PawnDigest.From(clean);
        return new ProfileViews(raw, ReflectedText.Render(raw), clean, ReflectedText.Render(clean.ToTree()), digest, digest.Render(), PawnDraft.Render(digest, persona));
    }
}
