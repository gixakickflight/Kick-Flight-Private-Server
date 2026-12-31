using KickFlight.BootstrapApi.Otomo;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

public sealed class EconomyRedeliveryTests
{
    private static EconomyRedelivery Create() => new(NullLogger<EconomyRedelivery>.Instance);

    private static OtomoEconomyException Failure(OtomoEconomyFailure failure, int status) => new(failure, "test", status);

    [Fact]
    public async Task A_refused_report_is_dropped_and_one_bad_report_does_not_hold_the_others()
    {
        var redelivery = Create();
        var sent = 0;
        redelivery.Add("refused", _ => throw Failure(OtomoEconomyFailure.Refused, 422));
        redelivery.Add("broken", _ => throw Failure(OtomoEconomyFailure.Unavailable, 500));
        for (var i = 0; i < 10; i++) redelivery.Add($"good-{i}", _ => { sent++; return Task.CompletedTask; });

        await redelivery.DeliverAsync(CancellationToken.None);

        Assert.Equal(10, sent);
        Assert.Equal(1, redelivery.Waiting); // only the 500, which may still recover
    }

    [Fact]
    public async Task While_economy_does_not_answer_a_pass_stops_at_the_first_report_and_keeps_all()
    {
        var redelivery = Create();
        var tries = 0;
        for (var i = 0; i < 10; i++)
            redelivery.Add($"r-{i}", _ => { tries++; throw Failure(OtomoEconomyFailure.Unavailable, 0); });

        await redelivery.DeliverAsync(CancellationToken.None);

        Assert.Equal(1, tries);
        Assert.Equal(10, redelivery.Waiting);
    }

    [Fact]
    public void The_same_report_waits_once()
    {
        var redelivery = Create();
        redelivery.Add("same", _ => Task.CompletedTask);
        redelivery.Add("same", _ => Task.CompletedTask);
        Assert.Equal(1, redelivery.Waiting);
    }
}
