using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AssettoCorsaTelemetry.Benchmarks;

public sealed record RabbitMqStats(
    long Published,
    long Delivered,
    double AvgDeliverRate,      // delivered / seconds, over the window where delivery was active
    double AvgReportedRate,     // average of the broker's own per-sample rate
    double PeakReportedRate,
    TimeSpan DeliveryWindow);

public sealed class RabbitMqStatsSampler : IAsyncDisposable
{
    private sealed record Sample(DateTime Time, long Published, long Delivered, double DeliverRate);

    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Sample> _samples = [];
    private Task? _loop;

    public RabbitMqStatsSampler(string host, int managementPort, string user, string password)
    {
        _http = new HttpClient { BaseAddress = new Uri($"http://{host}:{managementPort}") };
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    public void Start() => _loop = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var stream = await _http.GetStreamAsync("/api/overview", _cts.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: _cts.Token);

                long published = 0, delivered = 0;
                double rate = 0;

                if (doc.RootElement.TryGetProperty("message_stats", out var stats))
                {
                    if (stats.TryGetProperty("publish", out var p)) published = p.GetInt64();
                    if (stats.TryGetProperty("deliver_get", out var d)) delivered = d.GetInt64();
                    if (stats.TryGetProperty("deliver_get_details", out var dd) &&
                        dd.TryGetProperty("rate", out var r)) rate = r.GetDouble();
                }

                _samples.Add(new Sample(DateTime.UtcNow, published, delivered, rate));
            }
            catch (OperationCanceledException) { break; }
            catch { /* broker busy or not ready yet, try again next tick */ }

            try { await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<RabbitMqStats> StopAsync()
    {
        _cts.Cancel();
        if (_loop != null) await _loop;

        if (_samples.Count == 0)
            return new RabbitMqStats(0, 0, 0, 0, 0, TimeSpan.Zero);

        var last = _samples[^1];

        // Window in which deliveries actually happened: first sample where the counter moved,
        // up to the last sample where it moved.
        var firstActive = _samples.FirstOrDefault(s => s.Delivered > 0);
        var lastActive = _samples.LastOrDefault(s => s.Delivered == last.Delivered && s.Delivered > 0);
        // earliest sample that already has the final count
        lastActive = _samples.First(s => s.Delivered == last.Delivered);

        double seconds = firstActive == null ? 0 : (lastActive!.Time - firstActive.Time).TotalSeconds;
        double avgRate = seconds > 0 ? (last.Delivered - firstActive!.Delivered) / seconds : 0;

        var active = _samples.Where(s => s.DeliverRate > 0).ToList();
        double avgReported = active.Count > 0 ? active.Average(s => s.DeliverRate) : 0;
        double peak = active.Count > 0 ? active.Max(s => s.DeliverRate) : 0;

        return new RabbitMqStats(last.Published, last.Delivered, avgRate, avgReported, peak,
            TimeSpan.FromSeconds(seconds));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop != null) await _loop;
        _http.Dispose();
        _cts.Dispose();
    }
}