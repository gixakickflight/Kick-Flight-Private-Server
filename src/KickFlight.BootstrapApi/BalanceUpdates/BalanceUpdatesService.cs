using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>Hook for the translator: called after a publish (and, later, a preview). Must return quickly.</summary>
public interface IBalanceTranslationQueue
{
    void Enqueue(string postId, int revision, bool retryFailed = true);
}

public sealed class NullBalanceTranslationQueue : IBalanceTranslationQueue
{
    public void Enqueue(string postId, int revision, bool retryFailed = true) { }
}

/// <summary>A rejected request: an HTTP status and a body made of machine codes.</summary>
public sealed class BalanceRequestException(int statusCode, object body) : Exception($"Balance request rejected ({statusCode})")
{
    public int StatusCode { get; } = statusCode;
    public object Body { get; } = body;

    public static BalanceRequestException Invalid(params string[] codes) => new(422, new
    {
        errors = codes.Select(code => new { code }),
        unknownNames = Array.Empty<object>(),
    });

    public static BalanceRequestException Error(int status, string code) =>
        new(status, new { errors = new[] { new { code } } });
}

public sealed record BalanceUpdatesStatus(
    string BootId, string DiffState, string? StoreError, string? AutoDraftId, bool HasNewChanges,
    IReadOnlyList<BalanceNote> Notes);

/// <summary>
/// Posts and the auto-draft. The auto-draft is always "baseline vs live"; the baseline moves only when that draft is
/// published or dismissed, and only to the snapshot the draft covers, so no change is lost or announced twice.
/// </summary>
public sealed partial class BalanceUpdatesService
{
    public const int MaxTitleLength = 120;
    public const int MaxBodyLength = 30_000;
    public const int MaxActorLength = 64;
    public const int MaxRemovedDiscs = 5;
    private const string SystemActor = "system";

    /// <summary>Fixed, so that the one-off corrections draft can never be created twice.</summary>
    public const string CorrectionsPostId = "c0eec71045000000000000000000c0de";

    private readonly object _lock = new();
    private readonly BalancePostStore _store;
    private readonly Func<BalanceSnapshot> _extractLive;
    private readonly Func<BalanceSnapshot, BalanceSnapshot> _composeBaseline;
    private readonly IBalanceTranslationQueue _translations;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<BalanceSnapshot>? _extractShipped;
    private volatile IReadOnlyList<BalanceNote> _notes = [];
    private BalanceSnapshot? _live;
    private volatile string _diffState = "pending";
    private volatile string? _storeError;
    private volatile string? _autoDraftId;
    private volatile bool _hasNewChanges;

    public BalanceUpdatesService(
        BalancePostStore store, Func<BalanceSnapshot> extractLive, Func<BalanceSnapshot, BalanceSnapshot> composeBaseline,
        NameCatalog catalog, IBalanceTranslationQueue translations, TimeProvider time, ILogger logger,
        Func<BalanceSnapshot>? extractShipped = null)
    {
        _extractShipped = extractShipped;
        _store = store;
        _extractLive = extractLive;
        _composeBaseline = composeBaseline;
        Catalog = catalog;
        _translations = translations;
        _time = time;
        _logger = logger;
    }

    public NameCatalog Catalog { get; }

    /// <summary>The background startup diff; completed when <see cref="Start"/> was never called.</summary>
    public Task Startup { get; private set; } = Task.CompletedTask;

    public BalanceUpdatesStatus Status => new(BootId, _diffState, _storeError, _autoDraftId, _hasNewChanges, _notes);

    public string BootId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Runs the startup diff off the boot path; it never throws.</summary>
    public void Start() => Startup = Task.Run(Initialize);

    public void Initialize()
    {
        lock (_lock)
        {
            try
            {
                var live = _extractLive();
                if (live.Discs.Count == 0) throw new InvalidDataException("The live masters hold no discs");
                _live = live;
                if (Reconcile()) _diffState = "ready";
            }
            catch (Exception ex)
            {
                _diffState = "failed";
                _storeError = ex switch
                {
                    _ when _live is null => "diff_failed",
                    JsonException or InvalidDataException => "store_unreadable",
                    IOException or UnauthorizedAccessException => "store_unwritable",
                    _ => "diff_failed",
                };
                _logger.LogError(ex, "Balance updates startup diff failed (store {Directory})", _store.Directory);
            }
        }
    }

