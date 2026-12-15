using Microsoft.AspNetCore.Mvc;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Application.Services;

namespace MercadoVerde.WebApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProductosController : ControllerBase
{
    private readonly IProductoRepository _repo;
    public ProductosController(IProductoRepository repo) => _repo = repo;

    // GET /api/productos/buscar?termino=mouse
    [HttpGet("buscar")]
    public IActionResult Buscar([FromQuery] string? termino)
    {
        var resultado = _repo.BuscarPorNombre(termino ?? string.Empty);
        return Ok(resultado);
    }
}

[ApiController]
[Route("api/[controller]")]
public class PedidosController : ControllerBase
{
    private readonly PedidoService _pedidos;
    public PedidosController(PedidoService pedidos) => _pedidos = pedidos;

    // POST /api/pedidos
    [HttpPost]
    public IActionResult Crear([FromBody] CrearPedidoDto dto)
    {
        try
        {
            var pedido = _pedidos.CrearPedido(dto);
            return Ok(pedido);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Stock insuficiente", StringComparison.OrdinalIgnoreCase))
        {
            return Problem(
                title: "Stock insuficiente",
                detail: ex.Message,
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(
                title: "Solicitud de pedido inválida",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (ArgumentException ex)
        {
            return Problem(
                title: "Solicitud de pedido inválida",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }
}

[ApiController]
[Route("api/[controller]")]
public class ReportesController : ControllerBase
{
    private readonly ReporteService _reportes;
    public ReportesController(ReporteService reportes) => _reportes = reportes;

    // GET /api/reportes/ventas?desde=2025-01-01&hasta=2025-12-31
    [HttpGet("ventas")]
    public IActionResult Ventas([FromQuery] DateTime desde, [FromQuery] DateTime hasta)
    {
        try
        {
            return Ok(_reportes.GenerarReporteVentas(desde, hasta));
        }
        catch (ArgumentException ex)
        {
            return Problem(
                title: "Rango de fechas inválido",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }
}
