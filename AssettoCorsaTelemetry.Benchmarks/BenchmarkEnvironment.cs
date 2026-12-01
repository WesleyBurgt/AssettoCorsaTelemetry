using AssettoCorsaTelemetry.Dal.Postgresql;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace AssettoCorsaTelemetry.Benchmarks;

public sealed class BenchmarkEnvironment : IAsyncDisposable
{
    private const string DbAlias = "db";
    private const string RabbitAlias = "rabbitmq";
    private const string DbName = "benchmark";
    private const string DbUser = "postgres";
    private const string DbPassword = "postgres";
    private const string RabbitUser = "telemetry";
    private const string RabbitPassword = "telemetry";
    private const int RabbitPublicPort = 15672;

    private readonly INetwork _network;
    private readonly PostgreSqlContainer _db;
    private readonly RabbitMqContainer _rabbit;
    private readonly IContainer _processor;
    private readonly IFutureDockerImage _processorImage;

    public ushort RabbitMqManagementPort => _rabbit.GetMappedPublicPort(RabbitPublicPort);
    public string RabbitMqHost => ResolveHost(_rabbit);
    public ushort RabbitMqPort => _rabbit.GetMappedPublicPort(RabbitMqBuilder.RabbitMqPort);
    public string RabbitMqUser => RabbitUser;
    public string RabbitMqPassword => RabbitPassword;
    public string HostConnectionString => ResolveConnectionString();

    private BenchmarkEnvironment(INetwork network, PostgreSqlContainer db, RabbitMqContainer rabbit,
        IFutureDockerImage processorImage, IContainer processor)
    {
        _network = network;
        _db = db;
        _rabbit = rabbit;
        _processorImage = processorImage;
        _processor = processor;
    }

    public static async Task<BenchmarkEnvironment> StartAsync(CancellationToken ct = default)
    {
        var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct);

        var db = new PostgreSqlBuilder("timescale/timescaledb:latest-pg16")
            .WithDatabase(DbName)
            .WithUsername(DbUser)
            .WithPassword(DbPassword)
            .WithNetwork(network)
            .WithNetworkAliases(DbAlias)
            .Build();

        var rabbit = new RabbitMqBuilder("rabbitmq:4-management")
            .WithUsername(RabbitUser)
            .WithPassword(RabbitPassword)
            .WithNetwork(network)
            .WithNetworkAliases(RabbitAlias)
            .WithPortBinding(RabbitPublicPort, true)
            .Build();

        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(FindSolutionRoot())
            .WithDockerfile("AssettoCorsaTelemetry.Processor/Dockerfile")
            .WithDeleteIfExists(false)
            .Build();

        // db, rabbit and the image build are independent, so run them together
        await Task.WhenAll(db.StartAsync(ct), rabbit.StartAsync(ct), image.CreateAsync(ct));

        // The Processor doesn't migrate, so create the schema (incl. hypertable) here
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(db.GetConnectionString())
            .Options;
        await using (var context = new AppDbContext(options))
        {
            await context.Database.MigrateAsync(ct);
        }

        var processor = new ContainerBuilder(image)
            .WithNetwork(network)
            .WithEnvironment("ConnectionStrings__DefaultConnection",
                $"Host={DbAlias};Port=5432;Database={DbName};Username={DbUser};Password={DbPassword}")
            .WithEnvironment("RabbitMq__Host", RabbitAlias)
            .WithEnvironment("RabbitMq__Username", RabbitUser)
            .WithEnvironment("RabbitMq__Password", RabbitPassword)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Application started"))
            .Build();

        await processor.StartAsync(ct);

        return new BenchmarkEnvironment(network, db, rabbit, image, processor);
    }

    /// Waits until the processor has stopped inserting, then returns the row count.
    public async Task<long> WaitForDrainAndCountAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(HostConnectionString);
        await conn.OpenAsync(ct);

        long last = -1;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = new NpgsqlCommand("""SELECT count(*) FROM "PhysicsData" """, conn);
            long current = (long)(await cmd.ExecuteScalarAsync(ct))!;
            if (current == last) return current; // unchanged over 2s => drained
            last = current;
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        return last;
    }

    private static string FindSolutionRoot()
    {
        var overridePath = Environment.GetEnvironmentVariable("SOLUTION_ROOT");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(Path.Combine(overridePath, "compose.yaml")))
            return overridePath;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "compose.yaml")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not find solution root (compose.yaml)");
    }
    
    private static string ResolveHost(IContainer container)
    {
        if (!string.IsNullOrWhiteSpace(container.Hostname))
            return container.Hostname;

        var overrideHost = Environment.GetEnvironmentVariable("TESTCONTAINERS_HOST_OVERRIDE");
        return string.IsNullOrWhiteSpace(overrideHost) ? "localhost" : overrideHost;
    }

    private string ResolveConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder(_db.GetConnectionString());
        if (string.IsNullOrWhiteSpace(builder.Host))
            builder.Host = ResolveHost(_db);
        return builder.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        await _processor.DisposeAsync();
        await _rabbit.DisposeAsync();
        await _db.DisposeAsync();
        await _network.DisposeAsync();
    }
}