    public IReadOnlyList<BalanceUpdatePost> List() => Locked(() => _store.LoadPosts()
        .Where(post => post.Status != BalancePostStatuses.Deleted)
        .OrderByDescending(post => post.UpdatedAt)
        .ToList());

    public BalanceUpdatePost Get(string id) => Locked(() => Find(id));

    public BalanceUpdatePost Create(string? actor, string? title, string? body, string? sourceLang) => Locked(() =>
    {
        var who = Actor(actor);
        var content = new BalanceContent { SourceLang = sourceLang ?? "en", Title = title ?? "", Body = body ?? "" };
        CheckLanguage(content.SourceLang);
        CheckLengths(content.Title, content.Body);
        content.SourceHash = HashOf(content);
        var post = new BalanceUpdatePost
        {
            Id = Guid.NewGuid().ToString("N"),
            HumanEdited = true,
            Working = content,
            CreatedBy = who,
        };
        Save(post, who, "create");
        return post;
    });

    public BalanceUpdatePost Update(string id, int? revision, string? actor, string? title, string? body, string? sourceLang) =>
        Change(id, revision, actor, "update", (post, _) =>
        {
            CheckEditable(post);
            var content = post.Working;
            var language = sourceLang ?? content.SourceLang;
            CheckLanguage(language);
            var newTitle = title ?? content.Title;
            var newBody = body ?? content.Body;
            CheckLengths(newTitle, newBody);
            if (language == content.SourceLang && newTitle == content.Title && newBody == content.Body) return;
            (content.SourceLang, content.Title, content.Body) = (language, newTitle, newBody);
            SourceChanged(content);
            post.HumanEdited = true;
        });

    public BalanceUpdatePost SetTranslation(string id, int? revision, string? actor, string language, string? title, string? body) =>
        Change(id, revision, actor, "translation:" + language, (post, _) =>
        {
            CheckEditable(post);
            CheckTranslationLanguage(post.Working, language);
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
            {
                throw BalanceRequestException.Invalid("translation_empty");
            }

            CheckLengths(title, body);
            post.Working.Translations[language] = new BalanceTranslation
            {
                Title = title,
                Body = body,
                Origin = TranslationOrigins.Manual,
                State = TranslationStates.Ready,
                SourceHash = post.Working.SourceHash,
            };
            // A human's translation must survive the regeneration of an untouched draft.
            post.HumanEdited = true;
        });

    public BalanceUpdatePost AcceptTranslation(string id, int? revision, string? actor, string language) =>
        Change(id, revision, actor, "accept:" + language, (post, _) =>
        {
            CheckEditable(post);
            CheckTranslationLanguage(post.Working, language);
            if (!post.Working.Translations.TryGetValue(language, out var translation) ||
                string.IsNullOrWhiteSpace(translation.Title) || string.IsNullOrWhiteSpace(translation.Body))
            {
                throw BalanceRequestException.Invalid("translation_missing");
            }

            translation.State = TranslationStates.Ready;
            translation.SourceHash = post.Working.SourceHash;
            post.HumanEdited = true;
        });

    public BalanceUpdatePost Publish(string id, int? revision, string? actor)
    {
        var published = Change(id, revision, actor, "publish", (post, now) =>
        {
            CheckEditable(post);
            CheckPublishable(post.Working);
            post.Status = BalancePostStatuses.Published;
            post.Published = Clone(post.Working);
            if (post.PublishedAt is not null) post.RepublishedAt = now;
            post.PublishedAt ??= now;
        }, consumes: true);
        QueueTranslations(published.Id, published.Revision);
        return published;
    }

    public BalanceUpdatePost Unpublish(string id, int? revision, string? actor) =>
        Change(id, revision, actor, "unpublish", (post, _) =>
        {
            CheckStatus(post, BalancePostStatuses.Published);
            post.Status = BalancePostStatuses.Unpublished;
        });

    public BalanceUpdatePost Dismiss(string id, int? revision, string? actor) =>
        Change(id, revision, actor, "dismiss", (post, _) =>
        {
            CheckStatus(post, BalancePostStatuses.Draft);
            post.Status = BalancePostStatuses.Dismissed;
        }, consumes: true);

