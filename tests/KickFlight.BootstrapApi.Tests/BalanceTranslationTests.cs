using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.BalanceUpdates;
using KickFlight.BootstrapApi.ChatTranslation;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceTranslationTests : IDisposable
{
    private const string Body =
        "## Buffs\n\n- {{ Alpha }}: damage 1.5 → 2 and `code_1`, cooldown 10s\n- See [notes](https://example.com/a?v=2) for +5%.\n\nThanks for 3 years!";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "kf-translate-" + Guid.NewGuid().ToString("N"));
    private readonly List<BalanceTranslationQueue> _queues = [];

    public void Dispose()
    {
        foreach (var queue in _queues) queue.StopAsync(default).GetAwaiter().GetResult();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Echoes the document with a language tag, unless told to do something else.</summary>
    private sealed class FakeClient(Func<GenerationRequest, JsonObject, GenerationResult>? respond = null) : ITextGenerationClient
    {
        private int _running;
        public List<GenerationRequest> Requests { get; } = [];
        public int MaxRunning { get; private set; }
        public TaskCompletionSource? Gate { get; set; }

        public async Task<GenerationResult> GenerateAsync(GenerationRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
                MaxRunning = Math.Max(MaxRunning, ++_running);
            }

            try
            {
                if (Gate is not null) await Gate.Task.WaitAsync(cancellationToken);
                await Task.Delay(1, cancellationToken);
                var input = (JsonObject)JsonNode.Parse(request.UserText)!;
                return respond?.Invoke(request, input) ?? Echo(input);
            }
            finally
            {
                lock (Requests) _running--;
            }
        }

        public static GenerationResult Echo(JsonObject input) => new(GenerationOutcome.Success, input.ToJsonString());
    }

    private (BalanceUpdatesService Service, BalanceTranslationQueue Queue) Build(
        ITextGenerationClient? client, BalanceTranslationOptions? options = null, bool start = true)
    {
        BalanceUpdatesService? service = null;
        var queue = new BalanceTranslationQueue(
            () => service!, client, options ?? new BalanceTranslationOptions { RetryDelayMs = 0 }, NullLogger.Instance);
        var snapshot = BalanceSnapshot.Create(new SortedDictionary<int, EntityStats>(), DateTimeOffset.UnixEpoch);
        service = new BalanceUpdatesService(
            new BalancePostStore(_directory), () => snapshot, live => live,
            new NameCatalog([new CatalogEntity(EntityKind.Disc, 1, new Dictionary<string, string> { ["en"] = "Alpha" })]),
            queue, TimeProvider.System, NullLogger.Instance);
        _queues.Add(queue);
        if (start) queue.StartAsync(default).GetAwaiter().GetResult();
        return (service, queue);
    }

    private static async Task Idle(BalanceTranslationQueue queue)
    {
        for (var i = 0; i < 1000 && queue.Outstanding > 0; i++) await Task.Delay(10);
        Assert.Equal(0, queue.Outstanding);
    }

    private static BalanceUpdatePost Publish(BalanceUpdatesService service, BalanceUpdatePost post) =>
        service.Publish(post.Id, service.Get(post.Id).Revision, "op");

    private static BalanceUpdatePost Draft(BalanceUpdatesService service, string body = Body) =>
        service.Create("op", "Patch 2", body, "en");

    [Fact]
    public async Task TranslatesKeepingTokensWithoutMovingTheRevision()
    {
        var client = new FakeClient();
        var (service, queue) = Build(client);
        var published = Publish(service, Draft(service));
        await Idle(queue);

        var post = service.Get(published.Id);
        Assert.Equal(published.Revision, post.Revision);
        Assert.Equal(published.UpdatedAt, post.UpdatedAt);
        foreach (var content in new[] { post.Working, post.Published! })
        {
            Assert.Equal(["es", "ja", "pt", "zh"], content.Translations.Keys.Order());
            Assert.All(content.Translations.Values, translation =>
            {
                Assert.Equal(("auto", "ready", content.SourceHash), (translation.Origin, translation.State, translation.SourceHash));
                Assert.Equal("Patch 2", translation.Title);
                Assert.Equal(Body, translation.Body);
            });
        }

        Assert.Equal(4, client.Requests.Count);
        Assert.Equal(1, client.MaxRunning);
        var sent = JsonNode.Parse(client.Requests[0].UserText)!["body"]!.GetValue<string>();
        foreach (var hidden in new[] { "Alpha", "1.5", "→", "code_1", "example.com", "10s", "5%", "3 years" })
        {
            Assert.DoesNotContain(hidden, sent);
        }
    }

    [Fact]
    public void ProtectsNumberExpressionsAsOneMarkerAndKeepsOrderedListNumbers()
    {
        var values = new List<string>();
        var text = BalanceTranslationText.Protect("1. damage 1.5 → 2\n2. x1.5 and -20%", values);

        Assert.Equal("1. damage ⟦0⟧\n2. ⟦1⟧ and ⟦2⟧", text);
        Assert.Equal(["1.5 → 2", "x1.5", "-20%"], values);
        Assert.Equal("1. damage 1.5 → 2\n2. x1.5 and -20%", BalanceTranslationText.Restore(text, values));
    }

    [Theory]
    [InlineData("- a ⟦0⟧\n- b ⟦1⟧", "- a\n- b ⟦1⟧", "placeholder_mismatch")]
    [InlineData("- a ⟦0⟧\n- b ⟦1⟧", "- a ⟦0⟧ ⟦0⟧\n- b ⟦1⟧", "placeholder_mismatch")]
    [InlineData("- a ⟦0⟧\n- b ⟦1⟧", "- a ⟦0⟧\n- b ⟦1⟧ ⟦2⟧", "placeholder_mismatch")]
    [InlineData("- a ⟦0⟧\n- b ⟦1⟧", "- a ⟦1⟧\n- b ⟦0⟧", "placeholder_mismatch")]
    [InlineData("- a ⟦0⟧", "- a ⟦0⟧ http://evil.test", "placeholder_mismatch")]
    [InlineData("## T\n\n- a\n- b", "## T\n\n- a b", "structure_mismatch")]
    [InlineData("one\n\ntwo", "one two", "structure_mismatch")]
    [InlineData("## T\n\ntext", "### T\n\ntext", "structure_mismatch")]
    [InlineData("## T\n\n- a ⟦0⟧", "## U\n\n- b ⟦0⟧", null)]
    public void ChecksTheAnswer(string source, string answer, string? code) =>
        Assert.Equal(code, BalanceTranslationText.Check(source, answer));

    [Fact]
    public async Task CorruptedOutputIsRetriedTwiceThenFails()
    {
        var client = new FakeClient((_, input) =>
        {
            input["body"] = "lost everything";
            return FakeClient.Echo(input);
        });
        var (service, queue) = Build(client);
        var published = Publish(service, Draft(service));
        await Idle(queue);

        Assert.Equal(12, client.Requests.Count);
        Assert.All(service.Get(published.Id).Published!.Translations.Values, translation =>
        {
            Assert.Equal(("failed", "placeholder_mismatch"), (translation.State, translation.Error));
            Assert.Empty(translation.Body);
        });
    }

    [Fact]
    public async Task PreviewingDoesNotRetryFailedTranslations()
    {
        var client = new FakeClient((_, input) =>
        {
            input["body"] = "lost everything";
            return FakeClient.Echo(input);
        });
        var (service, queue) = Build(client);
        var draft = Draft(service);
        service.QueueTranslations(draft.Id, draft.Revision, retryFailed: false);
        await Idle(queue);
        var sent = client.Requests.Count;

        service.QueueTranslations(draft.Id, draft.Revision, retryFailed: false);
        await Idle(queue);
        Assert.Equal(sent, client.Requests.Count);

        Publish(service, draft);
        await Idle(queue);
        Assert.True(client.Requests.Count > sent);
    }

    [Fact]
    public async Task ManualTextIsOnlyReplacedByAnExplicitRetry()
    {
        var client = new FakeClient();
        var (service, queue) = Build(client);
        var draft = Draft(service);
        draft = service.SetTranslation(draft.Id, draft.Revision, "op", "es", "Parche", "Texto manual");
        var published = Publish(service, draft);
        await Idle(queue);

        Assert.Equal(3, client.Requests.Count);
        var es = service.Get(published.Id).Published!.Translations["es"];
        Assert.Equal(("manual", "Texto manual"), (es.Origin, es.Body));

        service.RetryTranslation(published.Id, "op", "es");
        await Idle(queue);

        var post = service.Get(published.Id);
        Assert.Equal(4, client.Requests.Count);
        Assert.Equal(published.Revision, post.Revision);
        Assert.Equal(("auto", "ready", Body), (post.Published!.Translations["es"].Origin,
            post.Published.Translations["es"].State, post.Working.Translations["es"].Body));
    }

    [Fact]
    public async Task ResultForAnEditedSourceIsDiscarded()
    {
        var client = new FakeClient { Gate = new() };
        var (service, queue) = Build(client);
        var published = Publish(service, Draft(service));
        for (var i = 0; i < 500 && client.Requests.Count == 0; i++) await Task.Delay(10);

        // The operator's revision is still good while the translation runs.
        service.Update(published.Id, published.Revision, "op", null, "Rewritten", null);
        client.Gate.SetResult();
        await Idle(queue);

        var post = service.Get(published.Id);
        Assert.All(post.Working.Translations.Values, t => Assert.Equal(("outdated", ""), (t.State, t.Body)));
        // The published copy still holds the old text, so it gets its translations.
        Assert.All(post.Published!.Translations.Values, t => Assert.Equal(("ready", Body), (t.State, t.Body)));
    }

    [Fact]
    public async Task UntouchedTemplatesAreNeverSent()
    {
        var client = new FakeClient();
        var (service, queue) = Build(client);
        var draft = Draft(service);
        var store = new BalancePostStore(_directory);
        var stored = store.LoadPost(draft.Id)!;
        foreach (var language in new[] { "es", "ja", "zh", "pt" })
        {
            stored.Working.Translations[language] = new BalanceTranslation
            {
                Title = "t", Body = "b", SourceHash = stored.Working.SourceHash,
            };
        }

        store.SavePost(stored);
        var published = Publish(service, stored);
        await Idle(queue);

        Assert.Empty(client.Requests);
        Assert.All(service.Get(published.Id).Published!.Translations.Values, t => Assert.Equal("template", t.Origin));
    }

    [Fact]
    public async Task TwoPostsAreTranslatedOneRequestAtATime()
    {
        var client = new FakeClient();
        var (service, queue) = Build(client);
        var first = Publish(service, Draft(service));
        var second = Publish(service, Draft(service, "Other text 7"));
        Publish(service, first);
        await Idle(queue);

        Assert.Equal(8, client.Requests.Count);
        Assert.Equal(1, client.MaxRunning);
        Assert.All(service.Get(second.Id).Published!.Translations.Values, t => Assert.Equal("Other text 7", t.Body));
    }

    [Fact]
    public async Task PendingWorkResumesAfterARestart()
    {
        var (before, _) = Build(new FakeClient(), start: false);
        var published = Publish(before, Draft(before));
        Assert.All(before.Get(published.Id).Published!.Translations.Values, t => Assert.Equal("pending", t.State));

        var client = new FakeClient();
        var (after, queue) = Build(client);
        for (var i = 0; i < 500 && client.Requests.Count < 4; i++) await Task.Delay(10);
        await Idle(queue);

        Assert.All(after.Get(published.Id).Published!.Translations.Values, t => Assert.Equal("ready", t.State));
    }

    [Fact]
    public void MissingKeyFailsWithoutBlockingThePublish()
    {
        var (service, _) = Build(client: null);
        var published = Publish(service, Draft(service));

        var post = service.Get(published.Id);
        Assert.Equal("published", post.Status);
        Assert.All(post.Published!.Translations.Values, t => Assert.Equal(("failed", "missing_key"), (t.State, t.Error)));
    }

    [Theory]
    [InlineData(400, GenerationOutcome.Permanent, 1, "provider_rejected")]
    [InlineData(503, GenerationOutcome.Retryable, 3, "provider_unavailable")]
    public async Task ProviderErrorsBecomeCodes(int status, GenerationOutcome outcome, int attempts, string code)
    {
        var client = new FakeClient((_, _) => new GenerationResult(outcome, HttpStatus: status));
        var (service, queue) = Build(client);
        var published = Publish(service, Draft(service));
        await Idle(queue);

        Assert.Equal(4 * attempts, client.Requests.Count);
        Assert.All(service.Get(published.Id).Published!.Translations.Values, t => Assert.Equal(code, t.Error));
    }

    [Fact]
    public async Task LongPostsAreSplitAtBlocksAndJoinedBack()
    {
        var body = string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"## Part {i}\n\n- {new string('a', 100)} {i}"));
        var client = new FakeClient();
        var (service, queue) = Build(client, new BalanceTranslationOptions { ChunkChars = 500 });
        var published = Publish(service, Draft(service, body));
        await Idle(queue);

        Assert.True(client.Requests.Count > 4 * 5);
        Assert.All(client.Requests, request =>
            Assert.True(JsonNode.Parse(request.UserText)!["body"]!.GetValue<string>().Length <= 500));
        Assert.All(service.Get(published.Id).Published!.Translations.Values, t => Assert.Equal(body, t.Body));
    }

    [Theory]
    [InlineData(2, 100, "post_cap_reached")]
    [InlineData(100, 2, "daily_cap_reached")]
    public async Task CapsStopFurtherTranslations(int perPost, int perDay, string code)
    {
        var client = new FakeClient();
        var (service, queue) = Build(client, new BalanceTranslationOptions { MaxPerPost = perPost, MaxPerDay = perDay });
        var published = Publish(service, Draft(service));
        await Idle(queue);

        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(2, service.Get(published.Id).Published!.Translations.Values.Count(t => t.Error == code));
    }
}
