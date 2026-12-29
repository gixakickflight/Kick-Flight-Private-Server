using KickFlight.BootstrapApi.Otomo;

namespace KickFlight.BootstrapApi;

// A player from before otomo, on their first sign-in after the move.
//
// ResolveGamePlayer gives their row to the otomo account their device signs in with, so they keep their player id and
// name. Nothing else moves: discs, coins, ranks, friends and badges start fresh on otomo. Such a player already has a
// name, which skips the tutorial, and the tutorial is where a new account gets everything it plays with. So this pays
// them the same starter and tutorial rewards, and gives session their name, which is what other players see.
//
// A row from before the move is one with a name and no tutorial progress: this server stores 207 with every name.
public sealed partial class DemoSessionApi
{
    private static readonly string[] ReturningPlayerClasses = [.. StarterClasses, TutorialDiscClass, TutorialKickerClass];

    private async Task WelcomeReturningPlayerAsync(KfIdentityTicket ticket, SessionState state, string path,
        CancellationToken cancellationToken)
    {
        if (!state.HasName || state.TutorialProgress != 0) return;
        var keepsName = true;
        try
        {
            // The keys are the ones the starter and the tutorial use, so nothing here can be paid twice.
            foreach (var rewardClass in ReturningPlayerClasses)
            {
                if (await GrantClassAsync(ticket, rewardClass, $"{rewardClass}:{ticket.OtomoPlayerId}", "returning player",
                        path, cancellationToken) is null) return;
            }
            await _social.RenameAsync(await PlayerTokenAsync(ticket, cancellationToken), state.UserName, cancellationToken);
        }
        catch (OtomoSocialException exception) when (exception.Failure == OtomoSocialFailure.Refused)
        {
            // Somebody already has the name, or today's rules refuse it. They get the name window, and only that.
            _logger.LogInformation("Returning player {UserId} has to choose a new name: {Status} {Code}", state.UserId,
                exception.StatusCode, exception.Code);
            keepsName = false;
        }
        catch (Exception exception) when (exception is OtomoEconomyException or OtomoSocialException or OtomoIdentityException)
        {
            _logger.LogWarning("Returning player {UserId} was not set up and is tried again on the next startup: {Error}",
                state.UserId, exception.Message);
            return;
        }

        lock (state)
        {
            // The kicker they had selected is not theirs any more; everyone owns the first one.
            state.KickerId = 1;
            state.KickerCostumeId = new SessionState().KickerCostumeId;
            state.StarterDiscForcePaid = true;
            state.TutorialProgress = keepsName ? TutorialStatusComplete : TutorialStatusInputName;
            if (!keepsName) state.UserName = "";
            SaveUserState(state);
        }
        if (keepsName) await RecordBadgeRegistrationAsync(ticket, cancellationToken);
        _logger.LogInformation("Returning player {UserId} is set up on otomo", state.UserId);
    }
}
