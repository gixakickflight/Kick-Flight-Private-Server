using System.Net;
using System.Text;
using System.Text.Json;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenMatch;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// The gear equipped on the costume a player takes into a battle travels in that player's gearId1..3 (Gear master row ids, 0 =
// empty), which is what the client applies the stats from. Driven over HTTP against the session fake, read back from the
// assignment the client receives.
[Collection("Matchmaking static state")]
public sealed class BattleGearTests : IClassFixture<ServerTestHostFixture>
{
    private const string Host = "kickflight-api.grenge.jp";
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeOtomoSocial _session = OtomoTestEnvironment.Social;

    public BattleGearTests(ServerTestHostFixture fixture) => _factory = fixture.Factory;

    private BattleMatchmakingService Matchmaking => _factory.Services.GetRequiredService<BattleMatchmakingService>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_human_carries_the_gear_of_their_own_costume_and_bots_carry_none(bool ranked)
    {
        var ruleId = ranked ? RankedModeRotation.RuleIdAt(DateTimeOffset.UtcNow, false) : 1;
        var first = await SignInAsync();
        var second = await SignInAsync();
        var costume = await CostumeOfAsync(first);
        var secondCostume = await CostumeOfAsync(second);
        // Seeded after the startup and right before queuing: the entry reads what session holds now.
        Equip(first, (costume, [1, 2, 3]), (costume + 1, [7, 8, 9]));
        Equip(second, (secondCostume, [0, 5, 0]));

        var roster = await MatchAsync(
            (await EnterAsync(first, ruleId)).Ticket, (await EnterAsync(second, ruleId)).Ticket);

        Assert.Equal([1, 2, 3], GearsOf(roster, first));
        Assert.Equal([0, 5, 0], GearsOf(roster, second));
        var bots = roster.Where(p => p.GetProperty("kickerAiParameterId").GetInt32() > 0).ToList();
        Assert.Equal(6, bots.Count);
        Assert.All(bots, bot => Assert.Equal([0, 0, 0], Gears(bot)));
    }

    [Fact]
    public async Task Gear_of_another_costume_and_a_gear_that_does_not_exist_read_as_empty_slots()
    {
        var other = await SignInAsync();
        var unknown = await SignInAsync();
        Equip(other, (await CostumeOfAsync(other) + 1, [1, 2, 3]));
        Equip(unknown, (await CostumeOfAsync(unknown), [999999, 2, 0]));

        var roster = await MatchAsync((await EnterAsync(other, 1)).Ticket, (await EnterAsync(unknown, 1)).Ticket);

        Assert.Equal([0, 0, 0], GearsOf(roster, other));
        Assert.Equal([0, 2, 0], GearsOf(roster, unknown));
    }

    [Fact]
    public async Task A_custom_team_carries_gear_and_a_rejoin_reads_it_again()
    {
        var host = await SignInAsync();
        var guest = await SignInAsync();
        var hostCostume = await CostumeOfAsync(host);
        Equip(host, (hostCostume, [1, 0, 0]));
        Equip(guest, (await CostumeOfAsync(guest), [0, 0, 4]));

        var created = await PostAsync(host, "/battle/teamCreate", new { battleRuleId = 1, code = "gear-room" });
        var teamId = created.GetProperty("matchmakingTeamId").GetString()!;
        var joined = await PostAsync(guest, "/battle/teamJoin", new { matchmakingTeamId = teamId });
        Assert.True(Matchmaking.StartTeam(teamId, host.UserId, [host.UserId, guest.UserId]));
        var roster = await MatchAsync(created.GetProperty("battleEntryTicketId").GetString()!,
            joined.GetProperty("battleEntryTicketId").GetString()!);

        Assert.Equal([1, 0, 0], GearsOf(roster, host));
        Assert.Equal([0, 0, 4], GearsOf(roster, guest));

        var entryId = created.GetProperty("battleEntryId").GetString()!;
        Assert.True(Matchmaking.ReopenTeamAfterBattle(entryId));
        Equip(host, (hostCostume, [6, 0, 0]));
        var rejoined = await PostAsync(host, "/battle/teamRejoin", new { battleEntryId = entryId });
        Assert.True(Matchmaking.StartTeam(teamId, host.UserId, [host.UserId]));
        var again = await MatchAsync(rejoined.GetProperty("battleEntryTicketId").GetString()!);

        Assert.Equal([6, 0, 0], GearsOf(again, host));
    }

