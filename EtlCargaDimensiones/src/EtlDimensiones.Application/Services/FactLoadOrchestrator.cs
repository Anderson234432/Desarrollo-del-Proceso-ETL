using EtlDimensiones.Domain.Entities;
using EtlDimensiones.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace EtlDimensiones.Application.Services;

public sealed class FactLoadOrchestrator
{
    private readonly IEnumerable<IFactLoader> _loaders;
    private readonly ILogger<FactLoadOrchestrator> _logger;

    public FactLoadOrchestrator(
        IEnumerable<IFactLoader> loaders,
        ILogger<FactLoadOrchestrator> logger)
    {
        _loaders = loaders;
        _logger = logger;
    }

    public async Task<IReadOnlyList<FactLoadResult>> RunAllAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<FactLoadResult>();
        _logger.LogInformation("=================================================================");
        _logger.LogInformation("  INICIO DE CARGA DE HECHOS -> DW_AnalisisVentas");
        _logger.LogInformation("=================================================================");

        foreach (var loader in _loaders)
        {
            _logger.LogInformation("Cargando {Fact}...", loader.FactName);
            var result = await loader.LoadAsync(cancellationToken);
            results.Add(result);

            if (result.Success)
            {
                _logger.LogInformation(
                    "[OK] {Fact,-12} | Extraidas: {Ext,3} | Excluidas por estado: {Exc,3} | Ya cargadas: {Dup,3} | Rechazadas: {Rej,3} | Insertadas: {Ins,3} | {Ms} ms",
                    result.FactName,
                    result.Extracted,
                    result.ExcludedByRule,
                    result.AlreadyLoaded,
                    result.Rejected,
                    result.Inserted,
                    result.ElapsedMilliseconds);

                foreach (var detail in result.RejectedDetails)
                {
                    _logger.LogWarning("  [RECHAZADA] {Detail}", detail);
                }
            }
            else
            {
                _logger.LogError(
                    "[ERROR] {Fact} -> {Error}",
                    result.FactName,
                    result.ErrorMessage);
            }
        }

        _logger.LogInformation("=================================================================");
        _logger.LogInformation(
            "  CARGA DE HECHOS FINALIZADA | Tablas exitosas: {Ok}/{Total}",
            results.Count(r => r.Success),
            results.Count);
        _logger.LogInformation("=================================================================");

        return results;
    }
}
