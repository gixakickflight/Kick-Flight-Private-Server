using System.Globalization;
using System.Text.Json;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// The store side of automatic translation. None of these writes moves the revision, the update time or HumanEdited,
/// so an operator who is editing never gets a conflict from them.
/// </summary>
public sealed partial class BalanceUpdatesService
{
    private const string UsageFile = "translation-usage.json";

    private sealed class TranslationUsage
    {
        public string Day { get; set; } = "";
        public int DayCount { get; set; }
        public Dictionary<string, int> Posts { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>After a publish: marks what needs a translation and returns the source hashes with pending work.</summary>
    public IReadOnlyList<string> MarkTranslationsPending(string postId, bool retryFailed = true) => Locked(() =>
    {
        var post = Find(postId);
        var changed = false;
        foreach (var content in Contents(post))
        {
            foreach (var language in BalanceMarkdown.SupportedLanguages.Where(l => l != content.SourceLang))
            {
                if (!content.Translations.TryGetValue(language, out var translation))
                {
                    content.Translations[language] = new BalanceTranslation
                    {
                        Origin = TranslationOrigins.Auto,
                        State = TranslationStates.Pending,
                    };
                    changed = true;
                    continue;
                }

                if (translation.Origin == TranslationOrigins.Manual) continue;
                if (!retryFailed && translation.State == TranslationStates.Failed) continue;

                var current = translation.SourceHash == content.SourceHash && translation.Body.Length > 0;
                var state = current && (translation.Origin == TranslationOrigins.Template ||
                                        translation.State is TranslationStates.Ready or TranslationStates.Outdated)
                    ? TranslationStates.Ready
                    : TranslationStates.Pending;
                if (translation.State == state) continue;

                translation.State = state;
                translation.Error = null;
                changed = true;
            }
        }

        if (changed) _store.SavePost(post);
        return PendingHashes(post);
    });

    /// <summary>The explicit "translate again": the only way a manual translation gets replaced.</summary>
    public BalanceUpdatePost RetryTranslation(string id, string? actor, string language)
    {
        var hash = Locked(() =>
        {
            var who = Actor(actor);
            var post = Find(id);
            CheckEditable(post);
            CheckTranslationLanguage(post.Working, language);
            var source = post.Working.SourceHash;
            foreach (var content in Contents(post).Where(c => c.SourceHash == source))
            {
                if (!content.Translations.TryGetValue(language, out var translation))
                {
                    content.Translations[language] = translation = new BalanceTranslation { Origin = TranslationOrigins.Auto };
                }

                translation.State = TranslationStates.Pending;
                translation.Error = null;
                translation.Retranslate = translation.Origin == TranslationOrigins.Manual;
            }

            _store.SavePost(post);
            Audit(who, "retry:" + language, post);
            return source;
        });

        try
        {
            (_translations as BalanceTranslationQueue)?.Schedule(id, hash);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not queue a translation of balance post {PostId} ({Error})", id, ex.GetType().Name);
        }

        return Get(id);
    }

    /// <summary>Everything left pending, for a restart.</summary>
    public IReadOnlyList<(string PostId, string Hash)> PendingTranslationJobs() => Locked(() => _store.LoadPosts()
        .Where(Translatable)
        .SelectMany(post => PendingHashes(post).Select(hash => (post.Id, hash)))
        .ToList());

    public IReadOnlyList<string> PendingTranslationLanguages(string postId, string hash) => Locked(() =>
        LoadTranslatable(postId) is { } post
            ? Contents(post)
                .Where(content => content.SourceHash == hash)
                .SelectMany(content => content.Translations.Where(t => Waiting(t.Value)).Select(t => t.Key))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToList()
            : []);

    /// <summary>The text to translate, or null when nothing waits for this language of this text any more.</summary>
    public (string Language, string Title, string Body)? PendingTranslationSource(string postId, string hash, string language) =>
        Locked<(string, string, string)?>(() =>
        {
            var content = LoadTranslatable(postId) is { } post
                ? Contents(post).FirstOrDefault(c => c.SourceHash == hash &&
                    c.Translations.TryGetValue(language, out var translation) && Waiting(translation))
                : null;
            return content is null ? null : (content.SourceLang, content.Title, content.Body);
        });

    /// <summary>Writes a result wherever the same source text still waits for it; otherwise it is discarded.</summary>
    public void CompleteTranslation(string postId, string hash, string language, BalanceTranslationResult result) => Locked(() =>
    {
        if (LoadTranslatable(postId) is not { } post) return false;

        var changed = false;
        foreach (var content in Contents(post).Where(c => c.SourceHash == hash))
        {
            if (!content.Translations.TryGetValue(language, out var translation) || !Waiting(translation)) continue;

            if (result.Error is null)
            {
                (translation.Title, translation.Body) = (result.Title!, result.Body!);
                translation.Origin = TranslationOrigins.Auto;
                translation.State = TranslationStates.Ready;
                translation.SourceHash = hash;
            }
            else
            {
                translation.State = TranslationStates.Failed;
            }

            translation.Error = result.Error;
            translation.Retranslate = false;
            changed = true;
        }

        if (changed) _store.SavePost(post);
        return changed;
    });

    /// <summary>Counts one translation, or returns the code of the cap that forbids it.</summary>
    public string? TryCountTranslation(string postId, int maxPerPost, int maxPerDay) => Locked<string?>(() =>
    {
        var path = Path.Combine(_store.Directory, UsageFile);
        var usage = File.Exists(path)
            ? JsonSerializer.Deserialize<TranslationUsage>(File.ReadAllText(path)) ?? new()
            : new TranslationUsage();
        var today = _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (usage.Day != today) (usage.Day, usage.DayCount) = (today, 0);

        var used = usage.Posts.GetValueOrDefault(postId);
        if (used >= maxPerPost) return "post_cap_reached";
        if (usage.DayCount >= maxPerDay) return "daily_cap_reached";

        usage.DayCount++;
        usage.Posts[postId] = used + 1;
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(usage));
        File.Move(temporary, path, overwrite: true);
        return null;
    });

    private static bool Translatable(BalanceUpdatePost post) =>
        post.Status is not (BalancePostStatuses.Deleted or BalancePostStatuses.Dismissed);

    private BalanceUpdatePost? LoadTranslatable(string id) =>
        BalancePostStore.IsPostId(id) && _store.LoadPost(id) is { } post && Translatable(post) ? post : null;

    private static IEnumerable<BalanceContent> Contents(BalanceUpdatePost post) =>
        post.Published is null ? [post.Working] : [post.Working, post.Published];

    // A manual translation waits only after an explicit retry.
    private static bool Waiting(BalanceTranslation translation) => translation.State == TranslationStates.Pending &&
        (translation.Origin != TranslationOrigins.Manual || translation.Retranslate);

    private static List<string> PendingHashes(BalanceUpdatePost post) => Contents(post)
        .Where(content => content.Translations.Values.Any(Waiting))
        .Select(content => content.SourceHash)
        .Distinct()
        .ToList();
}
