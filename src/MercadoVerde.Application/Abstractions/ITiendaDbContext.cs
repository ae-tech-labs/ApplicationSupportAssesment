using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MercadoVerde.Domain;

namespace MercadoVerde.Application.Abstractions;

/// <summary>
/// Puerto de persistencia que expone los conjuntos de entidades de la tienda.
/// La implementación concreta (EF Core) vive en la capa de Infraestructura, de modo
/// que la capa de Aplicación no depende del proveedor de base de datos.
/// </summary>
public interface ITiendaDbContext
{
    DbSet<Producto> Productos { get; }
    DbSet<Cliente> Clientes { get; }
    DbSet<Cupon> Cupones { get; }
    DbSet<Pedido> Pedidos { get; }
    DbSet<LineaPedido> LineasPedido { get; }

    int SaveChanges();

    /// <summary>
    /// Descuenta de forma atómica <paramref name="cantidad"/> unidades del stock si hay
    /// disponibilidad. Devuelve el número de registros afectados (1 si se descontó, 0 si
    /// el producto no existe o no tiene stock suficiente).
    /// </summary>
    int DescontarStockAtomico(int productoId, int cantidad);

    /// <summary>
    /// Inicia una transacción de base de datos si el proveedor la soporta y no hay una activa.
    /// Devuelve <c>null</c> para proveedores no transaccionales (p. ej. InMemory en tests).
    /// </summary>
    IDbContextTransaction? IniciarTransaccionSiAplica();
}
