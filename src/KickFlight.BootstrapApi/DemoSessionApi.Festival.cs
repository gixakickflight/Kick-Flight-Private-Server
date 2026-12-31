using System.Text;
using System.Text.Json;
using KickFlight.BootstrapApi.Otomo;

namespace KickFlight.BootstrapApi;

// The festival (FestivalEvent): off unless Harness:EnableFestival is set and festival_settings.json is a usable event.
//
// The client runs the event from four things: the festival battle rule's dates, a flag on /home/index that opens the
// team choice, the player's festivalPoint on every result, and a result block on /home/index once counting is over.
// Which team a player chose and what they earned is game state, so it is in their saved document; the team totals are
// the sum over those documents. Rank points are not touched: the festival rule is neither ranked nor regular.
public sealed partial class DemoSessionApi
{
    private const int MaxRememberedFestivalBattles = 20;
    private const int MaxFestivalFollowRows = 100;

    private FestivalEvent? _festival;

    private FestivalPhase FestivalPhaseNow() => _festival?.PhaseAt(_timeProvider.GetUtcNow()) ?? FestivalPhase.Over;

    // Called from the constructor, after the tables are loaded.
    private void EnableFestival()
    {
        try
        {
            var festival = FestivalEvent.Load(_contentRoot, _mastersOverrides.Directory);
            if (festival.Missions.Any(mission => EconomyMissions.Badges.Any(badge => badge.HonorId == mission.MissionId)))
                throw new InvalidDataException("a festival mission id is also a badge's");
            WithFestival(_encryptedMasters, festival);
            _festival = festival;
            _battleRuleTypeById[FestivalEvent.RuleId] = FestivalEvent.BattleRuleType;
            _battleMatchTypeById[FestivalEvent.RuleId] = FestivalEvent.MatchType;
            _matchmaking.SetRuleFields(FestivalEvent.RuleId, festival.Fields);
            _logger.LogInformation("Festival {EventId} enabled: {Start:O} to {End:O}, results {ResultAt:O} to {ResultUntil:O}",
                festival.EventId, festival.Start, festival.End, festival.ResultAt, festival.ResultUntil);
        }
        catch (Exception error)
        {
            _logger.LogError("The festival is enabled but stays OFF: {Error}", error.Message);
        }
    }

    // The served tables with the festival's rows. Throws when they cannot carry it.
    private static Dictionary<string, byte[]> WithFestival(IReadOnlyDictionary<string, byte[]> masters, FestivalEvent festival)
    {
        var key = Encoding.ASCII.GetBytes(CommonCode);
        var tables = festival.ReadTables.Where(masters.ContainsKey).ToDictionary(name => name,
            name => Encoding.UTF8.GetString(D2CCodec.Decode(masters[name], key)), StringComparer.Ordinal);
        festival.ApplyTo(tables);
        var served = new Dictionary<string, byte[]>(masters, StringComparer.Ordinal);
        foreach (var (name, json) in tables) served[name] = EncryptMaster(json);
        return served;
    }

    // Listed and claimable from the opening until the results close; only festival battles move them.
    private IReadOnlyList<EconomyMissions.Mission> FestivalMissions() =>
        _festival is { } festival && FestivalPhaseNow() is not (FestivalPhase.Before or FestivalPhase.Over)
            ? festival.Missions : [];

    // The match's drawn multiplier, from the server's own record of which match the entry is in.
    private FestivalMultiplier? FestivalMultiplierOfEntry(string battleEntryId) =>
        _festival?.Draw(_matchmaking.GetBadgeBattleContext(battleEntryId)?.BattleId);

    // Whether this entry's battle was accepted as a festival battle (it earned points, possibly none).
    private bool IsCreditedFestivalBattle(SessionState state, string battleEntryId)
    {
        lock (state) return FestivalEntryOf(state)?.Battles.ContainsKey(battleEntryId) == true;
    }

