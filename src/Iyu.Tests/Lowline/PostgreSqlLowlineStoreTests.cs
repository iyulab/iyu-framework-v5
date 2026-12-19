using System.Reflection;
using Iyu.Lowline.EntityFrameworkCore;
using Iyu.Tests.DataQuery;
using Lowline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Iyu.Tests.Lowline;

/// <summary>
/// The store contract again, on PostgreSQL: SQLite does not refuse a time in another offset. Each test of
/// <see cref="LowlineStoreContractTests"/> gets empty tables. Runs only against a live server (<c>IYU_TEST_POSTGRES</c>).
/// </summary>
public sealed class PostgreSqlLowlineStoreTests(PostgreSqlLowlineStoreTests.Database database) : IClassFixture<PostgreSqlLowlineStoreTests.Database>
{
    public static TheoryData<string> Contract => [.. typeof(LowlineStoreContractTests).GetMethods().Where(m => m.IsDefined(typeof(FactAttribute))).Select(m => m.Name)];

    [PostgreSqlTheory]
    [MemberData(nameof(Contract))]
    public async Task The_store_keeps_its_contract_on_postgresql(string test)
    {
        using var tests = new OnPostgreSql(database.ConnectionString);
        await (Task)typeof(LowlineStoreContractTests).GetMethod(test)!.Invoke(tests, null)!;
    }

    private sealed class OnPostgreSql : LowlineStoreContractTests
    {
        private readonly ServiceProvider _provider;

        public OnPostgreSql(string connectionString)
        {
            var services = new ServiceCollection();
            services.AddDbContext<LowlineTestDb>(o => o.UseNpgsql(connectionString));
            services.AddSingleton<ILowlineStore, EFLowlineStore<LowlineTestDb, LowlineTestRecord, LowlineTestTuning>>();
            _provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LowlineTestDb>();
            db.Database.EnsureCreated();
            db.Records.ExecuteDelete();
            db.Tunings.ExecuteDelete();
        }

        protected override ILowlineStore Store => _provider.GetRequiredService<ILowlineStore>();

        public override void Dispose()
        {
            _provider.Dispose();
            base.Dispose();
        }
    }

    /// <summary>A throwaway database.</summary>
    public sealed class Database : IAsyncLifetime
    {
        private readonly string _name = "iyu_lowline_" + Guid.NewGuid().ToString("N")[..10];

        public string ConnectionString => new NpgsqlConnectionStringBuilder(PostgreSqlDatabase.AdminConnectionString) { Database = _name, Pooling = false }.ConnectionString;

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            if (string.IsNullOrEmpty(PostgreSqlDatabase.AdminConnectionString)) return;
            await using var db = new LowlineTestDb(new DbContextOptionsBuilder<LowlineTestDb>().UseNpgsql(ConnectionString).Options);
            await db.Database.EnsureDeletedAsync();
        }
    }
}
