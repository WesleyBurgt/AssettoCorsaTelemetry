using AssettoCorsaTelemetry.Benchmarks;
using AssettoCorsaTelemetry.Benchmarks.Telemetry;
using MassTransit;

await using var env = await BenchmarkEnvironment.StartAsync();

var busControl = Bus.Factory.CreateUsingRabbitMq(cfg =>
{
    cfg.Host(env.RabbitMqHost, env.RabbitMqPort, "/", host =>
    {
        host.Username(env.RabbitMqUser);
        host.Password(env.RabbitMqPassword);
    });
});

await using var sampler = new RabbitMqStatsSampler(
    env.RabbitMqHost, env.RabbitMqManagementPort, env.RabbitMqUser, env.RabbitMqPassword);
sampler.Start();

var telemetrySettings = new TelemetryBenchmarkSettings();
var telemetryBenchmark = new TelemetryBenchmark(busControl, telemetrySettings);
await telemetryBenchmark.RunAsync();

// wait for the processor to finish inserting BEFORE stopping the sampler,
// so the delivery tail is included
long inserted = await env.WaitForDrainAndCountAsync(TimeSpan.FromMinutes(2));
var mq = await sampler.StopAsync();

Console.WriteLine();
Console.WriteLine("================ Results ================");
Console.WriteLine($"Published to RabbitMQ      : {mq.Published:N0}");
Console.WriteLine($"Delivered to consumers     : {mq.Delivered:N0}");
Console.WriteLine($"Inserted in PhysicsData    : {inserted:N0}");
Console.WriteLine($"Not inserted               : {mq.Published - inserted:N0} " +
                  $"({(mq.Published > 0 ? (mq.Published - inserted) * 100.0 / mq.Published : 0):F2}%)");
Console.WriteLine($"Avg deliver rate           : {mq.AvgDeliverRate:N0} msg/s over {mq.DeliveryWindow.TotalSeconds:F0}s");
Console.WriteLine($"Avg of broker-reported rate: {mq.AvgReportedRate:N0} msg/s (peak {mq.PeakReportedRate:N0})");
Console.WriteLine("=========================================");

// post to CI/CD
double lossPct = mq.Published > 0 ? (mq.Published - inserted) * 100.0 / mq.Published : 0;

var summary = new
{
    mq.Published,
    mq.Delivered,
    Inserted = inserted,
    LossPct = lossPct,
    mq.AvgDeliverRate,
    mq.AvgReportedRate,
    mq.PeakReportedRate,
    Settings = new
    {
        telemetrySettings.MessagesPerSecond,
        telemetrySettings.SessionCount,
        DurationSeconds = telemetrySettings.Duration.TotalSeconds
    }
};
await File.WriteAllTextAsync(
    telemetrySettings.OutputPath,
    System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

var failures = new List<string>();
if (lossPct > telemetrySettings.MaxLossPct) 
    failures.Add($"Loss {lossPct:F2}% > {telemetrySettings.MaxLossPct}%");
if (mq.AvgDeliverRate < telemetrySettings.MinDeliverRate) 
    failures.Add($"Deliver rate {mq.AvgDeliverRate:N0} < {telemetrySettings.MinDeliverRate:N0} msg/s");

foreach (var f in failures) 
    Console.Error.WriteLine("FAIL: " + f);
return failures.Count == 0 ? 0 : 1;