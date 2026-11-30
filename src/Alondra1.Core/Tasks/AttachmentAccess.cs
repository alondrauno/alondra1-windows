namespace Alondra1.Core.Tasks;

/// <summary>
/// What the signed-in space's plan allows for task attachments (shared lists spec V2.1 §3.9; AL1-SPEC-0014 T18). The
/// server decides and refuses uploads either way; this shapes the UI. Local: no account, files stay on this PC.
/// </summary>
public enum AttachmentAccess
{
    Local,
    Available,
    Recovery,
    Unavailable,
}

public static class AttachmentAccessRules
{
    /// <summary>Shown where files would be added when the plan has none (the same words as the Web and Android apps).</summary>
    public const string PlanNote = "Attachments are part of Personal and Friends & Family. Your tasks and lists are not affected.";

    /// <summary>Files can be added without an account and on a plan with attachments; recovery keeps existing files only.</summary>
    public static bool CanAdd(AttachmentAccess access) => access is AttachmentAccess.Local or AttachmentAccess.Available;

    /// <summary>The "attachments" value of GET /v1/task-files/limits; null when absent or unknown.</summary>
    public static AttachmentAccess? Parse(string? value) => value switch
    {
        "available" => AttachmentAccess.Available,
        "recovery" => AttachmentAccess.Recovery,
        "unavailable" => AttachmentAccess.Unavailable,
        _ => null,
    };
}