    private FestivalEntry? FestivalEntryOf(SessionState state) =>
        _festival is { } festival && state.Festival is { TeamId: > 0 } entry && entry.EventId == festival.EventId ? entry : null;

    private object UserFestivalTeam(SessionState state)
    {
        var entry = FestivalEntryOf(state);
        return new { battleRuleId = FestivalEvent.RuleId, festivalTeamId = entry?.TeamId ?? 0, festivalPoint = entry?.Points ?? 0 };
    }

    // The client opens the choice whenever the flag is set, without looking at the rank, and draws the match locked below S.
    private bool FestivalTeamChoiceOpen(SessionState state, IReadOnlyList<BattleRankLine> ranks) =>
        FestivalPhaseNow() == FestivalPhase.Open && FestivalEntryOf(state) is null && IsFestivalRank(ranks);

    // The festival rule's own ladder (Scramble), which is the one the client's lock reads.
    private static bool IsFestivalRank(IReadOnlyList<BattleRankLine> ranks) =>
        ranks.Any(line => line.Key == (ProgressionKey)FestivalEvent.BattleRuleType && line.Rank >= FestivalEvent.MinimumRank);

    private const string FestivalRankMessage = "Festival matches open at rank S in Scramble.";
    private const string FestivalClosedMessage = "You need a team in an open festival to play.";

    // The client's own error window, with this text. A bare status 1 has no error object for it to show.
    private IResult FestivalRefused(HttpContext context, string message, int httpStatus = StatusCodes.Status200OK) =>
        InsufficientFundsRefused(context, "Festival match", message, httpStatus);

    // Null for every other rule. The festival's admits a rank S player who has a team, and only while it is open.
    private async Task<IResult?> FestivalRefusalAsync(HttpContext context, KfIdentityTicket ticket, SessionState state,
        int battleRuleId, string path)
    {
        if (battleRuleId != FestivalEvent.RuleId || _festival is null) return null;
        IReadOnlyList<BattleRankLine> ranks;
        try
        {
            ranks = await ReadOwnBattleRanksAsync(ticket, context.RequestAborted);
        }
        catch (Exception exception) when (exception is OtomoRankException or OtomoIdentityException)
        {
            return SocialUnavailable(context, path, exception);
        }

        var ranked = IsFestivalRank(ranks);
        if (ranked && FestivalPhaseNow() == FestivalPhase.Open && FestivalEntryOf(state) is not null) return null;
        _logger.LogInformation("Rejected festival entry for {UserId}: phase {Phase}, team {TeamId}, rank S {Ranked}",
            state.UserId, FestivalPhaseNow(), FestivalEntryOf(state)?.TeamId ?? 0, ranked);
        // /battle/entry's failure handler (CallbackNetworkServerCommonFailed, 0x13E7050) reads the error body only of
        // an HTTP error: on a 200 it shows "Communication Error" instead. 400 and not 401, which returns to the title.
        return FestivalRefused(context, ranked ? FestivalClosedMessage : FestivalRankMessage,
            path == "/battle/entry" ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK);
    }

    private async Task<IResult?> TryHandleFestivalAsync(string path, HttpContext context, KfIdentityTicket ticket,
        SessionState state, byte[] key)
    {
        if (_festival is not { } festival) return null;
        switch (path)
        {
            case "/festival/select":
                return await HandleFestivalSelectAsync(festival, context, ticket, state, key);
            case "/festival/result":
                return OkJson(context, key, JsonSerializer.Serialize(new
                {
                    battleRuleId = FestivalEvent.RuleId,
                    userFestivalTeam = UserFestivalTeam(state),
                    festivalTeamResultList = FestivalTeamResults(festival),
                    festivalRewardList = Array.Empty<object>()
                }));
            case "/festival/follow":
                return OkJson(context, key, await FestivalFollowJsonAsync(ticket, state, path, context.RequestAborted));
            case "/battleSummary/festival":
                var ended = FestivalPhaseNow() is FestivalPhase.Results or FestivalPhase.Over && FestivalEntryOf(state) is not null;
                return OkJson(context, key, JsonSerializer.Serialize(new
                {
                    festivalMatchResultList = ended
                        ? new object[]
                        {
                            new
                            {
                                battleRuleId = FestivalEvent.RuleId,
                                userFestivalTeam = UserFestivalTeam(state),
                                festivalTeamResultList = FestivalTeamResults(festival)
                            }
                        }
                        : []
                }));
            default:
                return null;
        }
    }

