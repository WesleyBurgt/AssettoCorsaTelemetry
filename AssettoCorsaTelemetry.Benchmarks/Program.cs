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