using System.Data.Common;
using FluentAssertions;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Application.Services;
using MercadoVerde.Domain;
using MercadoVerde.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MercadoVerde.Application.UnitTests;

/// <summary>
/// Tests que describen el comportamiento CORRECTO esperado tras corregir cada
/// defecto. Están en <c>Skip</c> a propósito: con los bugs presentes fallarían.
/// Criterio objetivo de corrección: el candidato quita el <c>Skip</c> del ticket
/// que resolvió y el test debe pasar (sin romper los demás).
/// </summary>
public class FixesEsperadosTests
{
    // ---------- helpers ----------

    private static TiendaDbContext NuevaBdEnMemoria()
    {
        var options = new DbContextOptionsBuilder<TiendaDbContext>()
            .UseInMemoryDatabase($"mv-{Guid.NewGuid()}")
            .Options;
        return new TiendaDbContext(options);
    }

    private static PedidoService NuevoServicio(TiendaDbContext db, IPasarelaPagoService pasarela)
        => new(db, new InventarioService(db), pasarela);

    // ====================================================================
    // TICK-201 — Descuento de stock atómico bajo concurrencia (nunca negativo)
    // ====================================================================
    [Fact]
    public async Task TICK201_DescontarStockConcurrente_NuncaDejaStockNegativo()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"mv-tick201-{Guid.NewGuid():N}.db");
        var connString = $"Data Source={dbPath}";

        try
        {
            var options = new DbContextOptionsBuilder<TiendaDbContext>()
                .UseSqlite(connString)
                .Options;

            using (var setupDb = new TiendaDbContext(options))
            {
                setupDb.Database.EnsureCreated();
                setupDb.Productos.Add(new Producto
                {
                    Id = 4,
                    Nombre = "Monitor 24\"",
                    Precio = 180m,
                    Stock = 1,
                    Activo = true
                });
                setupDb.SaveChanges();
            }

            const int solicitudesConcurrentes = 6;
            using var barrera = new Barrier(solicitudesConcurrentes);
            var exitosos = 0;
            var rechazados = 0;

            var tareas = Enumerable.Range(0, solicitudesConcurrentes).Select(_ => Task.Run(() =>
            {
                using var db = new TiendaDbContext(options);
                var inventario = new InventarioService(db);

                barrera.SignalAndWait();
                try
                {
                    inventario.DescontarStock(4, 1);
                    Interlocked.Increment(ref exitosos);
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref rechazados);
                }
            }));

            await Task.WhenAll(tareas);

            exitosos.Should().Be(1);
            rechazados.Should().Be(solicitudesConcurrentes - 1);

            using var verifyDb = new TiendaDbContext(options);
            verifyDb.Productos.Single(p => p.Id == 4).Stock.Should().Be(0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void TICK201_DescontarStock_RechazaCantidadInvalida()
    {
        using var db = NuevaBdEnMemoria();
        db.Productos.Add(new Producto { Id = 1, Nombre = "Monitor", Precio = 180m, Stock = 2, Activo = true });
        db.SaveChanges();

        var inventario = new InventarioService(db);

        var conCero = () => inventario.DescontarStock(1, 0);
        var conNegativo = () => inventario.DescontarStock(1, -2);

        conCero.Should().Throw<ArgumentOutOfRangeException>();
        conNegativo.Should().Throw<ArgumentOutOfRangeException>();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(2);
    }

    // ====================================================================
    // TICK-202 — El impuesto debe calcularse sobre (subtotal - descuento)
    //            y la vigencia del cupón debe evaluarse en UTC
    // ====================================================================
    [Fact]
    public void TICK202_Impuesto_SeCalculaSobreSubtotalConDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon { Id = 1, Codigo = "DESC10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddYears(1), Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "DESC10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // subtotal 100 · descuento 10 · base imponible 90 · impuesto 90*0.13 = 11.70
        pedido.Subtotal.Should().Be(100m);
        pedido.Descuento.Should().Be(10m);
        pedido.Impuesto.Should().Be(11.70m);   // bug actual: 13.00
        pedido.Total.Should().Be(101.70m);      // bug actual: 103.00
    }

    [Fact]
    public void TICK202_CalculoMonetario_RedondeaAlCentavo()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 2, Nombre = "Teclado Mecánico", Precio = 49.90m, Stock = 5, Activo = true });
        db.Cupones.Add(new Cupon { Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 2, Cantidad = 1 } }
        });

        // subtotal 49.90 · descuento 4.99 · base 44.91 · IVA 5.8383 -> 5.84 · total 50.75
        pedido.Subtotal.Should().Be(49.90m);
        pedido.Descuento.Should().Be(4.99m);
        pedido.Impuesto.Should().Be(5.84m);
        pedido.Total.Should().Be(50.75m);
    }

    [Fact]
    public void TICK202_VigenciaCupon_EvaluaEnUtcSinDependerDeHoraLocal()
    {
        using var db = NuevaBdEnMemoria();
        var ahoraFijoUtc = new DateTimeOffset(2026, 6, 2, 18, 0, 0, TimeSpan.Zero);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        db.Cupones.AddRange(
            new Cupon { Id = 1, Codigo = "RECIEN_EXPIRADO", PorcentajeDescuento = 10m,
                FechaExpiracionUtc = ahoraFijoUtc.UtcDateTime.AddMinutes(-1), Activo = true },
            new Cupon { Id = 2, Codigo = "AUN_VIGENTE", PorcentajeDescuento = 10m,
                FechaExpiracionUtc = ahoraFijoUtc.UtcDateTime.AddMinutes(1), Activo = true }
        );
        db.SaveChanges();

        var servicio = new PedidoService(
            db,
            new InventarioService(db),
            new PasarelaAprueba(),
            timeProvider: new RelojFijoProvider(ahoraFijoUtc));

        var pedidoExpirado = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "RECIEN_EXPIRADO",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        var pedidoVigente = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "AUN_VIGENTE",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedidoExpirado.Descuento.Should().Be(0m);
        pedidoExpirado.Impuesto.Should().Be(13.00m);
        pedidoExpirado.Total.Should().Be(113.00m);

        pedidoVigente.Descuento.Should().Be(10.00m);
        pedidoVigente.Impuesto.Should().Be(11.70m);
        pedidoVigente.Total.Should().Be(101.70m);
    }

    // ====================================================================
    // TICK-203 — Un cupón inexistente o cliente sin email no deben reventar con NullReference (500)
    // ====================================================================
    [Fact]
    public void TICK203_CuponInexistente_NoLanzaNullReference()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        Pedido? pedido = null;
        var act = () => pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "PROMO50", // no existe en la base
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // Aceptable: ignorar el cupón inválido (descuento 0) o un error de dominio
        // controlado. Lo que NO es aceptable es la NullReferenceException actual.
        act.Should().NotThrow<NullReferenceException>();
        pedido.Should().NotBeNull();
        pedido!.Descuento.Should().Be(0m);
        pedido.CodigoCupon.Should().BeNull();
        pedido.Estado.Should().Be(EstadoPedido.Pagado);
    }

    [Fact]
    public void TICK203_ClienteSinEmail_NoLanzaNullReferenceAlCrearPedidoYComprobante()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 2, Nombre = "Bruno Díaz", Email = null });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Audífonos", Precio = 25m, Stock = 5, Activo = true });
        db.SaveChanges();

        var servicio = NuevoServicio(db, new PasarelaAprueba());

        Pedido? pedido = null;
        var act = () => pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 2,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        act.Should().NotThrow<NullReferenceException>();
        pedido.Should().NotBeNull();
        pedido!.Estado.Should().Be(EstadoPedido.Pagado);

        var comprobante = servicio.GenerarLineaComprobante(pedido);
        comprobante.Should().Contain("Bruno Díaz").And.Contain("sin email");
    }

    [Fact]
    public void TICK203_PedidoSinLineasOProductoInactivo_LanzaErrorDeDominio()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Descontinuado", Precio = 10m, Stock = 5, Activo = false });
        db.SaveChanges();

        var servicio = NuevoServicio(db, new PasarelaAprueba());

        var sinLineas = () => servicio.CrearPedido(new CrearPedidoDto { ClienteId = 1 });
        var productoInactivo = () => servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        sinLineas.Should().Throw<InvalidOperationException>();
        productoInactivo.Should().Throw<InvalidOperationException>();
    }

    // ====================================================================
    // TICK-204 — El reporte de ventas debe ejecutarse en una sola consulta (sin N+1)
    // ====================================================================
    [Fact]
    public void TICK204_ReporteVentas_EjecutaUnaSolaConsultaSinNMasUno()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();

        var contador = new ContadorConsultasInterceptor();
        var options = new DbContextOptionsBuilder<TiendaDbContext>()
            .UseSqlite(conn)
            .AddInterceptors(contador)
            .Options;

        var fechaBase = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        using (var setupDb = new TiendaDbContext(options))
        {
            setupDb.Database.EnsureCreated();
            var ana = new Cliente { Nombre = "Ana López", Email = "ana@example.com" };
            var bruno = new Cliente { Nombre = "Bruno Díaz", Email = null };
            var producto = new Producto { Nombre = "Mouse", Precio = 15.50m, Stock = 100, Activo = true };
            setupDb.Clientes.AddRange(ana, bruno);
            setupDb.Productos.Add(producto);
            setupDb.SaveChanges();

            for (var i = 0; i < 25; i++)
            {
                setupDb.Pedidos.Add(new Pedido
                {
                    ClienteId = i % 2 == 0 ? ana.Id : bruno.Id,
                    FechaUtc = fechaBase.AddHours(i),
                    Subtotal = 31.00m,
                    Impuesto = 4.03m,
                    Total = 35.03m,
                    Estado = EstadoPedido.Pagado,
                    Lineas =
                    {
                        new LineaPedido { ProductoId = producto.Id, Cantidad = 2, PrecioUnitario = 15.50m },
                        new LineaPedido { ProductoId = producto.Id, Cantidad = 1, PrecioUnitario = 15.50m }
                    }
                });
            }

            // Pedido fuera de rango (no debe aparecer)
            setupDb.Pedidos.Add(new Pedido
            {
                ClienteId = ana.Id,
                FechaUtc = fechaBase.AddMonths(-2),
                Total = 99.00m,
                Estado = EstadoPedido.Pagado
            });
            setupDb.SaveChanges();
        }

        contador.Reiniciar();

        using var queryDb = new TiendaDbContext(options);
        var reporte = new ReporteService(queryDb);
        var filas = reporte.GenerarReporteVentas(fechaBase.AddDays(-1), fechaBase.AddDays(5));

        filas.Should().HaveCount(25);
        filas.Should().AllSatisfy(f =>
        {
            f.CantidadArticulos.Should().Be(3);
            f.Total.Should().Be(35.03m);
            f.Cliente.Should().BeOneOf("Ana López", "Bruno Díaz");
        });

        // Antes: 1 + 2*25 = 51 consultas. Después: exactamente 1 consulta SQL.
        contador.ComandosEjecutados.Should().Be(1);
    }

    [Fact]
    public void TICK204_ReporteVentas_RangoInvertido_LanzaArgumentException()
    {
        using var db = NuevaBdEnMemoria();
        var reporte = new ReporteService(db);

        var act = () => reporte.GenerarReporteVentas(
            new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        act.Should().Throw<ArgumentException>();
    }

    // ====================================================================
    // TICK-205 — Si el cobro falla, el pedido NO puede quedar "Pagado"
    // ====================================================================
    [Fact]
    public void TICK205_CobroQueFalla_NoDejaPedidoPagado()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaCae()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // bug actual: el catch marca Pagado. Tras el fix debe quedar Pendiente/Rechazado.
        pedido.Estado.Should().NotBe(EstadoPedido.Pagado);
        pedido.Estado.Should().Be(EstadoPedido.Pendiente);
        pedido.ReferenciaPago.Should().BeNull();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(10);
    }

    [Fact]
    public void TICK205_CobroRechazado_NoDescuentaStockYMarcaRechazado()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaRechaza()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 2 } }
        });

        pedido.Estado.Should().Be(EstadoPedido.Rechazado);
        pedido.ReferenciaPago.Should().BeNull();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(10);
    }

    [Fact]
    public void TICK205_CobroAprobadoSinReferencia_NoDejaPedidoPagado()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaApruebaSinReferencia()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Estado.Should().Be(EstadoPedido.Pendiente);
        pedido.ReferenciaPago.Should().BeNull();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(10);
    }

    [Fact]
    public void TICK205_CobroAprobadoConReferencia_GuardaReferenciaYDescuentaStock()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 2 } }
        });

        pedido.Estado.Should().Be(EstadoPedido.Pagado);
        pedido.ReferenciaPago.Should().Be("TEST-REF");
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(8);
    }

    // ====================================================================
    // TICK-206 — El buscador no debe ser vulnerable a inyección SQL
    // (usa SQLite real en memoria porque el repo usa consultas sobre BD real)
    // ====================================================================
    [Fact]
    public void TICK206_Buscador_NoPermiteInyeccionNiRompeConComilla()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(conn).Options;
        using var db = new TiendaDbContext(options);
        db.Database.EnsureCreated();
        db.Productos.Add(new Producto { Nombre = "Mouse", Precio = 10m, Stock = 1, Activo = true });
        db.SaveChanges();

        var repo = new ProductoRepository(db);

        // (a) un término con comilla no debe romper la consulta (bug actual: SqliteException)
        var conComilla = () => repo.BuscarPorNombre("x'");
        conComilla.Should().NotThrow();

        // (b) un payload de inyección no debe devolver todo el catálogo (bug actual: lo devuelve)
        repo.BuscarPorNombre("' OR 1=1 --").Should().BeEmpty();
    }

    [Fact]
    public void TICK206_Buscador_EncuentraProductosSinAcentosYIgnoraInactivos()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(conn).Options;
        using var db = new TiendaDbContext(options);
        db.Database.EnsureCreated();
        db.Productos.AddRange(
            new Producto { Nombre = "Audífonos Bluetooth", Precio = 25m, Stock = 5, Activo = true },
            new Producto { Nombre = "Teclado Mecánico", Precio = 49.90m, Stock = 3, Activo = true },
            new Producto { Nombre = "Audífonos Descontinuados", Precio = 15m, Stock = 0, Activo = false }
        );
        db.SaveChanges();

        var repo = new ProductoRepository(db);

        repo.BuscarPorNombre("audifonos").Should().ContainSingle(p => p.Nombre == "Audífonos Bluetooth");
        repo.BuscarPorNombre("AUDÍFONOS").Should().ContainSingle(p => p.Nombre == "Audífonos Bluetooth");
        repo.BuscarPorNombre("mecanico").Should().ContainSingle(p => p.Nombre == "Teclado Mecánico");
    }

    // ====================================================================
    // PARTE 4 — Tope máximo de descuento ($15.00) por cupón con constancia
    // ====================================================================
    [Fact]
    public void Parte4_CuponQueSuperaTope_Aplica15DolaresYDejaConstancia()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 4, Nombre = "Monitor 24\"", Precio = 200m, Stock = 5, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1,
            Codigo = "BIENVENIDA10",
            PorcentajeDescuento = 10m, // 10% de 200 = 20.00 > tope 15.00
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30),
            Activo = true
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 4, Cantidad = 1 } }
        });

        // subtotal 200 · descuento topeado 15 · base 185 · IVA 185*0.13 = 24.05 · total 209.05
        pedido.Subtotal.Should().Be(200.00m);
        pedido.Descuento.Should().Be(15.00m);
        pedido.Impuesto.Should().Be(24.05m);
        pedido.Total.Should().Be(209.05m);
        pedido.TopeDescuentoAplicado.Should().BeTrue();
        pedido.ObservacionDescuento.Should().Contain("$15.00").And.Contain("$20.00").And.Contain("BIENVENIDA10");
    }

    [Fact]
    public void Parte4_CuponIgualOInferiorAlTope_NoActivaConstanciaDeTope()
    {
        var exacto = PedidoService.CalcularDescuento(150m, 10m);
        exacto.DescuentoAplicado.Should().Be(15.00m);
        exacto.DescuentoCalculado.Should().Be(15.00m);
        exacto.TopeAplicado.Should().BeFalse();

        var menor = PedidoService.CalcularDescuento(100m, 10m);
        menor.DescuentoAplicado.Should().Be(10.00m);
        menor.TopeAplicado.Should().BeFalse();

        var mayor = PedidoService.CalcularDescuento(180m, 50m);
        mayor.DescuentoAplicado.Should().Be(15.00m);
        mayor.DescuentoCalculado.Should().Be(90.00m);
        mayor.TopeAplicado.Should().BeTrue();
    }

    // ---------- pasarelas de prueba ----------

    private sealed class PasarelaAprueba : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => new() { Aprobado = true, Referencia = "TEST-REF" };
    }

    private sealed class PasarelaCae : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => throw new TimeoutException("Proveedor de pago caído (simulado).");
    }

    private sealed class PasarelaRechaza : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => new() { Aprobado = false, MotivoRechazo = "Fondos insuficientes" };
    }

    private sealed class PasarelaApruebaSinReferencia : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => new() { Aprobado = true, Referencia = null };
    }

    private sealed class RelojFijoProvider : TimeProvider
    {
        private readonly DateTimeOffset _ahoraUtc;
        public RelojFijoProvider(DateTimeOffset ahoraUtc) => _ahoraUtc = ahoraUtc;
        public override DateTimeOffset GetUtcNow() => _ahoraUtc;
    }

    private sealed class ContadorConsultasInterceptor : DbCommandInterceptor
    {
        public int ComandosEjecutados { get; private set; }
        public void Reiniciar() => ComandosEjecutados = 0;

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            ComandosEjecutados++;
            return base.ReaderExecuting(command, eventData, result);
        }
    }
}
