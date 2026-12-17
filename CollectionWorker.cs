using System.Threading.Channels;

namespace Praktika4;

public sealed class CollectionWorker(PriceDatabase database, PriceReader reader, ILogger<CollectionWorker> log)
    : BackgroundService
{
    private readonly Channel<string> requests = Channel.CreateBounded<string>(1);
    private int busy;

    public bool IsBusy => Volatile.Read(ref busy) != 0;

    public bool RequestManual()
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return false;
        if (requests.Writer.TryWrite("manual"))
            return true;
        Volatile.Write(ref busy, 0);
        return false;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ConsumeAsync(stoppingToken), ScheduleAsync(stoppingToken));

    private async Task ConsumeAsync(CancellationToken token)
    {
        await foreach (var trigger in requests.Reader.ReadAllAsync(token))
            await CollectAsync(trigger, token);
    }

    private async Task ScheduleAsync(CancellationToken token)
    {
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await tick.WaitForNextTickAsync(token))
        {
            try
            {
                var schedule = database.GetSchedule();
                if (schedule.Enabled && schedule.Next <= DateTimeOffset.UtcNow &&
                    Interlocked.CompareExchange(ref busy, 1, 0) == 0)
                    await CollectAsync("schedule", token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                log.LogError(ex, "Не удалось прочитать расписание сбора цен");
            }
        }
    }

    private async Task CollectAsync(string trigger, CancellationToken token)
    {
        long run = 0;
        try
        {
            run = database.StartRun(trigger, DateTimeOffset.UtcNow);
            if (run == 0)
                return;
            foreach (var source in database.GetSources())
            {
                token.ThrowIfCancellationRequested();
                long? price = null;
                string? error = null;
                try
                {
                    price = await reader.ReadAsync(source, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                                           ex is HttpRequestException or InvalidDataException or IOException or OperationCanceledException)
                {
                    error = ex switch
                    {
                        HttpRequestException { StatusCode: { } status } => $"Магазин ответил HTTP {(int)status}.",
                        HttpRequestException => "Не удалось подключиться к магазину.",
                        OperationCanceledException => "Магазин не ответил вовремя.",
                        InvalidDataException => ex.Message,
                        _ => "Не удалось прочитать ответ магазина."
                    };
                }

                database.Record(run, source.Id, price, error, DateTimeOffset.UtcNow);
                if (error is null)
                    log.LogInformation("Сбор {Run}, источник {Source}, цена {Kopecks} коп.", run, source.Id, price);
                else
                    log.LogWarning("Сбор {Run}, источник {Source}: {Error}", run, source.Id, error);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            log.LogError(ex, "Сбой выполнения сбора {Run}", run);
        }
        finally
        {
            try
            {
                if (run != 0)
                    database.FinishRun(run, DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Не удалось завершить сбор {Run}", run);
            }
            finally
            {
                Volatile.Write(ref busy, 0);
            }
        }
    }
}