    // --- plumbing ---------------------------------------------------------------------------------------------

    private async Task<int> CostumeOfAsync(Player player)
    {
        var startup = await PostAsync(player, "/startup/index", null);
        return startup.GetProperty("userKickerList")[0].GetProperty("userKickerCostumeList")[0]
            .GetProperty("kickerCostumeId").GetInt32();
    }

    private void Equip(Player player, params (int Costume, int[] Gears)[] costumes) =>
        _session.SeedLoadout(player.Account, JsonSerializer.Serialize(new
        {
            schema_version = 1,
            decks = new Dictionary<string, int[]> { ["1"] = [3010001, 3010002, 3010003, 3010004] },
            costume_gears = costumes.ToDictionary(c => c.Costume.ToString(), c => c.Gears),
            active_deck = 1
        }));

    private async Task<(string Ticket, string EntryId)> EnterAsync(Player player, int ruleId)
    {
        var entry = await PostAsync(player, "/battle/entry", new { battleRuleId = ruleId });
        return (entry.GetProperty("battleEntryTicketId").GetString()!, entry.GetProperty("battleEntryId").GetString()!);
    }

    // Streams every ticket into one room and returns the final battlePlayerList the clients are sent.
    private async Task<List<JsonElement>> MatchAsync(params string[] tickets)
    {
        var matchmaking = Matchmaking;
        matchmaking.MatchWindow = TimeSpan.FromSeconds(1);
        matchmaking.JoinIncrementBaseSeconds = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var writers = tickets.Select(_ => new Writer()).ToArray();
        var streams = tickets.Select((ticket, i) =>
            matchmaking.StreamAssignmentsAsync(ticket, writers[i], cancellation.Token)).ToArray();
        var finals = await Task.WhenAll(writers.Select(writer => writer.Final.WaitAsync(cancellation.Token)));
        await cancellation.CancelAsync();
        try { await Task.WhenAll(streams); }
        catch (OperationCanceledException) { }

        using var battle = JsonDocument.Parse(finals[0].Properties.Fields["battle"].StructValue.ToString());
        return battle.RootElement.GetProperty("battlePlayerList").EnumerateArray().Select(p => p.Clone()).ToList();
    }

    private static int[] Gears(JsonElement player) =>
        [player.GetProperty("gearId1").GetInt32(), player.GetProperty("gearId2").GetInt32(), player.GetProperty("gearId3").GetInt32()];

    private static int[] GearsOf(List<JsonElement> roster, Player player) =>
        Gears(Assert.Single(roster, p => p.GetProperty("userId").GetString() == player.UserId));

    private async Task<Player> SignInAsync()
    {
        var uuid = Guid.NewGuid().ToString("N");
        var client = _factory.CreateClient();
        var key = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
        var payload = JsonSerializer.Serialize(new { hash = Encoding.ASCII.GetString(key), uuid });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/index")
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(payload), Encoding.ASCII.GetBytes(CommonCode), new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Add("x-app-access-token", response.Headers.GetValues("x-app-access-token").Single());
        var account = OtomoTestEnvironment.Server.AccountFor(OtomoDeviceId.FromDeviceUuid(uuid));
        return new Player(client, key, response.Headers.GetValues("x-app-user-id").Single(), account!);
    }

    private static async Task<JsonElement> PostAsync(Player player, string path, object? body)
    {
        var json = body is null ? "{}" : JsonSerializer.Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(json), player.Key, new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await player.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues("x-app-status-code").Single());
        using var document = JsonDocument.Parse(D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), player.Key));
        return document.RootElement.Clone();
    }

    private sealed record Player(HttpClient Client, byte[] Key, string UserId, string Account);

    private sealed class Writer : IServerStreamWriter<GetAssignmentsResponse>
    {
        private readonly TaskCompletionSource<Assignment> _final = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WriteOptions? WriteOptions { get; set; }
        public Task<Assignment> Final => _final.Task;

        public Task WriteAsync(GetAssignmentsResponse message)
        {
            if (!string.IsNullOrWhiteSpace(message.Assignment.Connection)) _final.TrySetResult(message.Assignment);
            return Task.CompletedTask;
        }
    }
}
