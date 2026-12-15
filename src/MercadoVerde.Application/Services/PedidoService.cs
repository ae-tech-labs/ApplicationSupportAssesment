using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Domain;

namespace MercadoVerde.Application.Services;

public class PedidoService
{
    private const decimal TasaImpuesto = 0.13m; // IVA 13%

    private readonly ITiendaDbContext _db;
    private readonly InventarioService _inventario;
    private readonly IPasarelaPagoService _pasarela;
    private readonly ILogger<PedidoService> _logger;
    private readonly TimeProvider _timeProvider;

    public PedidoService(
        ITiendaDbContext db,
        InventarioService inventario,
        IPasarelaPagoService pasarela,
        ILogger<PedidoService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _inventario = inventario;
        _pasarela = pasarela;
        _logger = logger ?? NullLogger<PedidoService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Pedido CrearPedido(CrearPedidoDto dto)
    {
        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == dto.ClienteId);
        if (cliente == null)
            throw new InvalidOperationException("Cliente no encontrado.");

        var ahoraUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var pedido = new Pedido
        {
            ClienteId = cliente.Id,
            FechaUtc = ahoraUtc,
            CodigoCupon = dto.CodigoCupon,
            Estado = EstadoPedido.Pendiente
        };

        // 1) Construir líneas y subtotal
        decimal subtotal = 0m;
        var cantidadesPorProducto = new Dictionary<int, (Producto Producto, int CantidadTotal)>();
        foreach (var l in dto.Lineas)
        {
            if (l.Cantidad <= 0)
                throw new InvalidOperationException($"Cantidad inválida ({l.Cantidad}) para el producto {l.ProductoId}.");

            var producto = _db.Productos.FirstOrDefault(p => p.Id == l.ProductoId);
            if (producto == null)
                throw new InvalidOperationException($"Producto {l.ProductoId} no existe.");

            if (cantidadesPorProducto.TryGetValue(producto.Id, out var acumulado))
                cantidadesPorProducto[producto.Id] = (producto, acumulado.CantidadTotal + l.Cantidad);
            else
                cantidadesPorProducto[producto.Id] = (producto, l.Cantidad);

            var linea = new LineaPedido
            {
                ProductoId = producto.Id,
                Cantidad = l.Cantidad,
                PrecioUnitario = producto.Precio
            };
            pedido.Lineas.Add(linea);
            subtotal += producto.Precio * l.Cantidad;
        }

        // Pre-validación de stock antes de intentar el cobro en pasarela
        foreach (var (_, item) in cantidadesPorProducto)
        {
            if (item.Producto.Stock < item.CantidadTotal)
                throw new InvalidOperationException(
                    $"Stock insuficiente para el producto {item.Producto.Nombre}.");
        }

        subtotal = Math.Round(subtotal, 2, MidpointRounding.AwayFromZero);

        // 2) Aplicar cupón (si viene)
        decimal descuento = 0m;
        if (!string.IsNullOrWhiteSpace(dto.CodigoCupon))
        {
            var cupon = _db.Cupones.FirstOrDefault(c => c.Codigo == dto.CodigoCupon);

            // Validar vigencia del cupón siempre en UTC (FechaExpiracionUtc está en UTC).
            if (cupon.FechaExpiracionUtc >= ahoraUtc && cupon.Activo)
            {
                descuento = Math.Round(
                    subtotal * (cupon.PorcentajeDescuento / 100m),
                    2,
                    MidpointRounding.AwayFromZero);
                if (descuento > subtotal)
                    descuento = subtotal;
            }
        }

        // 3) Calcular impuesto sobre base imponible (subtotal - descuento) y total al centavo
        decimal baseImponible = subtotal - descuento;
        decimal impuesto = Math.Round(baseImponible * TasaImpuesto, 2, MidpointRounding.AwayFromZero);
        decimal total = Math.Round(baseImponible + impuesto, 2, MidpointRounding.AwayFromZero);

        pedido.Subtotal = subtotal;
        pedido.Descuento = descuento;
        pedido.Impuesto = impuesto;
        pedido.Total = total;

        // 4) Cobrar con la pasarela de pago
        try
        {
            var resultado = _pasarela.Cobrar(total, $"Pedido cliente {cliente.Nombre}");
            if (resultado.Aprobado && !string.IsNullOrWhiteSpace(resultado.Referencia))
            {
                pedido.Estado = EstadoPedido.Pagado;
                pedido.ReferenciaPago = resultado.Referencia;
            }
            else if (resultado.Aprobado)
            {
                pedido.Estado = EstadoPedido.Pendiente;
                _logger.LogWarning(
                    "La pasarela aprobó el cobro para cliente {ClienteId} (monto {Monto}) sin devolver referencia; el pedido queda en estado {Estado}.",
                    cliente.Id, total, pedido.Estado);
            }
            else
            {
                pedido.Estado = EstadoPedido.Rechazado;
                _logger.LogInformation(
                    "Cobro rechazado por la pasarela para cliente {ClienteId} (monto {Monto}). Motivo: {Motivo}.",
                    cliente.Id, total, resultado.MotivoRechazo);
            }
        }
        catch (Exception ex)
        {
            // El cobro falló por indisponibilidad del proveedor: nunca marcar como Pagado.
            pedido.Estado = EstadoPedido.Pendiente;
            _logger.LogError(
                ex,
                "Error de comunicación con la pasarela de pago para cliente {ClienteId} (monto {Monto}). El pedido queda en estado {Estado}.",
                cliente.Id, total, pedido.Estado);
        }

        // 5) Descontar inventario, emitir comprobante y persistir atómicamente si el cobro fue confirmado
        if (pedido.Estado == EstadoPedido.Pagado)
        {
            using var tx = _db.IniciarTransaccionSiAplica();
            try
            {
                // Ordenar por ProductoId para prevenir deadlocks entre pedidos concurrentes.
                foreach (var item in cantidadesPorProducto.OrderBy(kvp => kvp.Key))
                    _inventario.DescontarStock(item.Key, item.Value.CantidadTotal);

                // 6) Generar el comprobante de confirmación que se envía por correo al cliente.
                GenerarLineaComprobante(pedido);

                // 7) Persistir el pedido
                _db.Pedidos.Add(pedido);
                _db.SaveChanges();

                tx?.Commit();
                return pedido;
            }
            catch (Exception ex)
            {
                tx?.Rollback();
                _logger.LogCritical(
                    ex,
                    "Fallo al confirmar inventario/persistencia tras cobro aprobado (ref={ReferenciaPago}, cliente={ClienteId}, monto={Monto}). Requiere revisión/reembolso.",
                    pedido.ReferenciaPago, cliente.Id, total);
                throw;
            }
        }

        // 7) Persistir el pedido no pagado (Pendiente / Rechazado)
        _db.Pedidos.Add(pedido);
        _db.SaveChanges();

        return pedido;
    }

    // Envía el comprobante por correo. El email del cliente puede no estar registrado.
    public string GenerarLineaComprobante(Pedido pedido)
    {
        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == pedido.ClienteId);
        return $"Comprobante para {cliente.Email.ToUpper()} - Total: {pedido.Total:C}";
    }
}
