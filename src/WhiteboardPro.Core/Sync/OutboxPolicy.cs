namespace WhiteboardPro.Core.Sync;

public enum OutboxAction
{
    /// <summary>2xx: the website has it.</summary>
    Done,
    /// <summary>401: the key was revoked. Stop sending and ask for a key again; nothing is lost.</summary>
    PauseForKey,
    /// <summary>409: no board is open, so the write can never apply. Drop it and tell the board.</summary>
    DropSessionGone,
    /// <summary>400, 404, 413, 422: malformed or unknown. Retrying would block every later write forever.</summary>
    Drop,
    /// <summary>Offline, timeout, 5xx, 429 and anything else: keep it and try again with backoff.</summary>
    Retry,
}

/// <summary>The rules for what happens to a queued write after the website answers.</summary>
public static class OutboxPolicy
{
    public static OutboxAction Classify(int status) => status switch
    {
        >= 200 and < 300 => OutboxAction.Done,
        401 => OutboxAction.PauseForKey,
        409 => OutboxAction.DropSessionGone,
        400 or 404 or 413 or 422 => OutboxAction.Drop,
        _ => OutboxAction.Retry,
    };

    /// <summary>Wait before retry number <paramref name="tries"/> (1-based): 1 s, 2 s, 4 s, then 8 s for ever.</summary>
    public static TimeSpan Backoff(int tries) => TimeSpan.FromMilliseconds(1000L << Math.Clamp(tries - 1, 0, 3));
}
