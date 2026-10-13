using UnityEngine;
using Verse;

namespace AICore;

// A question with an awaitable answer. Pushed on the game thread by Show, or from any thread by
// AskAsync, so a worker that needs the player's say-so (a destructive action, a download from a
// link they should see first) can wait for it.
public sealed class Confirmation : Notice
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Confirmation(string title, string body, string confirmLabel, string cancelLabel, bool destructive = false, Action? onConfirm = null)
    {
        Title = title;
        Body = body;
        Buttons =
        [
            new NoticeButton(confirmLabel, () => { _ = _answer.TrySetResult(true); onConfirm?.Invoke(); }, destructive),
            new NoticeButton(cancelLabel, () => _answer.TrySetResult(false)),
        ];
    }

    // True when confirmed; false when cancelled, escaped or closed any other way.
    public Task<bool> Answer => _answer.Task;

    public override Vector2 InitialSize => new(480f, 280f);
    protected override string? Title { get; }
    protected override string Body { get; }
    protected override IReadOnlyList<NoticeButton> Buttons { get; }
    protected override NoticeButton? CancelButton => Buttons[^1];

    public override void PostClose()
    {
        base.PostClose();
        _ = _answer.TrySetResult(false);
    }

    // Game thread: show the question and run onConfirm (still on the game thread) if the player confirms.
    public static void Show(string title, string body, string confirmLabel, Action onConfirm, bool destructive = false)
    {
        Find.WindowStack.Add(new Confirmation(title, body, confirmLabel, "RWAI_Cancel".Translate(), destructive, onConfirm));
    }

    // Any thread: show the question and wait for the answer.
    public static async Task<bool> AskAsync(string title, string body, string confirmLabel, bool destructive = false)
    {
        var dialog = new Confirmation(title, body, confirmLabel, "RWAI_Cancel".Translate(), destructive);
        await GameThread.Perform(() => Find.WindowStack.Add(dialog)).ConfigureAwait(false);
        return await dialog.Answer.ConfigureAwait(false);
    }
}
