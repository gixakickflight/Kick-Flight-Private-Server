using Xunit;
using System.Text.Json;
using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.Extensions.Logging.Abstractions;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceUpdatesStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-updates-").FullName;
    private static readonly DiscCatalog Catalog = new([new CatalogDisc(1, "Alpha", "アルファ"), new CatalogDisc(2, "Beta", "ベータ")]);
    private static readonly BalanceSnapshot Reference = Snapshot(1, 1);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static BalanceSnapshot Snapshot(double alpha, double beta)
    {
        var discs = new SortedDictionary<int, DiscStats>();
        foreach (var (id, damage) in new[] { (1, alpha), (2, beta) })
        {
            discs[id] = new DiscStats(
                new SortedDictionary<string, double> { [BalanceFields.DamageMin] = damage, [BalanceFields.DamageMax] = damage },
                new SortedDictionary<string, SortedDictionary<string, double>>());
        }

        return BalanceSnapshot.Create(discs, DateTimeOffset.UnixEpoch);
    }

    /// <summary>A server start with these live values.</summary>
    private BalanceUpdatesService Boot(double alpha, double beta)
    {
        var service = new BalanceUpdatesService(
            new BalancePostStore(_directory), () => Snapshot(alpha, beta), _ => Reference, Catalog,
            new NullBalanceTranslationQueue(), TimeProvider.System, NullLogger.Instance);
        service.Initialize();
        Assert.Equal("ready", service.Status.DiffState);
        return service;
    }

    private static BalanceUpdatePost Draft(BalanceUpdatesService service) => service.Get(service.Status.AutoDraftId!);

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void First_run_drafts_an_initial_post_in_all_languages()
    {
        var draft = Draft(Boot(2, 1));

        Assert.Equal(BalancePostKinds.Initial, draft.Kind);
        Assert.False(draft.HumanEdited);
        Assert.Contains("{{ Alpha }}", draft.Working.Body);
        Assert.False(draft.Working.Body.StartsWith("# ", StringComparison.Ordinal));
        Assert.Equal(["es", "ja", "pt", "zh"], draft.Working.Translations.Keys.Order(StringComparer.Ordinal));
        Assert.All(draft.Working.Translations.Values, t =>
        {
            Assert.Equal((TranslationOrigins.Template, TranslationStates.Ready), (t.Origin, t.State));
            Assert.Equal(draft.Working.SourceHash, t.SourceHash);
        });
    }

    [Fact]
    public void Untouched_draft_follows_the_values_and_is_removed_when_they_revert()
    {
        var first = Draft(Boot(2, 1));
        Assert.Equal(first.Revision, Draft(Boot(2, 1)).Revision);

        var second = Draft(Boot(3, 1));
        Assert.Equal(first.Id, second.Id);
        Assert.Contains("x1 → x3", second.Working.Body);

        var reverted = Boot(1, 1);
        Assert.Null(reverted.Status.AutoDraftId);
        Assert.Empty(reverted.List());
    }

    [Fact]
    public void Edited_draft_keeps_its_text_across_three_restarts_and_merges_pending_changes()
    {
        var service = Boot(2, 1);
        var draft = Draft(service);
        service.Update(draft.Id, draft.Revision, "ana", "Mine", "- {{ Alpha }}: my words", null);

        foreach (var (alpha, beta) in new[] { (2d, 3d), (4d, 3d), (4d, 5d) })
        {
            service = Boot(alpha, beta);
            var current = Draft(service);
            Assert.Equal((draft.Id, "Mine", "- {{ Alpha }}: my words"), (current.Id, current.Working.Title, current.Working.Body));
            Assert.Equal(Snapshot(2, 1).Hash, current.CoversSnapshot);
            Assert.Equal(Snapshot(alpha, beta).Hash, current.PendingAuto!.Snapshot);
            Assert.True(service.Status.HasNewChanges);
            Assert.Single(service.List());
        }

        var merged = service.MergeAuto(draft.Id, Draft(service).Revision, "ana");
        Assert.StartsWith("- {{ Alpha }}: my words\n\n## ", merged.Working.Body);
        Assert.Contains("x2 → x4", merged.Working.Body);
        Assert.Contains("x1 → x5", merged.Working.Body);
        Assert.Equal(Snapshot(4, 5).Hash, merged.CoversSnapshot);
        Assert.Null(merged.PendingAuto);
        Assert.All(merged.Working.Translations.Values, t => Assert.Equal(TranslationStates.Outdated, t.State));
        Assert.False(service.Status.HasNewChanges);
    }

    [Fact]
    public void Publish_dismiss_and_restart_neither_lose_nor_repeat_changes()
    {
        var service = Boot(2, 1);
        var first = Draft(service);
        service.Update(first.Id, first.Revision, "ana", "One", "text", null);

        // Beta changes after the edit and is not merged: it has to show up in the next draft.
        service = Boot(2, 3);
        service.Publish(first.Id, Draft(service).Revision, "ana");
        var second = Draft(service);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(BalancePostKinds.Auto, second.Kind);
        Assert.Contains("{{ Beta }}", second.Working.Body);
        Assert.DoesNotContain("{{ Alpha }}", second.Working.Body);

        service = Boot(2, 3);
        Assert.Equal(1, Count(Draft(service).Working.Body, "{{ Beta }}"));
        service.Dismiss(second.Id, second.Revision, "ana");
        Assert.Null(service.Status.AutoDraftId);
        Assert.Null(Boot(2, 3).Status.AutoDraftId);

        var third = Draft(Boot(4, 3));
        Assert.Contains("x2 → x4", third.Working.Body);
        Assert.DoesNotContain("{{ Beta }}", third.Working.Body);
    }

    [Fact]
    public void Manual_posts_and_deleted_drafts_do_not_move_the_baseline()
    {
        var service = Boot(2, 1);
        var manual = service.Create("ana", "News", "text", "es");
        service.Publish(manual.Id, manual.Revision, "ana");
        var draft = Draft(service);
        service.Delete(draft.Id, draft.Revision, "ana");
        Assert.Null(service.Status.AutoDraftId);

        var next = Draft(Boot(2, 1));
        Assert.NotEqual(draft.Id, next.Id);
        Assert.Equal(Reference.Hash, next.BaseSnapshot);
    }

    [Fact]
    public void A_publish_whose_state_was_not_saved_is_finished_on_the_next_start()
    {
        var service = Boot(2, 1);
        var draft = Draft(service);
        var state = File.ReadAllText(Path.Combine(_directory, "state.json"));
        service.Publish(draft.Id, draft.Revision, "ana");
        File.WriteAllText(Path.Combine(_directory, "state.json"), state);

        Assert.Null(Boot(2, 1).Status.AutoDraftId);
    }

    [Fact]
    public void Stale_revision_is_a_conflict()
    {
        var service = Boot(2, 1);
        var draft = Draft(service);
        service.Update(draft.Id, draft.Revision, "ana", "Mine", null, null);

        var error = Assert.Throws<BalanceRequestException>(() =>
            service.Update(draft.Id, draft.Revision, "bo", "Theirs", null, null));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal($$"""{"currentRevision":{{draft.Revision + 1}},"savedBy":"ana"}""", JsonSerializer.Serialize(error.Body));
    }

    [Fact]
    public void Unknown_disc_allows_saving_but_blocks_publishing()
    {
        var service = Boot(1, 1);
        var post = service.Create("ana", "T", "{{ Alpa }} is better", null);

        var error = Assert.Throws<BalanceRequestException>(() => service.Publish(post.Id, post.Revision, "ana"));
        Assert.Equal(422, error.StatusCode);
        var json = JsonSerializer.Serialize(error.Body);
        Assert.Contains("unknown_disc", json);
        Assert.Contains("\"name\":\"Alpa\"", json);
        Assert.Contains("\"en\":\"Alpha\"", json);

        post = service.Update(post.Id, post.Revision, "ana", null, "{{ Alpha }} is better", null);
        post = service.SetTranslation(post.Id, post.Revision, "ana", "es", "T", "{{ Gamma }} mejora");
        Assert.Throws<BalanceRequestException>(() => service.Publish(post.Id, post.Revision, "ana"));
        post = service.SetTranslation(post.Id, post.Revision, "ana", "es", "T", "{{ アルファ }} mejora");
        Assert.Equal(BalancePostStatuses.Published, service.Publish(post.Id, post.Revision, "ana").Status);
    }

    [Fact]
    public void Editing_a_published_post_stays_private_until_republished()
    {
        var service = Boot(1, 1);
        var post = service.Create("ana", "Old", "old", null);
        post = service.SetTranslation(post.Id, post.Revision, "ana", "es", "Viejo", "viejo");
        post = service.Publish(post.Id, post.Revision, "ana");

        post = service.Update(post.Id, post.Revision, "ana", "New", "new", null);
        Assert.Equal((BalancePostStatuses.Published, "Old"), (post.Status, post.Published!.Title));
        Assert.Equal(TranslationStates.Outdated, post.Working.Translations["es"].State);
        Assert.Equal("viejo", post.Working.Translations["es"].Body);
        post = service.AcceptTranslation(post.Id, post.Revision, "ana", "es");
        Assert.Equal(TranslationStates.Ready, post.Working.Translations["es"].State);

        post = service.Publish(post.Id, post.Revision, "ana");
        Assert.Equal("New", post.Published!.Title);
        Assert.Throws<BalanceRequestException>(() => service.Delete(post.Id, post.Revision, "ana"));
        post = service.Unpublish(post.Id, post.Revision, "ana");
        service.Delete(post.Id, post.Revision, "ana");
        Assert.Empty(service.List());
        Assert.Contains("\"action\":\"delete\"", File.ReadAllText(Path.Combine(_directory, "audit.jsonl")));
    }
}
