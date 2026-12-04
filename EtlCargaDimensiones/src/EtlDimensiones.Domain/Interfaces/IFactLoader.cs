using EtlDimensiones.Domain.Entities;

namespace EtlDimensiones.Domain.Interfaces;

public interface IFactLoader
{
    string FactName { get; }
    Task<FactLoadResult> LoadAsync(CancellationToken cancellationToken = default);
}
