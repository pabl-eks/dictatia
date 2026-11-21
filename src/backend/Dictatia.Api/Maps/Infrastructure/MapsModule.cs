using Dictatia.Api.Activities.Application;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Maps.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Dictatia.Api.Maps.Infrastructure;

public static class MapsModule
{
    public static IServiceCollection AddMapsModule(this IServiceCollection services)
    {
        services.AddScoped<CustomerMapQueryService>();
        services.AddScoped<ActivityMapQueryService>();
        services.AddScoped<MapQueryService>();
        return services;
    }
}
