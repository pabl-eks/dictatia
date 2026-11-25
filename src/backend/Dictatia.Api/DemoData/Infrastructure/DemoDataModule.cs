using Dictatia.Api.DemoData.Application;

namespace Dictatia.Api.DemoData.Infrastructure;

public static class DemoDataModule
{
    public static IServiceCollection AddDemoDataModule(this IServiceCollection services)
    {
        services.AddScoped<DemoDataSeedService>();
        return services;
    }
}
