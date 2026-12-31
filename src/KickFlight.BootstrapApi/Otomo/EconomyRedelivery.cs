using System.Collections.Concurrent;

namespace KickFlight.BootstrapApi.Otomo;

// Battle reports economy could not take (its counters, its fact, its reward class), sent again until economy answers.
//
// /battle/result is never refused over a reward, so the client is told the battle is over even when economy is down, and
// a client that got a 200 does not send the result again. Every report carries its own once-only key, so sending one
// again, or beside a client's retry, pays once.
//
// Held in memory: what still waits when this process stops is lost, and the log says how many. A report economy refused
// is not held, because the same request would be refused again.
public sealed class EconomyRedelivery : BackgroundService
{
    internal const int Capacity = 20_000;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, Func<CancellationToken, Task>> _waiting = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _pass = new(1, 1);
    private readonly ILogger<EconomyRedelivery> _logger;

    public EconomyRedelivery(ILogger<EconomyRedelivery> logger) => _logger = logger;

    internal int Waiting => _waiting.Count;

    internal static bool IsOutage(Exception exception) =>
        exception is HttpRequestException or OtomoEconomyException { Failure: OtomoEconomyFailure.Unavailable };

    // `key` names the player and the report's own once-only key.
    public void Add(string key, Func<CancellationToken, Task> send)
    {
        if (_waiting.Count >= Capacity && !_waiting.ContainsKey(key))
        {
            _logger.LogError("Economy report {Key} is lost: {Count} reports already wait for economy", key, _waiting.Count);
            return;
        }
        _waiting[key] = send;
    }

    internal async Task DeliverAsync(CancellationToken cancellationToken)
    {
        if (_waiting.IsEmpty) return;
        await _pass.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var delivered = 0;
            foreach (var (key, send) in _waiting)
            {
                try
                {
                    await send(cancellationToken).ConfigureAwait(false);
                    _waiting.TryRemove(key, out _);
                    delivered++;
                }
                catch (Exception exception) when (IsOutage(exception))
                {
                    // No answer at all: economy is still down, and the rest would only wait for the same timeout. A 5xx
                    // may be about this one report, so the others still get their turn.
                    if (exception is not OtomoEconomyException { StatusCode: > 0 }) break;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _waiting.TryRemove(key, out _);
                    _logger.LogError(exception, "Economy report {Key} was refused when sent again and is dropped", key);
                }
            }
            if (delivered > 0)
                _logger.LogInformation("Economy took {Delivered} waiting reports; {Waiting} still wait", delivered, _waiting.Count);
        }
        finally
        {
            _pass.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await DeliverAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        if (!_waiting.IsEmpty)
            _logger.LogError("Stopping with {Count} economy reports never delivered: {Keys}", _waiting.Count,
                string.Join(", ", _waiting.Keys.Take(50)));
    }
}