    /// <summary>Soft delete. Deleting the auto-draft does not move the baseline, so the next start drafts it again.</summary>
    public BalanceUpdatePost Delete(string id, int? revision, string? actor) =>
        Change(id, revision, actor, "delete", (post, _) =>
        {
            if (post.Status == BalancePostStatuses.Published) throw BalanceRequestException.Invalid("invalid_status");
            post.Status = BalancePostStatuses.Deleted;
        });

    public BalanceUpdatePost MergeAuto(string id, int? revision, string? actor) =>
        Change(id, revision, actor, "merge-auto", (post, _) =>
        {
            CheckStatus(post, BalancePostStatuses.Draft);
            var pending = post.PendingAuto ?? throw BalanceRequestException.Invalid("nothing_to_merge");
            var content = post.Working;
            var body = content.Body.TrimEnd() + "\n\n" + pending.Markdown;
            CheckLengths(content.Title, body);
            content.Body = body;
            SourceChanged(content);
            post.CoversSnapshot = pending.Snapshot;
            post.Changes = BalanceDiff.Compare(
                _store.LoadSnapshot(post.BaseSnapshot!), _store.LoadSnapshot(pending.Snapshot)).ToList();
            post.Notes = pending.Notes;
            post.PendingAuto = null;
        });

    /// <summary>Asks the translator to work on a post; failures are logged and never reach the caller.</summary>
    public void QueueTranslations(string postId, int revision, bool retryFailed = true)
    {
        try
        {
            _translations.Enqueue(postId, revision, retryFailed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not queue translations of balance post {PostId}", postId);
        }
    }

    // ---- auto-draft ----

    private static bool IsAutoKind(BalanceUpdatePost post) => post.Kind != BalancePostKinds.Manual;

    private static bool IsAutoDraft(BalanceUpdatePost post) =>
        IsAutoKind(post) && post.Status == BalancePostStatuses.Draft;

    /// <summary>False, with nothing written, when the live masters look broken.</summary>
    private bool Reconcile()
    {
        var live = _live!;
        var posts = _store.LoadPosts().ToList();
        var state = _store.LoadState();
        if (state is not null && Missing(_store.LoadSnapshot(state.Live), live) is { } error)
        {
            _diffState = "failed";
            _storeError = error;
            _logger.LogError("The live masters look broken: {Error}", error);
            RefreshDraft(posts.FirstOrDefault(IsAutoDraft));
            return false;
        }

        _store.SaveSnapshot(live);
        if (state is null)
        {
            var first = FirstBaseline(live);
            _store.SaveSnapshot(first);
            state = new BalanceStoreState { Baseline = first.Hash };
            state.InitialDone = !HasLines(BalanceDiff.Compare(first, live));
        }

        // A publish or dismiss that saved the post but not the state: finish it.
        // Oldest first: when state.json was lost, the baseline must end on the newest snapshot already announced.
        foreach (var post in posts.Where(post => IsAutoKind(post) && !state.Consumed.Contains(post.Id) &&
                     (post.PublishedAt is not null || post.Status == BalancePostStatuses.Dismissed))
                     .OrderBy(post => post.PublishedAt ?? post.UpdatedAt))
        {
            Consume(state, post);
        }

        state.Live = live.Hash;
        var baseline = _store.LoadSnapshot(state.Baseline);
        var draft = posts.FirstOrDefault(IsAutoDraft);
        if (draft is { HumanEdited: true })
        {
            UpdatePending(draft, baseline, live);
        }
        else
        {
            draft = Regenerate(draft, baseline, live, state.InitialDone);
        }

        _store.SaveState(state);
        _notes = BalanceDiff.Notes(baseline, live);
        RefreshDraft(draft);
        return true;
    }

    // Discs may be retired a few at a time; a kicker never is.
    private static string? Missing(BalanceSnapshot previous, BalanceSnapshot live) =>
        previous.Kickers.Keys.Any(id => !live.Kickers.ContainsKey(id)) ? "kickers_missing"
        : previous.Discs.Keys.Count(id => !live.Discs.ContainsKey(id)) > MaxRemovedDiscs ? "discs_missing"
        : null;

    /// <summary>
    /// The shipped config, so that every panel edit shows in the first post, for discs as for kickers. A disc value
    /// nobody changed that differs from the reference data goes to the manual corrections draft instead, and is
    /// never a buff or a nerf. Without a shipped config, the reference data.
    /// </summary>
    private BalanceSnapshot FirstBaseline(BalanceSnapshot live)
    {
        var composed = _composeBaseline(live);
        if (_extractShipped is null) return composed;

        var shipped = _extractShipped();
        var corrections = BalanceDiff.Compare(composed, live)
            .Where(change => change.Kind == EntityKind.Disc &&
                             shipped.Discs.TryGetValue(change.EntityId, out var disc) &&
                             disc.Fields.TryGetValue(change.Field, out var value) &&
                             BalanceDiff.Format(change.Kind, change.Field, value) ==
                             BalanceDiff.Format(change.Kind, change.Field, change.After!.Value))
            .ToList();
        if (corrections.Count > 0) CreateCorrectionsDraft(corrections, live);
        return BalanceSnapshot.Create(shipped.Discs, composed.TakenAt, composed.SchemaVersion, shipped.Kickers);
    }

    // The live snapshot as it would be with the reference values the corrections start from.
    private static BalanceSnapshot BeforeCorrections(IReadOnlyList<BalanceChange> corrections, BalanceSnapshot live)
    {
        var discs = new SortedDictionary<int, EntityStats>(live.Discs);
        foreach (var group in corrections.GroupBy(change => change.EntityId))
        {
            var fields = new SortedDictionary<string, double>(discs[group.Key].Fields, StringComparer.Ordinal);
            foreach (var change in group) fields[change.Field] = change.Before!.Value;
            discs[group.Key] = discs[group.Key] with { Fields = fields };
        }

        return BalanceSnapshot.Create(discs, live.TakenAt, live.SchemaVersion, live.Kickers);
    }

    // Saved before the state: after a crash in between, the fixed id stops a second one.
    private void CreateCorrectionsDraft(IReadOnlyList<BalanceChange> corrections, BalanceSnapshot live)
    {
        if (_store.LoadPost(CorrectionsPostId) is not null) return;
        var english = BalanceMarkdown.RenderCorrections(corrections, Catalog, "en");
        if (!english.Markdown.Contains("\n- ", StringComparison.Ordinal)) return;

        var post = new BalanceUpdatePost
        {
            Id = CorrectionsPostId,
            Kind = BalancePostKinds.Manual,
            HumanEdited = true,
            CreatedBy = SystemActor,
            Working = Localized(language => BalanceMarkdown.RenderCorrections(corrections, Catalog, language)),
            Changes = corrections.Select(change => change with { Direction = ChangeDirection.Neutral }).ToList(),
            Notes = BalanceDiff.Notes(BeforeCorrections(corrections, live), live)
                .Where(note => note.Code == BalanceNoteCodes.CheckValue)
                .ToList(),
        };
        Save(post, SystemActor, "generate-corrections");
    }

    private void RefreshDraft(BalanceUpdatePost? draft)
    {
        _autoDraftId = draft?.Id;
        _hasNewChanges = draft?.PendingAuto is not null;
    }

    private void UpdatePending(BalanceUpdatePost draft, BalanceSnapshot baseline, BalanceSnapshot live)
    {
        var notes = BalanceDiff.Notes(baseline, live);
        PendingAutoChanges? pending = null;
        if (draft.CoversSnapshot != live.Hash)
        {
            var changes = BalanceDiff.Compare(_store.LoadSnapshot(draft.CoversSnapshot!), live);
            if (HasLines(changes))
            {
                var markdown = BalanceMarkdown.Render(changes, Catalog, draft.Working.SourceLang).Markdown;
                pending = new PendingAutoChanges
                {
                    Snapshot = live.Hash,
                    Changes = changes.ToList(),
                    Notes = notes.ToList(),
                    Markdown = markdown[(markdown.IndexOf("\n## ", StringComparison.Ordinal) + 1)..],
                };
            }
        }

        if (pending?.Snapshot == draft.PendingAuto?.Snapshot && pending?.Markdown == draft.PendingAuto?.Markdown &&
            notes.SequenceEqual(draft.Notes))
        {
            return;
        }

        draft.Notes = notes.ToList();
        draft.PendingAuto = pending;
        Save(draft, SystemActor, "pending-auto");
    }

    private BalanceUpdatePost? Regenerate(
        BalanceUpdatePost? draft, BalanceSnapshot baseline, BalanceSnapshot live, bool initialDone)
    {
        var changes = BalanceDiff.Compare(baseline, live);
        if (!HasLines(changes))
        {
            if (draft is not null)
            {
                _store.RemovePost(draft.Id);
                Audit(SystemActor, "remove-auto", draft);
            }

            return null;
        }

        if (draft is not null && draft.BaseSnapshot == baseline.Hash && draft.CoversSnapshot == live.Hash) return draft;

        draft ??= new BalanceUpdatePost
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = initialDone ? BalancePostKinds.Auto : BalancePostKinds.Initial,
            CreatedBy = SystemActor,
        };
        var kind = draft.Kind == BalancePostKinds.Initial ? BalancePostKind.Initial : BalancePostKind.Update;
        draft.Working = Localized(language => BalanceMarkdown.Render(changes, Catalog, language, kind));

        draft.BaseSnapshot = baseline.Hash;
        draft.CoversSnapshot = live.Hash;
        draft.Changes = changes.ToList();
        draft.Notes = BalanceDiff.Notes(baseline, live).ToList();
        draft.PendingAuto = null;
        Save(draft, SystemActor, "generate-auto");
        return draft;
    }

