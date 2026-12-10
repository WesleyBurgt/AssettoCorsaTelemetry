using MassTransit;
using NBomber.CSharp;
using Response = NBomber.CSharp.Response;

namespace AssettoCorsaTelemetry.Benchmarks.Telemetry;

public class TelemetryBenchmark(IBusControl bus, TelemetryBenchmarkSettings settings)
{    
    public async Task RunAsync()
    {
        await bus.StartAsync();
        var sessionIds = Enumerable.Range(0, settings.SessionCount)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        try
        {
            var scenario = Scenario.Create(
                    "physics_data_ingestion",
                    async context =>
                    {
                        try
                        {
                            var sessionId = sessionIds[Random.Shared.Next(sessionIds.Length)];
                            var telemetry = TelemetryFactory.Create(sessionId);

                            await bus.Publish(telemetry);

                            return Response.Ok();
                        }
                        catch
                        {
                            return Response.Fail();
                        }
                    })
                .WithWarmUpDuration(settings.WarmUp)
                .WithLoadSimulations(
                    Simulation.Inject(
                        rate: settings.MessagesPerSecond,
                        interval: settings.Interval,
                        during: settings.Duration
                    )
                );

            NBomberRunner
                .RegisterScenarios(scenario)
                .WithTestSuite("AssettoCorsaTelemetry")
                .WithTestName("PhysicsDataIngestion")
                .Run();
        }
        finally
        {
            await bus.StopAsync();
        }
    }
}