using System.Linq;
using Microsoft.EntityFrameworkCore;
using MercadoVerde.Application.Abstractions;

namespace MercadoVerde.Application.Services;

public class InventarioService
{
    private readonly ITiendaDbContext _db;

    public InventarioService(ITiendaDbContext db)
    {
        _db = db;
    }

    // Descuenta 'cantidad' unidades del stock del producto de forma atómica.
    // Este método es invocado al confirmar cada pedido.
    public void DescontarStock(int productoId, int cantidad)
    {
        if (cantidad <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(cantidad),
                "La cantidad a descontar debe ser mayor que cero.");

        var filasAfectadas = _db.DescontarStockAtomico(productoId, cantidad);
        if (filasAfectadas > 0)
            return;

        var producto = _db.Productos.AsNoTracking().FirstOrDefault(p => p.Id == productoId);
        if (producto == null)
            throw new InvalidOperationException($"Producto {productoId} no existe.");

        throw new InvalidOperationException(
            $"Stock insuficiente para el producto {producto.Nombre}.");
    }
}
