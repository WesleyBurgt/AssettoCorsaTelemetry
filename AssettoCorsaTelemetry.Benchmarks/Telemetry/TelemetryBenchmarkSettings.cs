using System.Globalization;

namespace AssettoCorsaTelemetry.Benchmarks.Telemetry;

public class TelemetryBenchmarkSettings
{
    public int MessagesPerSecond { get; } = EnvInt("BENCH_MESSAGES_PER_SECOND", 10000);
    public int SessionCount { get; } = EnvInt("BENCH_SESSION_COUNT", 10);
    public TimeSpan Duration { get; } = TimeSpan.FromSeconds(EnvInt("BENCH_DURATION_SECONDS", 30));
    public TimeSpan WarmUp { get; } = TimeSpan.FromSeconds(EnvInt("BENCH_WARM_UP_SECONDS", 10));
    public TimeSpan Interval { get; } = TimeSpan.FromSeconds(EnvInt("BENCH_INTERVAL_SECONDS", 1));

    public double MinDeliverRate { get; } = EnvDouble("BENCH_MIN_DELIVER_RATE", 333);
    public double MaxLossPct { get; } = EnvDouble("BENCH_MAX_LOSS_PCT", 0.1);
    public string OutputPath { get; } = EnvString("BENCH_OUTPUT", "benchmark-results.json");

    public static int EnvInt(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var v) 
            ? v 
            : fallback;

    public static double EnvDouble(string name, double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var v)
            ? v
            : fallback;

    public static string EnvString(string name, string fallback) =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))
            ? fallback
            : Environment.GetEnvironmentVariable(name)!;
}