    private async Task<IResult> HandleFestivalSelectAsync(FestivalEvent festival, HttpContext context,
        KfIdentityTicket ticket, SessionState state, byte[] key)
    {
        int teamId;
        try
        {
            using var document = JsonDocument.Parse(D2CCodec.Decode(await ReadBodyAsync(context.Request), key));
            teamId = document.RootElement.GetProperty("festivalTeamId").GetInt32();
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or JsonException
                                              or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            _logger.LogWarning("Could not decode a festival choice of {UserId}: {Error}", state.UserId, exception.Message);
            return StatusError(context, key);
        }

        IReadOnlyList<BattleRankLine> ranks;
        try
        {
            ranks = await ReadOwnBattleRanksAsync(ticket, context.RequestAborted);
        }
        catch (Exception exception) when (exception is OtomoRankException or OtomoIdentityException)
        {
            return SocialUnavailable(context, "/festival/select", exception);
        }

        lock (state)
        {
            // A repeated request is answered with the team already chosen: the choice is made once.
            if (FestivalEntryOf(state) is null)
            {
                if (!FestivalTeamChoiceOpen(state, ranks) || festival.Teams.All(team => team.Id != teamId))
                {
                    _logger.LogInformation("Rejected festival team {TeamId} for {UserId}: phase {Phase}", teamId,
                        state.UserId, FestivalPhaseNow());
                    return FestivalRefused(context, IsFestivalRank(ranks) ? FestivalClosedMessage : FestivalRankMessage);
                }
                state.Festival = new FestivalEntry { EventId = festival.EventId, TeamId = teamId };
                SaveUserState(state);
                _logger.LogInformation("{UserId} joined festival {EventId} team {TeamId}", state.UserId, festival.EventId, teamId);
            }
        }
        return OkJson(context, key, JsonSerializer.Serialize(new { userFestivalTeam = UserFestivalTeam(state) }));
    }

    // What this battle earned its player's team. Counted once per entry, and only for a report the server accepted: an
    // unusable or flagged one earns nothing. A match that was running when the event closed still counts until the
    // results are out, because the totals must not move after that.
    private int CreditFestivalBattle(SessionState state, string battleEntryId, int? battleRuleId, BadgeBattleStatReport? report)
    {
        if (_festival is not { } festival || battleRuleId != FestivalEvent.RuleId) return 0;
        lock (state)
        {
            if (FestivalEntryOf(state) is not { } entry) return 0;
            if (entry.Battles.TryGetValue(battleEntryId, out var earned)) return earned;
            if (FestivalPhaseNow() is not (FestivalPhase.Open or FestivalPhase.Counting)) return 0;
            if (report is not { CreditStats: true, CallerFlagged: false }) return 0;
            // The lottery's bonus is a win's: the client announces it as the multiplier "if you win". The client adds this
            // number to its total as is, so it has to be the multiplied one.
            var multiplier = FestivalMultiplierOfEntry(battleEntryId)?.Coefficient ?? 1;
            earned = report.Outcome switch
            {
                BadgeBattleOutcome.Win => festival.WinPoints * multiplier,
                BadgeBattleOutcome.Loss or BadgeBattleOutcome.Tie => festival.LossPoints,
                _ => 0
            };
            while (entry.Battles.Count >= MaxRememberedFestivalBattles) entry.Battles.Remove(entry.Battles.Keys.First());
            entry.Battles[battleEntryId] = earned;
            entry.Points += earned;
            SaveUserState(state);
            _logger.LogInformation("Festival {EventId}: {UserId} earned {Points} for team {TeamId} (total {Total})",
                festival.EventId, state.UserId, earned, entry.TeamId, entry.Points);
            return earned;
        }
    }