    /// <summary>English content with the other languages as template translations.</summary>
    private static BalanceContent Localized(Func<string, BalancePost> render)
    {
        BalanceContent Content(string language)
        {
            var rendered = render(language);
            // The title is its own field, so the body drops the rendered "# title" line.
            return new BalanceContent
            {
                SourceLang = language,
                Title = rendered.Title,
                Body = rendered.Markdown[rendered.Markdown.IndexOf('\n')..].TrimStart('\n'),
            };
        }

        var content = Content("en");
        content.SourceHash = HashOf(content);
        foreach (var language in BalanceMarkdown.SupportedLanguages.Where(language => language != "en"))
        {
            var translated = Content(language);
            content.Translations[language] = new BalanceTranslation
            {
                Title = translated.Title,
                Body = translated.Body,
                SourceHash = content.SourceHash,
            };
        }

        return content;
    }

    private bool HasLines(IReadOnlyList<BalanceChange> changes) =>
        BalanceMarkdown.Render(changes, Catalog, "en").Markdown.Contains("\n- ", StringComparison.Ordinal);

    private static void Consume(BalanceStoreState state, BalanceUpdatePost post)
    {
        state.Baseline = post.CoversSnapshot!;
        state.Consumed.Add(post.Id);
        state.InitialDone = true;
    }

