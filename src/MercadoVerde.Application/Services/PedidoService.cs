using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Domain;

namespace MercadoVerde.Application.Services;

public readonly record struct ResultadoDescuento(
    decimal DescuentoAplicado,
    decimal DescuentoCalculado,
    bool TopeAplicado);

public class PedidoService
{
    private const decimal TasaImpuesto = 0.13m; // IVA 13%
    public const decimal TopeMaximoDescuento = 15.00m;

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
        ArgumentNullException.ThrowIfNull(dto);

        if (dto.Lineas == null || dto.Lineas.Count == 0)
            throw new InvalidOperationException("El pedido debe incluir al menos una línea.");

        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == dto.ClienteId);
        if (cliente == null)
            throw new InvalidOperationException("Cliente no encontrado.");

        var ahoraUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var pedido = new Pedido
        {
            ClienteId = cliente.Id,
            FechaUtc = ahoraUtc,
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
            if (!producto.Activo)
                throw new InvalidOperationException($"El producto {producto.Nombre} no está disponible.");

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
            var codigoNormalizado = dto.CodigoCupon.Trim();
            var codigoLower = codigoNormalizado.ToLower();
            var cupon = _db.Cupones.FirstOrDefault(c => c.Codigo.ToLower() == codigoLower);

            if (cupon == null)
            {
                _logger.LogWarning(
                    "Cupón '{CodigoCupon}' no existe en el catálogo (cliente={ClienteId}); el pedido continúa sin descuento.",
                    codigoNormalizado, cliente.Id);
            }
            else if (!cupon.Activo || cupon.FechaExpiracionUtc < ahoraUtc)
            {
                _logger.LogInformation(
                    "Cupón '{CodigoCupon}' no vigente o inactivo (activo={Activo}, expiraUtc={ExpiraUtc}, ahoraUtc={AhoraUtc}); el pedido continúa sin descuento.",
                    cupon.Codigo, cupon.Activo, cupon.FechaExpiracionUtc, ahoraUtc);
            }
            else
            {
                pedido.CodigoCupon = cupon.Codigo;
                var resultadoDescuento = CalcularDescuento(subtotal, cupon.PorcentajeDescuento);
                descuento = resultadoDescuento.DescuentoAplicado;

                if (resultadoDescuento.TopeAplicado)
                {
                    pedido.TopeDescuentoAplicado = true;
                    pedido.ObservacionDescuento = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "Tope máximo de descuento (${0:0.00}) aplicado sobre cupón '{1}' (descuento calculado: ${2:0.00}).",
                        TopeMaximoDescuento,
                        cupon.Codigo,
                        resultadoDescuento.DescuentoCalculado);

                    _logger.LogInformation(
                        "Tope de descuento aplicado: cliente={ClienteId} cupon={CodigoCupon} subtotal={Subtotal} descuentoCalculado={DescuentoCalculado} descuentoAplicado={DescuentoAplicado} tope={TopeMaximo}",
                        cliente.Id,
                        cupon.Codigo,
                        subtotal,
                        resultadoDescuento.DescuentoCalculado,
                        descuento,
                        TopeMaximoDescuento);
                }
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

    /// <summary>
    /// Calcula el descuento por cupón redondeado al centavo, aplicando el tope máximo
    /// permitido por pedido (<see cref="TopeMaximoDescuento"/>) sin exceder el subtotal.
    /// </summary>
    public static ResultadoDescuento CalcularDescuento(decimal subtotal, decimal porcentajeDescuento)
    {
        if (subtotal <= 0m || porcentajeDescuento <= 0m)
            return new ResultadoDescuento(0m, 0m, false);

        var calculado = Math.Round(
            subtotal * (porcentajeDescuento / 100m),
            2,
            MidpointRounding.AwayFromZero);

        var topeAplicado = calculado > TopeMaximoDescuento;
        var aplicado = topeAplicado ? TopeMaximoDescuento : calculado;

        if (aplicado > subtotal)
            aplicado = subtotal;

        return new ResultadoDescuento(aplicado, calculado, topeAplicado);
    }

    // Envía el comprobante por correo. El email del cliente puede no estar registrado.
    public string GenerarLineaComprobante(Pedido pedido)
    {
        ArgumentNullException.ThrowIfNull(pedido);

        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == pedido.ClienteId);
        if (cliente == null)
        {
            _logger.LogWarning(
                "No se encontró el cliente {ClienteId} al generar comprobante del pedido {PedidoId}.",
                pedido.ClienteId, pedido.Id);
            return $"Comprobante para (cliente desconocido) - Total: {pedido.Total:C}";
        }

        if (string.IsNullOrWhiteSpace(cliente.Email))
        {
            _logger.LogInformation(
                "Cliente {ClienteId} ({Nombre}) no tiene email registrado; se omite el envío por correo.",
                cliente.Id, cliente.Nombre);
            return $"Comprobante para {cliente.Nombre} (sin email) - Total: {pedido.Total:C}";
        }

        return $"Comprobante para {cliente.Email.Trim().ToUpperInvariant()} - Total: {pedido.Total:C}";
    }
}
