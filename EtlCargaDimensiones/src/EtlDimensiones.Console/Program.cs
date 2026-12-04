using EtlDimensiones.Application.Services;
using EtlDimensiones.Domain.Interfaces;
using EtlDimensiones.Infrastructure.Loaders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.AddScoped<IDimensionLoader, DimFuenteLoader>();
builder.Services.AddScoped<IDimensionLoader, DimUbicacionLoader>();
builder.Services.AddScoped<IDimensionLoader, DimVendedorLoader>();
builder.Services.AddScoped<IDimensionLoader, DimClienteLoader>();
builder.Services.AddScoped<IDimensionLoader, DimProductoLoader>();
builder.Services.AddScoped<IDimensionLoader, DimFechaLoader>();
builder.Services.AddScoped<DimensionLoadOrchestrator>();

builder.Services.AddScoped<IFactLoader, FactVentasLoader>();
builder.Services.AddScoped<FactLoadOrchestrator>();

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("EtlDimensiones");

var dimensionResults = await scope.ServiceProvider.GetRequiredService<DimensionLoadOrchestrator>().RunAllAsync();
if (dimensionResults.Any(r => !r.Success))
{
    logger.LogError("La carga de hechos no se ejecutó porque una o más dimensiones fallaron.");
    Environment.ExitCode = 1;
    return;
}

var factResults = await scope.ServiceProvider.GetRequiredService<FactLoadOrchestrator>().RunAllAsync();
Environment.ExitCode = factResults.All(r => r.Success) ? 0 : 1;