    // ---- writes ----

    private BalanceUpdatePost Change(
        string id, int? revision, string? actor, string action, Action<BalanceUpdatePost, DateTimeOffset> mutate,
        bool consumes = false) => Locked(() =>
    {
        var who = Actor(actor);
        var post = Find(id);
        if (revision is null) throw BalanceRequestException.Invalid("revision_required");
        if (revision != post.Revision)
        {
            throw new BalanceRequestException(409, new { currentRevision = post.Revision, savedBy = post.UpdatedBy });
        }

        var wasAutoDraft = IsAutoDraft(post);
        mutate(post, _time.GetUtcNow());
        // What a published or dismissed auto-draft did not cover moves to the next draft.
        if (wasAutoDraft && consumes) post.PendingAuto = null;
        Save(post, who, action);

        // The post is saved, so the request succeeded: a failure from here on is logged, and the next start finishes it.
        try
        {
            if (wasAutoDraft && consumes)
            {
                var state = _store.LoadState() ?? throw new InvalidDataException("Balance state is missing");
                Consume(state, post);
                _store.SaveState(state);
                if (_live is not null) Reconcile();
            }

            RefreshDraft(_store.LoadPosts().FirstOrDefault(IsAutoDraft));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _storeError = ex is IOException or UnauthorizedAccessException ? "store_unwritable" : "store_unreadable";
            _logger.LogError(ex, "Could not update the balance baseline after {Action} of {PostId}", action, post.Id);
        }

        return post;
    });

    private void Save(BalanceUpdatePost post, string actor, string action)
    {
        post.Revision++;
        post.UpdatedBy = actor;
        post.UpdatedAt = _time.GetUtcNow();
        _store.SavePost(post);
        Audit(actor, action, post);
    }

    private void Audit(string actor, string action, BalanceUpdatePost post)
    {
        try
        {
            _store.Audit(_time.GetUtcNow(), actor, action, post.Id, post.Revision);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _storeError = "store_unwritable";
            _logger.LogError(ex, "Could not append to the balance updates audit log");
        }
    }

