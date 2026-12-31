using System.Threading.Channels;
using KickFlight.BootstrapApi.ChatTranslation;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// One worker, so one Gemini request at a time. The queue holds (post, source hash) pairs only: what is left to do
/// is the "pending" state in the store, which is also what a restart resumes from.
/// </summary>
public sealed class BalanceTranslationQueue : BackgroundService, IBalanceTranslationQueue
{
    private readonly Func<BalanceUpdatesService> _service;
    private readonly BalancePostTranslator? _translator;
    private readonly BalanceTranslationOptions _options;
    private readonly ILogger _logger;
    private readonly Channel<(string PostId, string Hash)> _jobs;
    private readonly HashSet<(string PostId, string Hash)> _queued = [];
    private int _outstanding;

    /// <param name="service">Lazy, because the service itself holds this queue.</param>
    /// <param name="client">Null when no API key is configured.</param>
    public BalanceTranslationQueue(
        Func<BalanceUpdatesService> service, ITextGenerationClient? client, BalanceTranslationOptions options, ILogger logger)
    {
        _service = service;
        _translator = client is null ? null : new BalancePostTranslator(client, options);
        _options = options;
        _logger = logger;
        _jobs = Channel.CreateBounded<(string, string)>(options.MaxQueue);
    }

    /// <summary>Jobs queued or being worked on.</summary>
    public int Outstanding => Volatile.Read(ref _outstanding);

    public void Enqueue(string postId, int revision, bool retryFailed = true)
    {
        foreach (var hash in _service().MarkTranslationsPending(postId, retryFailed)) Schedule(postId, hash);
    }

    /// <summary>Queues the translations already marked pending for this source text.</summary>
    public void Schedule(string postId, string hash)
    {
        if (_translator is null)
        {
            Fail(postId, hash, "missing_key");
            return;
        }

        lock (_queued)
        {
            if (!_queued.Add((postId, hash))) return;
            Interlocked.Increment(ref _outstanding);
            if (_jobs.Writer.TryWrite((postId, hash))) return;
            _queued.Remove((postId, hash));
            Interlocked.Decrement(ref _outstanding);
        }

        Fail(postId, hash, "queue_full");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            foreach (var (postId, hash) in _service().PendingTranslationJobs()) Schedule(postId, hash);
        }
        catch (Exception ex)
        {
            _logger.LogError("Could not resume balance translations ({Error})", ex.GetType().Name);
        }

        try
        {
            await foreach (var job in _jobs.Reader.ReadAllAsync(stoppingToken))
            {
                // Removed before the work, so that a request made meanwhile is queued again.
                lock (_queued) _queued.Remove(job);
                try
                {
                    await RunAsync(job.PostId, job.Hash, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError("Balance translation of {PostId} stopped ({Error})", job.PostId, ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Decrement(ref _outstanding);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // What was not finished stays pending.
        }
    }

    private async Task RunAsync(string postId, string hash, CancellationToken stoppingToken)
    {
        foreach (var language in _service().PendingTranslationLanguages(postId, hash))
        {
            // Read again each time: the text may have changed while the previous language was translated.
            if (_service().PendingTranslationSource(postId, hash, language) is not { } source) continue;

            BalanceTranslationResult result;
            try
            {
                result = _service().TryCountTranslation(postId, _options.MaxPerPost, _options.MaxPerDay) is { } cap
                    ? new BalanceTranslationResult(null, null, cap)
                    : await _translator!.TranslateAsync(source.Language, language, source.Title, source.Body, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError("Balance translation failed ({Error})", ex.GetType().Name);
                result = new BalanceTranslationResult(null, null, "translation_error");
            }

            if (result.Error is not null)
            {
                _logger.LogWarning("Balance post {PostId} was not translated to {Language}: {Code}", postId, language, result.Error);
            }

            _service().CompleteTranslation(postId, hash, language, result);
        }
    }

    private void Fail(string postId, string hash, string code)
    {
        foreach (var language in _service().PendingTranslationLanguages(postId, hash))
        {
            _service().CompleteTranslation(postId, hash, language, new BalanceTranslationResult(null, null, code));
        }
    }
}
