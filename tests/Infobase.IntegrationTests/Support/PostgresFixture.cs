using Infobase.Registers;
using Infobase.Tests.Samples;
using Testcontainers.PostgreSql;
using Xunit;

namespace Infobase.IntegrationTests.Support;

/// <summary>
/// The PostgreSQL server of the integration tests. A connection string in the environment
/// names a server that already runs (a CI service, an embedded instance); otherwise
/// Testcontainers starts one, and without Docker the tests are skipped.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string CollectionName = "postgres";

    /// <summary>The environment variable with the connection string of a server that already runs.</summary>
    public const string ConnectionStringVariable = "INFOBASE_TEST_CONNECTION_STRING";

    private PostgreSqlContainer? _container;

    // The rules of every zone the tests asked for, read from PostgreSQL once for a zone: the read walks a thousand years of the clock.
    private readonly Dictionary<string, RegisterZone> _zones = new(StringComparer.Ordinal);

    public string ConnectionString { get; private set; } = null!;

    public bool Available { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var external = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (!string.IsNullOrEmpty(external))
        {
            ConnectionString = external;
        }
        else
        {
            if (!DockerCheck.IsAvailable)
            {
                return;
            }

            _container = new PostgreSqlBuilder("postgres:18").Build();
            await _container.StartAsync(cancellationToken);
            ConnectionString = _container.GetConnectionString();
        }

        Available = true;
        using var store = CreateStore();
        await store.EnsureCreatedAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// A store with every sample register, every sample catalog and every sample document kind,
    /// which checks the references of what is written when <paramref name="checkReferences"/> is
    /// true, and rounds the periods in the zone of the machine, or in <paramref name="timeZone"/>
    /// when one is given. The rules of the zone are those PostgreSQL keeps: they are read from the
    /// server once for a zone, as a session of a store reads them by itself before it rounds a
    /// period, and every store of that zone gets them here. A test builds its moments on them
    /// before it writes.
    /// </summary>
    public InfobaseStore CreateStore(bool checkReferences = false, TimeZoneInfo? timeZone = null)
    {
        var store = new InfobaseStore(options => Configure(options, checkReferences, timeZone));
        if (!_zones.TryGetValue(store.Sql.TimeZoneId, out var zone))
        {
            _zones[store.Sql.TimeZoneId] = zone = store.ReadTimeZoneAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        }

        store.SetZone(zone);
        return store;
    }

    private void Configure(InfobaseStoreOptions options, bool checkReferences, TimeZoneInfo? timeZone)
    {
        options
            .WithConnectionString(ConnectionString)
            .Register<Price>()
            .Register<DocumentPrice>()
            .Register<StockReserve>()
            .Register<Setting>()
            .Register<StockMovement>()
            .Register<MonthlyStockMovement>()
            .Register<BatchStockMovement>()
            .Register<TillMovement>()
            .Register<Rate>()
            .Register<DealerStockMovement>()
            .Register<Sale>()
            .Register<Discount>()
            .Register<PartnerStockMovement>()
            .Register<DocumentStockMovement>()
            .Register<DocumentSale>()
            .Register<DocumentReserve>()
            .Catalog<Nomenclature>()
            .Catalog<Unit>()
            .Catalog<Package>()
            .Catalog<Job>()
            .Catalog<Country>()
            .Catalog<Partner>()
            .Catalog<Contract>()
            .Catalog<Offer>()
            .Catalog<Warehouse>()
            .Catalog<Division>()
            .Catalog<Project>()
            .Catalog<Currency>()
            .Catalog<Category>()
            .Catalog<Vehicle>()
            .Catalog<Wheel>()
            .Catalog<Deal>()
            .Document<Receipt>()
            .Document<SaleInvoice>()
            .Document<Payment>()
            .Document<Adjustment>();

        if (checkReferences)
        {
            options.WithReferenceChecks();
        }

        if (timeZone is not null)
        {
            options.WithTimeZone(timeZone);
        }
    }
}

[CollectionDefinition(PostgresFixture.CollectionName)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;

/// <summary>The daemon of Docker answers through a named pipe or a socket.</summary>
public static class DockerCheck
{
    public static bool IsAvailable =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST"))
        || File.Exists(@"\\.\pipe\docker_engine")
        || File.Exists("/var/run/docker.sock");
}