    // Both teams in the event's order, which is the windows' left and right. The rates are percentages, 0 to 100.
    private object[] FestivalTeamResults(FestivalEvent festival)
    {
        var totals = _playerStore.FestivalTotals(festival.EventId).ToDictionary(total => total.TeamId);
        FestivalTeamTotal Of(FestivalTeam team) => totals.GetValueOrDefault(team.Id) ?? new FestivalTeamTotal(team.Id, 0, 0);
        var (left, right) = (Of(festival.Teams[0]), Of(festival.Teams[1]));
        object Row(FestivalTeamTotal own, FestivalTeamTotal other) => new
        {
            festivalTeamId = own.TeamId,
            festivalPoint = (int)Math.Min(own.Points, int.MaxValue),
            festivalPointRate = Share(own.Points, other.Points),
            userCountRate = Share(own.Players, other.Players),
            // FestivalResultType: 1 win, 2 lose, 3 draw.
            festivalResultType = own.Points == other.Points ? 3 : own.Points > other.Points ? 1 : 2
        };
        return [Row(left, right), Row(right, left)];
    }

    private static double Share(long own, long other) => own + other == 0 ? 50 : 100d * own / (own + other);

    // The dates behind the client's "counting" state. Null outside the event, as without a festival.
    private object? AppFestivalMatchResult() =>
        _festival is { } festival && FestivalPhaseNow() is not (FestivalPhase.Before or FestivalPhase.Over)
            ? new
            {
                battleRuleId = FestivalEvent.RuleId,
                resultDatetime = FestivalEvent.Wire(festival.ResultAt),
                rewardReceiptStartDatetime = FestivalEvent.Wire(festival.ResultAt),
                rewardReceiptEndDatetime = FestivalEvent.Wire(festival.ResultUntil)
            }
            : null;

    // The results window, once per player: the client has no request that says it was seen, so it is spent when sent.
    private object? TakeFestivalResultNotification(SessionState state)
    {
        if (_festival is not { } festival || FestivalPhaseNow() != FestivalPhase.Results) return null;
        lock (state)
        {
            if (FestivalEntryOf(state) is not { ResultShown: false } entry) return null;
            var notification = new
            {
                battleRuleId = FestivalEvent.RuleId,
                userFestivalTeam = UserFestivalTeam(state),
                festivalTeamResultList = FestivalTeamResults(festival),
                festivalRewardList = Array.Empty<object>()
            };
            entry.ResultShown = true;
            SaveUserState(state);
            return notification;
        }
    }

    // The prize: one capsule of the event's featured discs, larger for the winning team, for everyone who finished a match.
    // It is decided once the totals can no longer move, and then becomes a capsule on the first visit to Home that has a
    // free slot. The pool the discs come from is the tenant's (capsule.festival); the adapter only names the class.
    //
    // The client has no place for it in the results window (FestivalMatchResultNotificationInfo keeps festivalRewardList
    // and no screen reads it), so the window's text says so and Home shows the capsule.
    private static readonly TimeSpan FestivalCapsuleWait = TimeSpan.FromMinutes(15);

    private void DecideFestivalPrize(SessionState state)
    {
        if (_festival is not { } festival || FestivalPhaseNow() is not (FestivalPhase.Results or FestivalPhase.Over)) return;
        if (FestivalEntryOf(state) is not { PrizeDecided: false } known) return;
        var points = _playerStore.FestivalTotals(festival.EventId).ToDictionary(total => total.TeamId, total => total.Points);
        var own = points.GetValueOrDefault(known.TeamId);
        var won = festival.Teams.All(team => team.Id == known.TeamId || points.GetValueOrDefault(team.Id) < own);
        lock (state)
        {
            if (FestivalEntryOf(state) is not { PrizeDecided: false } entry) return;
            entry.PrizeDecided = true;
            if (entry.Battles.Count > 0)
                state.FestivalPrizes.Add(new FestivalPrize(festival.EventId, won ? festival.WinnerDiscs : festival.OtherDiscs));
            SaveUserState(state);
        }
    }

