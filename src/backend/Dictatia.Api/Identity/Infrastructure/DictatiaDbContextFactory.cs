using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class DictatiaDbContextFactory : IDesignTimeDbContextFactory<DictatiaDbContext>
{
    public DictatiaDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql(
                "Host=localhost;Port=5432;Database=dictatia;Username=dictatia;Password=dictatia_dev_password",
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"))
            .Options;

        return new DictatiaDbContext(options);
    }
}