    private T Locked<T>(Func<T> action)
    {
        lock (_lock)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                _storeError = ex is IOException or UnauthorizedAccessException ? "store_unwritable" : "store_unreadable";
                _logger.LogError(ex, "Balance updates store failed ({Directory})", _store.Directory);
                throw BalanceRequestException.Error(503, _storeError);
            }
        }
    }

    private BalanceUpdatePost Find(string id)
    {
        var post = BalancePostStore.IsPostId(id) ? _store.LoadPost(id) : null;
        return post is null || post.Status == BalancePostStatuses.Deleted
            ? throw BalanceRequestException.Error(404, "not_found")
            : post;
    }

    // ---- validation ----

    private static string Actor(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw BalanceRequestException.Invalid("actor_required");
        return actor.Length > MaxActorLength ? throw BalanceRequestException.Invalid("actor_too_long") : actor.Trim();
    }

    private static void CheckLengths(string title, string body)
    {
        var codes = new List<string>();
        if (title.Length > MaxTitleLength) codes.Add("title_too_long");
        if (body.Length > MaxBodyLength) codes.Add("body_too_long");
        if (codes.Count > 0) throw BalanceRequestException.Invalid([.. codes]);
    }

    private static void CheckLanguage(string language)
    {
        if (!BalanceMarkdown.SupportedLanguages.Contains(language))
        {
            throw BalanceRequestException.Invalid("unsupported_language");
        }
    }

    private static void CheckTranslationLanguage(BalanceContent content, string language)
    {
        CheckLanguage(language);
        if (language == content.SourceLang) throw BalanceRequestException.Invalid("source_language");
    }

    private static void CheckStatus(BalanceUpdatePost post, string status)
    {
        if (post.Status != status) throw BalanceRequestException.Invalid("invalid_status");
    }

    private static void CheckEditable(BalanceUpdatePost post)
    {
        if (post.Status == BalancePostStatuses.Dismissed) throw BalanceRequestException.Invalid("invalid_status");
    }

    [GeneratedRegex(@"\{\{([^{}]*)\}\}")]
    private static partial Regex NamePlaceholder();

    private void CheckPublishable(BalanceContent content)
    {
        var codes = new List<string>();
        if (string.IsNullOrWhiteSpace(content.Title)) codes.Add("title_required");
        if (string.IsNullOrWhiteSpace(content.Body)) codes.Add("body_required");

        // Capped: every unknown name is a fuzzy search of the whole catalogue, under the store lock.
        var unknown = UnknownNames(content, 50);

        if (unknown.Count > 0) codes.Add("unknown_name");

        if (codes.Count > 0)
        {
            throw new BalanceRequestException(422, new
            {
                errors = codes.Select(code => new { code }),
                unknownNames = unknown,
            });
        }
    }

    /// <summary>Name placeholders that match nothing, in the source text and the hand-written translations.</summary>
    public IReadOnlyList<object> UnknownNames(BalanceContent content, int limit)
    {
        var texts = new List<string> { content.Title, content.Body };
        foreach (var (language, translation) in content.Translations)
        {
            if (language != content.SourceLang && translation.Origin == TranslationOrigins.Manual)
            {
                texts.Add(translation.Title);
                texts.Add(translation.Body);
            }
        }

        return texts.SelectMany(text => NamePlaceholder().Matches(text))
            .Select(match => match.Groups[1].Value.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(name => (Name: name, Resolution: Catalog.Resolve(name)))
            .Where(entry => entry.Resolution.Match is null)
            .Take(limit)
            .Select(entry => (object)new
            {
                name = entry.Name,
                suggestions = entry.Resolution.Suggestions
                    .Select(entity => new { kind = entity.Kind, id = entity.Id, names = entity.Names }),
            })
            .ToList();
    }

    private static void SourceChanged(BalanceContent content)
    {
        content.SourceHash = HashOf(content);
        foreach (var translation in content.Translations.Values.Where(t => t.SourceHash != content.SourceHash))
        {
            translation.State = TranslationStates.Outdated;
        }
    }

    public static string HashOf(BalanceContent content) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{content.SourceLang}\n{content.Title}\n{content.Body}"))).ToLowerInvariant();

    private static BalanceContent Clone(BalanceContent content) =>
        JsonSerializer.Deserialize<BalanceContent>(JsonSerializer.Serialize(content))!;
}