    // Never fails the home: what cannot be handed out now stays owed. The entitlement's key names the event, so a repeated
    // or concurrent visit makes one capsule.
    private async Task DeliverFestivalPrizesAsync(KfIdentityTicket ticket, SessionState state, CancellationToken cancellationToken)
    {
        DecideFestivalPrize(state);
        if (state.FestivalPrizes.Count == 0 || !_economy.ProgressEnabled) return;
        FestivalPrize[] owed;
        lock (state) owed = state.FestivalPrizes.ToArray();
        foreach (var prize in owed)
        {
            try
            {
                await _economy.CreateEntitlementAsync(new EconomyEntitlementRequest(ticket.OtomoPlayerId, CapsuleKind,
                    $"{CapsuleRulePrefix}festival.{prize.Discs}", "festival", DateTimeOffset.UtcNow + FestivalCapsuleWait, null,
                    ProgressKeyPart($"festival:{prize.EventId}")), cancellationToken);
            }
            catch (OtomoEconomyException exception) when (exception.Code == "entitlement_cap")
            {
                _logger.LogInformation("The {EventId} capsule of {UserId} waits for a free slot", prize.EventId, state.UserId);
                return;
            }
            catch (Exception exception) when (exception is OtomoEconomyException or HttpRequestException)
            {
                _logger.LogError("The {EventId} capsule of {UserId} could not be handed out and stays owed: {Error}",
                    prize.EventId, state.UserId, exception.Message);
                return;
            }
            lock (state)
            {
                state.FestivalPrizes.Remove(prize);
                SaveUserState(state);
            }
            _logger.LogInformation("{UserId} received the {EventId} capsule ({Discs} disc(s))", state.UserId, prize.EventId, prize.Discs);
        }
    }

    // The event window's list: the players the caller follows (or is friends with) who chose a team, by points, and the
    // caller's own row with their place among them. A follow relation that cannot be read leaves the caller alone.
    private async Task<string> FestivalFollowJsonAsync(KfIdentityTicket ticket, SessionState state, string path,
        CancellationToken cancellationToken)
    {
        var marks = await ReadFollowMarksAsync(ticket, path, cancellationToken);
        var players = marks.Followed.Union(marks.Friends).Where(id => id != state.PlayerId).Take(MaxFestivalFollowRows)
            .Select(id => _statesByPlayer.TryGetValue(id, out var live) ? live : _playerStore.TryLoad(id))
            .OfType<SessionState>().Where(player => FestivalEntryOf(player) is not null)
            .OrderByDescending(player => FestivalEntryOf(player)!.Points).ThenBy(player => player.PlayerId).ToList();
        var honors = await HonorsOfAsync(ticket, state, players.Select(player => player.PlayerId).Append(state.PlayerId), cancellationToken);
        var ownPoints = FestivalEntryOf(state)?.Points ?? 0;

        object Row(SessionState player, int rank)
        {
            var entry = FestivalEntryOf(player);
            return new
            {
                userId = player.UserId,
                name = player.UserName,
                honorId = honors.GetValueOrDefault(player.PlayerId, BadgeCatalog.DefaultHonorId),
                kickerId = player.KickerId,
                kickerCostumeId = player.KickerCostumeId,
                languageCode = "en",
                followStatus = marks.StatusOf(state.PlayerId, player.PlayerId),
                rank,
                festivalTeamId = entry?.TeamId ?? 0,
                festivalPoint = entry?.Points ?? 0
            };
        }

        return JsonSerializer.Serialize(new
        {
            festivalPlayerList = players.Select((player, index) => Row(player, index + 1)),
            festivalPlayer = Row(state, 1 + players.Count(player => FestivalEntryOf(player)!.Points > ownPoints)),
            appFestivalMatchResult = AppFestivalMatchResult()
        });
    }
}
