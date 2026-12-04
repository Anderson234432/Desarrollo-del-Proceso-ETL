# EtlCargaDimensiones (.NET 8 - C#)

Solución ETL desarrollada en **.NET 8 (C#)** bajo **Clean Architecture** para la carga de las 6 tablas de dimensiones y de la tabla de hechos `FactVentas` del Data Warehouse **`DW_AnalisisVentas`** desde la base de datos operacional **`SistemaAnalisisVentas`** en **Microsoft SQL Server**.

## Dimensiones Cargadas
1. **`dbo.DimFuente`** — Upsert idempotente desde `FuenteDatos`.
2. **`dbo.DimUbicacion`** — Upsert idempotente desde `Sucursal` + `Ciudad` + `Provincia`.
3. **`dbo.DimVendedor`** — Upsert idempotente desde `Empleado` + `Sucursal`.
4. **`dbo.DimCliente`** — **SCD Tipo 2** (`FechaInicio`, `FechaFin`, `EsActual`) desde `Cliente` + `Ciudad`.
5. **`dbo.DimProducto`** — **SCD Tipo 2** (`FechaInicio`, `FechaFin`, `EsActual`) desde `Producto` + `Categoria` + `Proveedor`.
6. **`dbo.DimFecha`** — Calendario sin duplicados (`FechaKey` `YYYYMMDD`, nombres de día/mes en español, trimestre, semana ISO y fin de semana) a partir de las fechas operacionales.

## Tabla de Hechos Cargada
**`dbo.FactVentas`** — una fila por línea de factura, desde `Venta` + `DetalleVenta` (con `Sucursal`, `Ciudad` y `FuenteDatos` para resolver las llaves). Se ejecuta solo si las 6 dimensiones cargaron correctamente.

Para cargar **solo lo necesario**:
1. Se excluyen las ventas con estado distinto de `COMPLETADA` (anuladas o devueltas).
2. Se omiten las líneas que ya existen en `FactVentas` (misma fuente, número de factura y línea), por lo que el proceso se puede re-ejecutar sin duplicar datos.
3. Cada línea debe encontrar su llave en las 6 dimensiones; si falta alguna, la línea se rechaza y se reporta en consola en lugar de romper la integridad referencial.
4. Para `DimProducto` y `DimCliente` (SCD Tipo 2) se usa la versión vigente en la fecha de la venta.
5. Todas las inserciones se hacen dentro de una transacción: si una falla, no se guarda ninguna.

## Estructura del Proyecto
- `src/EtlDimensiones.Domain`: Resultados de carga (`DimensionLoadResult`, `FactLoadResult`) e interfaces (`IDimensionLoader`, `IFactLoader`).
- `src/EtlDimensiones.Application`: Orquestadores de carga (`DimensionLoadOrchestrator` y `FactLoadOrchestrator`).
- `src/EtlDimensiones.Infrastructure`: Cargadores concretos con `Microsoft.Data.SqlClient` (ADO.NET asíncrono y transacciones seguras), incluido `FactVentasLoader` y la búsqueda de llaves `DimensionLookups`.
- `src/EtlDimensiones.Console`: Punto de entrada (`Program.cs`) y configuración (`appsettings.json`).

## Ejecución Local
```bash
dotnet restore
dotnet build
dotnet run --project src/EtlDimensiones.Console
```
