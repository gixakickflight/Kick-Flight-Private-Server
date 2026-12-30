using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>Hook for the translator: called after a publish (and, later, a preview). Must return quickly.</summary>
public interface IBalanceTranslationQueue
{
    void Enqueue(string postId, int revision);
}

public sealed class NullBalanceTranslationQueue : IBalanceTranslationQueue
{
    public void Enqueue(string postId, int revision) { }
}

/// <summary>A rejected request: an HTTP status and a body made of machine codes.</summary>
public sealed class BalanceRequestException(int statusCode, object body) : Exception($"Balance request rejected ({statusCode})")
{
    public int StatusCode { get; } = statusCode;
    public object Body { get; } = body;

    public static BalanceRequestException Invalid(params string[] codes) => new(422, new
    {
        errors = codes.Select(code => new { code }),
        unknownDiscs = Array.Empty<object>(),
    });

    public static BalanceRequestException Error(int status, string code) =>
        new(status, new { errors = new[] { new { code } } });
}

public sealed record BalanceUpdatesStatus(
    string BootId, string DiffState, string? StoreError, string? AutoDraftId, bool HasNewChanges);

/// <summary>
/// Posts and the auto-draft. The auto-draft is always "baseline vs live"; the baseline moves only when that draft is
/// published or dismissed, and only to the snapshot the draft covers, so no change is lost or announced twice.
/// </summary>
public sealed partial class BalanceUpdatesService
{
    public const int MaxTitleLength = 120;
    public const int MaxBodyLength = 30_000;
    public const int MaxActorLength = 64;
    private const string SystemActor = "system";

    private readonly object _lock = new();
    private readonly BalancePostStore _store;
    private readonly Func<BalanceSnapshot> _extractLive;
    private readonly Func<BalanceSnapshot, BalanceSnapshot> _composeBaseline;
    private readonly IBalanceTranslationQueue _translations;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private BalanceSnapshot? _live;
    private volatile string _diffState = "pending";
    private volatile string? _storeError;
    private volatile string? _autoDraftId;
    private volatile bool _hasNewChanges;

    public BalanceUpdatesService(
        BalancePostStore store, Func<BalanceSnapshot> extractLive, Func<BalanceSnapshot, BalanceSnapshot> composeBaseline,
        DiscCatalog catalog, IBalanceTranslationQueue translations, TimeProvider time, ILogger logger)
    {
        _store = store;
        _extractLive = extractLive;
        _composeBaseline = composeBaseline;
        Catalog = catalog;
        _translations = translations;
        _time = time;
        _logger = logger;
    }

    public DiscCatalog Catalog { get; }

    /// <summary>The background startup diff; completed when <see cref="Start"/> was never called.</summary>
    public Task Startup { get; private set; } = Task.CompletedTask;

    public BalanceUpdatesStatus Status => new(BootId, _diffState, _storeError, _autoDraftId, _hasNewChanges);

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
                Reconcile();
                _diffState = "ready";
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
            post.PendingAuto = null;
        });

    /// <summary>Asks the translator to work on a post; failures are logged and never reach the caller.</summary>
    public void QueueTranslations(string postId, int revision)
    {
        try
        {
            _translations.Enqueue(postId, revision);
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

    private void Reconcile()
    {
        var live = _live!;
        var posts = _store.LoadPosts().ToList();
        var state = _store.LoadState();
        _store.SaveSnapshot(live);
        if (state is null)
        {
            var composed = _composeBaseline(live);
            _store.SaveSnapshot(composed);
            state = new BalanceStoreState { Baseline = composed.Hash };
            state.InitialDone = !HasLines(BalanceDiff.Compare(composed, live));
        }

        // A publish or dismiss that saved the post but not the state: finish it.
        foreach (var post in posts.Where(post => IsAutoKind(post) && !state.Consumed.Contains(post.Id) &&
                     (post.PublishedAt is not null || post.Status == BalancePostStatuses.Dismissed)))
        {
            Consume(state, post);
        }

        state.Live = live.Hash;
        var baseline = _store.LoadSnapshot(state.Baseline);
        var draft = posts.FirstOrDefault(IsAutoDraft);
        if (draft is { HumanEdited: true })
        {
            UpdatePending(draft, live);
        }
        else
        {
            draft = Regenerate(draft, baseline, live, state.InitialDone);
        }

        _store.SaveState(state);
        RefreshDraft(draft);
    }

    private void RefreshDraft(BalanceUpdatePost? draft)
    {
        _autoDraftId = draft?.Id;
        _hasNewChanges = draft?.PendingAuto is not null;
    }

    private void UpdatePending(BalanceUpdatePost draft, BalanceSnapshot live)
    {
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
                    Markdown = markdown[(markdown.IndexOf("\n## ", StringComparison.Ordinal) + 1)..],
                };
            }
        }

        if (pending?.Snapshot == draft.PendingAuto?.Snapshot && pending?.Markdown == draft.PendingAuto?.Markdown) return;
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
        draft.Working = Template(changes, "en", kind);
        draft.Working.SourceHash = HashOf(draft.Working);
        foreach (var language in BalanceMarkdown.SupportedLanguages.Where(language => language != "en"))
        {
            var translated = Template(changes, language, kind);
            draft.Working.Translations[language] = new BalanceTranslation
            {
                Title = translated.Title,
                Body = translated.Body,
                SourceHash = draft.Working.SourceHash,
            };
        }

        draft.BaseSnapshot = baseline.Hash;
        draft.CoversSnapshot = live.Hash;
        draft.Changes = changes.ToList();
        draft.PendingAuto = null;
        Save(draft, SystemActor, "generate-auto");
        return draft;
    }

    private BalanceContent Template(IReadOnlyList<BalanceChange> changes, string language, BalancePostKind kind)
    {
        var rendered = BalanceMarkdown.Render(changes, Catalog, language, kind);
        // The title is its own field, so the body drops the rendered "# title" line.
        return new BalanceContent
        {
            SourceLang = language,
            Title = rendered.Title,
            Body = rendered.Markdown[rendered.Markdown.IndexOf('\n')..].TrimStart('\n'),
        };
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
    private static partial Regex DiscPlaceholder();

    private void CheckPublishable(BalanceContent content)
    {
        var codes = new List<string>();
        if (string.IsNullOrWhiteSpace(content.Title)) codes.Add("title_required");
        if (string.IsNullOrWhiteSpace(content.Body)) codes.Add("body_required");

        var texts = new List<string> { content.Title, content.Body };
        foreach (var (language, translation) in content.Translations)
        {
            if (language != content.SourceLang && translation.Origin == TranslationOrigins.Manual)
            {
                texts.Add(translation.Title);
                texts.Add(translation.Body);
            }
        }

        var unknown = texts.SelectMany(text => DiscPlaceholder().Matches(text))
            .Select(match => match.Groups[1].Value.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(name => (Name: name, Resolution: Catalog.Resolve(name)))
            .Where(entry => entry.Resolution.Match is null)
            .Select(entry => new
            {
                name = entry.Name,
                suggestions = entry.Resolution.Suggestions
                    .Select(disc => new { id = disc.Id, en = disc.NameEn, ja = disc.NameJa }),
            })
            .ToList();
        if (unknown.Count > 0) codes.Add("unknown_disc");

        if (codes.Count > 0)
        {
            throw new BalanceRequestException(422, new
            {
                errors = codes.Select(code => new { code }),
                unknownDiscs = unknown,
            });
        }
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
