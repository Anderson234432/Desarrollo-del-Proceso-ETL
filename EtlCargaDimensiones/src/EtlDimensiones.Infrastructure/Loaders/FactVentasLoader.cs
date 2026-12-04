using System.Diagnostics;
using EtlDimensiones.Domain.Entities;
using EtlDimensiones.Domain.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace EtlDimensiones.Infrastructure.Loaders;

public sealed class FactVentasLoader : IFactLoader
{
    private const string EstadoValido = "COMPLETADA";
    private const string PaisPorDefecto = "República Dominicana";
    private const int MaxDetallesRechazo = 20;

    private readonly string _sourceConn;
    private readonly string _dwConn;

    public string FactName => "FactVentas";

    public FactVentasLoader(IConfiguration configuration)
    {
        _sourceConn = SqlHelper.GetRequiredConnection(configuration, "SourceDb");
        _dwConn = SqlHelper.GetRequiredConnection(configuration, "DataWarehouseDb");
    }

    public async Task<FactLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        int extracted = 0, excluded = 0, alreadyLoaded = 0, rejected = 0, inserted = 0;
        var rejectedDetails = new List<string>();

        try
        {
            var lineas = await ExtractAsync(cancellationToken);
            extracted = lineas.Count;

            var vigentes = lineas.Where(l => string.Equals(l.Estado, EstadoValido, StringComparison.OrdinalIgnoreCase)).ToList();
            excluded = extracted - vigentes.Count;

            await using var dw = new SqlConnection(_dwConn);
            await dw.OpenAsync(cancellationToken);

            var lookups = await DimensionLookups.LoadAsync(dw, cancellationToken);
            var yaCargadas = await LoadExistingFactKeysAsync(dw, cancellationToken);

            var porInsertar = new List<FactVentaRow>();
            foreach (var l in vigentes)
            {
                var motivo = TryBuildRow(l, lookups, out var row);
                if (motivo is not null)
                {
                    rejected++;
                    if (rejectedDetails.Count < MaxDetallesRechazo)
                    {
                        rejectedDetails.Add($"Factura {l.NumeroFactura} línea {l.Linea}: {motivo}");
                    }
                    continue;
                }

                if (!yaCargadas.Add((row!.FuenteKey, row.NumeroFactura, row.LineaFactura)))
                {
                    alreadyLoaded++;
                    continue;
                }

                porInsertar.Add(row);
            }

            inserted = await InsertAsync(dw, porInsertar, cancellationToken);

            sw.Stop();
            return new FactLoadResult(FactName, extracted, excluded, alreadyLoaded, rejected, inserted,
                sw.ElapsedMilliseconds, true, rejectedDetails);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new FactLoadResult(FactName, extracted, excluded, alreadyLoaded, rejected, 0,
                sw.ElapsedMilliseconds, false, rejectedDetails, ex.Message);
        }
    }

    private async Task<List<LineaVentaOrigen>> ExtractAsync(CancellationToken ct)
    {
        const string sql = @"
            SELECT v.NumeroFactura,
                   CAST(v.FechaVenta AS DATE)          AS FechaVenta,
                   v.Estado,
                   CAST(v.ClienteID  AS VARCHAR(30))   AS ClienteIdOrigen,
                   CAST(v.EmpleadoID AS VARCHAR(30))   AS EmpleadoIdOrigen,
                   ci.Nombre                           AS Ciudad,
                   s.Nombre                            AS Sucursal,
                   f.Nombre                            AS Fuente,
                   d.Linea,
                   CAST(d.ProductoID AS VARCHAR(30))   AS ProductoIdOrigen,
                   d.Cantidad,
                   d.PrecioUnitario,
                   d.DescuentoLinea,
                   d.TotalLinea
            FROM dbo.Venta v
            INNER JOIN dbo.DetalleVenta d ON d.VentaID     = v.VentaID
            INNER JOIN dbo.Sucursal     s ON s.SucursalID  = v.SucursalID
            INNER JOIN dbo.Ciudad      ci ON ci.CiudadID   = s.CiudadID
            INNER JOIN dbo.FuenteDatos  f ON f.FuenteID    = v.FuenteID
            ORDER BY v.FechaVenta, v.NumeroFactura, d.Linea";

        var lineas = new List<LineaVentaOrigen>();
        await using var src = new SqlConnection(_sourceConn);
        await src.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, src);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            lineas.Add(new LineaVentaOrigen(
                SqlHelper.Truncate(rd.GetString(0), 30),
                rd.GetDateTime(1).Date,
                rd.GetString(2).Trim(),
                rd.GetString(3).Trim(),
                rd.GetString(4).Trim(),
                SqlHelper.Truncate(rd.GetString(5), 80),
                SqlHelper.Truncate(rd.GetString(6), 80),
                SqlHelper.Truncate(rd.GetString(7), 60),
                rd.GetInt16(8),
                rd.GetString(9).Trim(),
                rd.GetInt32(10),
                rd.GetDecimal(11),
                rd.GetDecimal(12),
                rd.GetDecimal(13)));
        }

        return lineas;
    }

    private static string? TryBuildRow(LineaVentaOrigen l, DimensionLookups lk, out FactVentaRow? row)
    {
        row = null;

        if (l.Cantidad <= 0) return "cantidad menor o igual a cero";
        if (l.PrecioUnitario < 0 || l.Descuento < 0 || l.Total < 0) return "montos negativos";

        int fechaKey = l.FechaVenta.Year * 10000 + l.FechaVenta.Month * 100 + l.FechaVenta.Day;
        if (!lk.Fechas.Contains(fechaKey)) return $"fecha {fechaKey} no existe en DimFecha";

        var productoKey = DimensionLookups.ResolveVersion(lk.Productos, l.ProductoIdOrigen, l.FechaVenta);
        if (productoKey is null) return $"producto {l.ProductoIdOrigen} no existe en DimProducto";

        var clienteKey = DimensionLookups.ResolveVersion(lk.Clientes, l.ClienteIdOrigen, l.FechaVenta);
        if (clienteKey is null) return $"cliente {l.ClienteIdOrigen} no existe en DimCliente";

        if (!lk.Vendedores.TryGetValue(DimensionLookups.Norm(l.EmpleadoIdOrigen), out var vendedorKey))
            return $"vendedor {l.EmpleadoIdOrigen} no existe en DimVendedor";

        if (!lk.Ubicaciones.TryGetValue((DimensionLookups.Norm(PaisPorDefecto), DimensionLookups.Norm(l.Ciudad), DimensionLookups.Norm(l.Sucursal)), out var ubicacionKey))
            return $"sucursal '{l.Sucursal}' ({l.Ciudad}) no existe en DimUbicacion";

        if (!lk.Fuentes.TryGetValue(DimensionLookups.Norm(l.Fuente), out var fuenteKey))
            return $"fuente '{l.Fuente}' no existe en DimFuente";

        row = new FactVentaRow(fechaKey, productoKey.Value, clienteKey.Value, vendedorKey, ubicacionKey, fuenteKey,
            l.NumeroFactura, l.Linea, l.Cantidad, l.PrecioUnitario, l.Descuento, l.Total);
        return null;
    }

    private static async Task<HashSet<(int, string, short)>> LoadExistingFactKeysAsync(SqlConnection dw, CancellationToken ct)
    {
        var keys = new HashSet<(int, string, short)>();
        const string sql = "SELECT FuenteKey, NumeroFactura, LineaFactura FROM dbo.FactVentas";
        await using var cmd = new SqlCommand(sql, dw);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            keys.Add((rd.GetInt32(0), rd.GetString(1), rd.GetInt16(2)));
        }
        return keys;
    }

    private static async Task<int> InsertAsync(SqlConnection dw, List<FactVentaRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return 0;

        const string insSql = @"
            INSERT INTO dbo.FactVentas
                (FechaKey, ProductoKey, ClienteKey, VendedorKey, UbicacionKey, FuenteKey,
                 NumeroFactura, LineaFactura, Cantidad, PrecioUnitario, Descuento, MontoTotal)
            VALUES
                (@FechaKey, @ProductoKey, @ClienteKey, @VendedorKey, @UbicacionKey, @FuenteKey,
                 @NumeroFactura, @LineaFactura, @Cantidad, @PrecioUnitario, @Descuento, @MontoTotal)";

        await using var tx = (SqlTransaction)await dw.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new SqlCommand(insSql, dw, tx);
            var pFecha = cmd.Parameters.Add("@FechaKey", System.Data.SqlDbType.Int);
            var pProducto = cmd.Parameters.Add("@ProductoKey", System.Data.SqlDbType.Int);
            var pCliente = cmd.Parameters.Add("@ClienteKey", System.Data.SqlDbType.Int);
            var pVendedor = cmd.Parameters.Add("@VendedorKey", System.Data.SqlDbType.Int);
            var pUbicacion = cmd.Parameters.Add("@UbicacionKey", System.Data.SqlDbType.Int);
            var pFuente = cmd.Parameters.Add("@FuenteKey", System.Data.SqlDbType.Int);
            var pFactura = cmd.Parameters.Add("@NumeroFactura", System.Data.SqlDbType.VarChar, 30);
            var pLinea = cmd.Parameters.Add("@LineaFactura", System.Data.SqlDbType.SmallInt);
            var pCantidad = cmd.Parameters.Add("@Cantidad", System.Data.SqlDbType.Int);
            var pPrecio = cmd.Parameters.Add("@PrecioUnitario", System.Data.SqlDbType.Decimal);
            pPrecio.Precision = 12; pPrecio.Scale = 2;
            var pDescuento = cmd.Parameters.Add("@Descuento", System.Data.SqlDbType.Decimal);
            pDescuento.Precision = 12; pDescuento.Scale = 2;
            var pMonto = cmd.Parameters.Add("@MontoTotal", System.Data.SqlDbType.Decimal);
            pMonto.Precision = 14; pMonto.Scale = 2;

            foreach (var r in rows)
            {
                pFecha.Value = r.FechaKey;
                pProducto.Value = r.ProductoKey;
                pCliente.Value = r.ClienteKey;
                pVendedor.Value = r.VendedorKey;
                pUbicacion.Value = r.UbicacionKey;
                pFuente.Value = r.FuenteKey;
                pFactura.Value = r.NumeroFactura;
                pLinea.Value = r.LineaFactura;
                pCantidad.Value = r.Cantidad;
                pPrecio.Value = r.PrecioUnitario;
                pDescuento.Value = r.Descuento;
                pMonto.Value = r.MontoTotal;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return rows.Count;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private sealed record LineaVentaOrigen(
        string NumeroFactura, DateTime FechaVenta, string Estado,
        string ClienteIdOrigen, string EmpleadoIdOrigen,
        string Ciudad, string Sucursal, string Fuente,
        short Linea, string ProductoIdOrigen,
        int Cantidad, decimal PrecioUnitario, decimal Descuento, decimal Total);

    private sealed record FactVentaRow(
        int FechaKey, int ProductoKey, int ClienteKey, int VendedorKey, int UbicacionKey, int FuenteKey,
        string NumeroFactura, short LineaFactura,
        int Cantidad, decimal PrecioUnitario, decimal Descuento, decimal MontoTotal);
}
