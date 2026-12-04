using Microsoft.Data.SqlClient;

namespace EtlDimensiones.Infrastructure.Loaders;

internal sealed class DimensionLookups
{
    public HashSet<int> Fechas { get; } = new();
    public Dictionary<string, List<DimensionVersion>> Productos { get; } = new();
    public Dictionary<string, List<DimensionVersion>> Clientes { get; } = new();
    public Dictionary<string, int> Vendedores { get; } = new();
    public Dictionary<(string Pais, string Ciudad, string Sucursal), int> Ubicaciones { get; } = new();
    public Dictionary<string, int> Fuentes { get; } = new();

    public static async Task<DimensionLookups> LoadAsync(SqlConnection dw, CancellationToken ct)
    {
        var lk = new DimensionLookups();

        await ReadAsync(dw, "SELECT FechaKey FROM dbo.DimFecha", rd => lk.Fechas.Add(rd.GetInt32(0)), ct);

        await ReadAsync(dw,
            "SELECT ProductoID_Origen, ProductoKey, FechaInicio, FechaFin FROM dbo.DimProducto",
            rd => AddVersion(lk.Productos, rd), ct);

        await ReadAsync(dw,
            "SELECT ClienteID_Origen, ClienteKey, FechaInicio, FechaFin FROM dbo.DimCliente",
            rd => AddVersion(lk.Clientes, rd), ct);

        await ReadAsync(dw,
            "SELECT VendedorID_Origen, VendedorKey FROM dbo.DimVendedor",
            rd => lk.Vendedores[Norm(rd.GetString(0))] = rd.GetInt32(1), ct);

        await ReadAsync(dw,
            "SELECT Pais, Ciudad, Sucursal, UbicacionKey FROM dbo.DimUbicacion",
            rd => lk.Ubicaciones[(Norm(rd.GetString(0)), Norm(rd.GetString(1)), Norm(rd.GetString(2)))] = rd.GetInt32(3), ct);

        await ReadAsync(dw,
            "SELECT NombreFuente, FuenteKey FROM dbo.DimFuente",
            rd => lk.Fuentes[Norm(rd.GetString(0))] = rd.GetInt32(1), ct);

        foreach (var versions in lk.Productos.Values) versions.Sort((a, b) => a.FechaInicio.CompareTo(b.FechaInicio));
        foreach (var versions in lk.Clientes.Values) versions.Sort((a, b) => a.FechaInicio.CompareTo(b.FechaInicio));

        return lk;
    }

    public static int? ResolveVersion(Dictionary<string, List<DimensionVersion>> dim, string idOrigen, DateTime fecha)
    {
        if (!dim.TryGetValue(Norm(idOrigen), out var versions) || versions.Count == 0) return null;

        foreach (var v in versions)
        {
            if (v.FechaInicio <= fecha && (v.FechaFin is null || fecha < v.FechaFin)) return v.Key;
        }

        return fecha < versions[0].FechaInicio ? versions[0].Key : versions[^1].Key;
    }

    private static void AddVersion(Dictionary<string, List<DimensionVersion>> dim, SqlDataReader rd)
    {
        var id = Norm(rd.GetString(0));
        if (!dim.TryGetValue(id, out var list))
        {
            list = new List<DimensionVersion>();
            dim[id] = list;
        }
        list.Add(new DimensionVersion(rd.GetInt32(1), rd.GetDateTime(2).Date, rd.IsDBNull(3) ? null : rd.GetDateTime(3).Date));
    }

    public static string Norm(string value) => value.Trim().ToUpperInvariant();

    private static async Task ReadAsync(SqlConnection dw, string sql, Action<SqlDataReader> map, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, dw);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) map(rd);
    }
}

internal sealed record DimensionVersion(int Key, DateTime FechaInicio, DateTime? FechaFin);
