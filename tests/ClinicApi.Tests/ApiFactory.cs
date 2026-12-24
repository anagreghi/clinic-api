using ClinicApi.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ClinicApi.Tests;

/// <summary>Runs the API in memory with an isolated SQLite database and a controlled clock.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    // Thursday, 10 Dec 2026, 9 AM in Brasília (UTC-3)
    public static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    // one file per test: each request opens its own connection, as in production
    // (a shared SqliteConnection doesn't support concurrent requests)
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"clinic-test-{Guid.NewGuid():N}.db");

    public FakeTimeProvider Clock { get; } = new(Start);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Scheduling:BookingsPerMinute", "1000");
        builder.UseSetting("Scheduling:BookingsPerDay", "1000");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<ClinicDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ClinicDbContext>>();
            services.AddDbContext<ClinicDbContext>(o => o.UseSqlite($"Data Source={_file};Pooling=False"));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_file + suffix);
    }
}
