namespace EtlDimensiones.Domain.Entities;

public sealed record FactLoadResult(
    string FactName,
    int Extracted,
    int ExcludedByRule,
    int AlreadyLoaded,
    int Rejected,
    int Inserted,
    long ElapsedMilliseconds,
    bool Success,
    IReadOnlyList<string> RejectedDetails,
    string? ErrorMessage = null);
