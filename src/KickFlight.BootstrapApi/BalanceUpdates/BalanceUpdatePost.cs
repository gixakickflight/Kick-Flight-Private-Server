namespace KickFlight.BootstrapApi.BalanceUpdates;

public static class BalancePostKinds
{
    public const string Auto = "auto";
    public const string Manual = "manual";
    public const string Initial = "initial";
}

public static class BalancePostStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Unpublished = "unpublished";
    public const string Dismissed = "dismissed";
    public const string Deleted = "deleted";
}

public static class TranslationOrigins
{
    public const string Template = "template";
    public const string Auto = "auto";
    public const string Manual = "manual";
}

public static class TranslationStates
{
    public const string Pending = "pending";
    public const string Ready = "ready";
    public const string Failed = "failed";
    public const string Outdated = "outdated";
}

public sealed class BalanceTranslation
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Origin { get; set; } = TranslationOrigins.Template;
    public string State { get; set; } = TranslationStates.Ready;
    public string SourceHash { get; set; } = "";
    /// <summary>Machine code of the last failed automatic translation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }
    /// <summary>A pending "translate again" that may replace a manual translation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Retranslate { get; set; }
}

public sealed class BalanceContent
{
    public string SourceLang { get; set; } = "en";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string SourceHash { get; set; } = "";
    /// <summary>Keyed by language; the source language is not listed here.</summary>
    public Dictionary<string, BalanceTranslation> Translations { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Changes that appeared after a human edited the auto-draft, waiting for merge-auto.</summary>
public sealed class PendingAutoChanges
{
    public string Snapshot { get; set; } = "";
    public List<BalanceChange> Changes { get; set; } = [];
    public List<BalanceNote> Notes { get; set; } = [];
    /// <summary>The Markdown block merge-auto appends, in the draft's source language.</summary>
    public string Markdown { get; set; } = "";
}

public sealed class BalanceUpdatePost
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = BalancePostKinds.Manual;
    public string Status { get; set; } = BalancePostStatuses.Draft;
    public int Revision { get; set; }
    public bool HumanEdited { get; set; }
    public BalanceContent Working { get; set; } = new();
    /// <summary>What players see while the status is published.</summary>
    public BalanceContent? Published { get; set; }
    public string? BaseSnapshot { get; set; }
    public string? CoversSnapshot { get; set; }
    public PendingAutoChanges? PendingAuto { get; set; }
    public List<BalanceChange> Changes { get; set; } = [];
    /// <summary>Staff only, never part of the text: entities added or removed since the baseline, and edits the client may ignore.</summary>
    public List<BalanceNote> Notes { get; set; } = [];
    public string CreatedBy { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset? PublishedAt { get; set; }
    /// <summary>When it was last published again; editing alone does not change it.</summary>
    public DateTimeOffset? RepublishedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
