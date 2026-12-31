using Xunit;
using System.Text.Json;
using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.Extensions.Logging.Abstractions;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceUpdatesStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-updates-").FullName;
    private static readonly NameCatalog Catalog = new([Disc(1, "Alpha", "アルファ"), Disc(2, "Beta", "ベータ")]);

    private static CatalogEntity Disc(int id, string en, string ja) =>
        new(EntityKind.Disc, id, new Dictionary<string, string> { ["en"] = en, ["ja"] = ja });
    private static readonly BalanceSnapshot Reference = Snapshot(1, 1);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static BalanceSnapshot Snapshot(double alpha, double beta)
    {
        var discs = new SortedDictionary<int, EntityStats>();
        foreach (var (id, damage) in new[] { (1, alpha), (2, beta) })
        {
            discs[id] = new EntityStats(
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
    public void Lost_state_file_rebuilds_the_baseline_from_the_newest_announcement()
    {
        for (var value = 2; value <= 7; value++)
        {
            var service = Boot(value, 1);
            var draft = Draft(service);
            service.Publish(draft.Id, draft.Revision, "ana");
        }

        File.Delete(Path.Combine(_directory, "state.json"));

        Assert.Null(Boot(7, 1).Status.AutoDraftId);
    }

    [Fact]
    public void Failed_write_leaves_no_temporary_file()
    {
        // A directory where state.json goes makes the final rename fail.
        Directory.CreateDirectory(Path.Combine(_directory, "state.json"));
        var service = new BalanceUpdatesService(
            new BalancePostStore(_directory), () => Snapshot(2, 1), _ => Reference, Catalog,
            new NullBalanceTranslationQueue(), TimeProvider.System, NullLogger.Instance);

        service.Initialize();

        Assert.Equal("failed", service.Status.DiffState);
        Assert.Empty(Directory.EnumerateFiles(_directory, "*.tmp", SearchOption.AllDirectories));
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
        Assert.Contains("unknown_name", json);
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

    // ---- first run: shipped values against panel overrides ----

    private BalanceUpdatesService BootShipped(BalanceSnapshot live, BalanceSnapshot shipped, BalanceSnapshot? reference = null)
    {
        var service = new BalanceUpdatesService(
            new BalancePostStore(_directory), () => live, _ => reference ?? Reference, Catalog,
            new NullBalanceTranslationQueue(), TimeProvider.System, NullLogger.Instance, () => shipped);
        service.Initialize();
        return service;
    }

    private BalanceUpdatesService BootShipped(double alpha, double beta, double shippedAlpha, double shippedBeta) =>
        BootShipped(Snapshot(alpha, beta), Snapshot(shippedAlpha, shippedBeta));

    private static BalanceUpdatePost Corrections(BalanceUpdatesService service) =>
        service.Get(BalanceUpdatesService.CorrectionsPostId);

    [Fact]
    public void Shipped_differences_become_a_neutral_manual_corrections_draft_only()
    {
        var service = BootShipped(2, 3, 2, 3);

        Assert.Null(service.Status.AutoDraftId);
        var draft = Assert.Single(service.List());
        Assert.Equal((BalancePostKinds.Manual, BalancePostStatuses.Draft), (draft.Kind, draft.Status));
        Assert.Equal("Damage value corrections", draft.Working.Title);
        Assert.Contains("- {{ Alpha }}: damage x1 → x2\n", draft.Working.Body);
        Assert.Contains("- {{ Beta }}: damage x1 → x3\n", draft.Working.Body);
        Assert.DoesNotContain("## ", draft.Working.Body);
        Assert.All(draft.Changes, c => Assert.Equal(ChangeDirection.Neutral, c.Direction));
        Assert.Equal(4, draft.Working.Translations.Count);
        Assert.All(draft.Working.Translations.Values, t =>
        {
            Assert.Contains("x1 → x2", t.Body);
            Assert.DoesNotContain("## ", t.Body);
        });
    }

    [Fact]
    public void Overridden_values_stay_in_the_initial_draft()
    {
        // Alpha comes from the shipped config, beta from a panel override.
        var service = BootShipped(2, 3, 2, 1.5);

        var initial = Draft(service);
        Assert.Equal(BalancePostKinds.Initial, initial.Kind);
        Assert.Contains("x1.5 → x3", initial.Working.Body);
        Assert.DoesNotContain("{{ Alpha }}", initial.Working.Body);
        Assert.Contains("{{ Alpha }}", Corrections(service).Working.Body);
        Assert.DoesNotContain("{{ Beta }}", Corrections(service).Working.Body);
    }

    [Fact]
    public void Without_shipped_differences_there_is_no_corrections_draft()
    {
        var service = BootShipped(2, 1, 1, 1);

        Assert.Equal(BalancePostKinds.Initial, Assert.Single(service.List()).Kind);
    }

    [Theory]
    [InlineData("publish")]
    [InlineData("dismiss")]
    [InlineData("delete")]
    public void Corrections_are_created_once_and_never_move_the_baseline_or_reappear(string action)
    {
        var service = BootShipped(2, 3, 2, 3);
        var corrections = Corrections(service);
        var baseline = new BalancePostStore(_directory).LoadState()!.Baseline;
        _ = action switch
        {
            "publish" => service.Publish(corrections.Id, corrections.Revision, "ana"),
            "dismiss" => service.Dismiss(corrections.Id, corrections.Revision, "ana"),
            _ => service.Delete(corrections.Id, corrections.Revision, "ana"),
        };

        service = BootShipped(2, 3, 2, 3);
        Assert.Null(service.Status.AutoDraftId);
        Assert.Equal(action == "delete" ? 0 : 1, service.List().Count);
        Assert.Equal(baseline, new BalancePostStore(_directory).LoadState()!.Baseline);

        // A later real change starts from the corrected value, not from the reference one.
        var next = Draft(BootShipped(4, 3, 4, 3));
        Assert.Equal(BalancePostKinds.Auto, next.Kind);
        Assert.Contains("x2 → x4", next.Working.Body);
        Assert.DoesNotContain("x1 →", next.Working.Body);
        Assert.DoesNotContain("{{ Beta }}", next.Working.Body);
    }

    // ---- discs added and removed ----

    private static BalanceSnapshot Discs(int count, double damage = 1)
    {
        var discs = new SortedDictionary<int, EntityStats>();
        for (var id = 1; id <= count; id++)
        {
            discs[id] = new EntityStats(
                new SortedDictionary<string, double> { [BalanceFields.DamageMax] = id == 1 ? damage : 1 },
                new SortedDictionary<string, SortedDictionary<string, double>>());
        }

        return BalanceSnapshot.Create(discs, DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void Added_and_removed_discs_are_staff_notes_and_never_public()
    {
        BootShipped(Discs(8), Discs(8), Discs(8));

        var service = BootShipped(Discs(9, damage: 2), Discs(8), Discs(8));
        var draft = Draft(service);
        Assert.Equal([new BalanceNote("entity_added", EntityKind.Disc, 9)], draft.Notes);
        Assert.Equal([new BalanceNote("entity_added", EntityKind.Disc, 9)], service.Status.Notes);
        Assert.All(draft.Changes, c => Assert.Equal(1, c.EntityId));
        Assert.Equal(1, Count(draft.Working.Body, "{{"));

        // Five discs gone at once is still accepted; six is not.
        service = BootShipped(Discs(4), Discs(8), Discs(8));
        Assert.Equal("ready", service.Status.DiffState);
        Assert.Contains(new BalanceNote("entity_removed", EntityKind.Disc, 8), service.Status.Notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mass_disappearance_fails_the_diff_and_writes_nothing(bool edited)
    {
        BootShipped(Discs(8), Discs(8), Discs(8));
        var service = BootShipped(Discs(8, damage: 2), Discs(8), Discs(8));
        var draft = Draft(service);
        if (edited) service.Update(draft.Id, draft.Revision, "ana", "Mine", "text", null);
        var store = new BalancePostStore(_directory);
        var revision = store.LoadPost(draft.Id)!.Revision;
        var state = store.LoadState()!;

        service = BootShipped(Discs(2, damage: 3), Discs(8), Discs(8));

        Assert.Equal(("failed", "discs_missing"), (service.Status.DiffState, service.Status.StoreError));
        var after = store.LoadState()!;
        Assert.Equal((state.Baseline, state.Live), (after.Baseline, after.Live));
        Assert.Equal(revision, store.LoadPost(draft.Id)!.Revision);
        Assert.Single(store.LoadPosts());
    }
}
