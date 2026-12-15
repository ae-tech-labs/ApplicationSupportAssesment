using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;

namespace MercadoVerde.Infrastructure.Data;

public class TiendaDbContext : DbContext, ITiendaDbContext
{
    private static readonly object _inMemoryStockLock = new();

    public TiendaDbContext(DbContextOptions<TiendaDbContext> options) : base(options) { }

    public DbSet<Producto> Productos => Set<Producto>();
    public DbSet<Cliente> Clientes => Set<Cliente>();
    public DbSet<Cupon> Cupones => Set<Cupon>();
    public DbSet<Pedido> Pedidos => Set<Pedido>();
    public DbSet<LineaPedido> LineasPedido => Set<LineaPedido>();

    public int DescontarStockAtomico(int productoId, int cantidad)
    {
        if (Database.IsRelational())
        {
            // UPDATE condicional atómico en BD: evita condiciones de carrera (check-then-act)
            // y garantiza que el stock nunca baje de cero bajo concurrencia.
            var filasAfectadas = Productos
                .Where(p => p.Id == productoId && p.Stock >= cantidad)
                .ExecuteUpdate(s => s.SetProperty(p => p.Stock, p => p.Stock - cantidad));

            if (filasAfectadas > 0)
            {
                var tracked = Productos.Local.FirstOrDefault(p => p.Id == productoId);
                if (tracked != null)
                    Entry(tracked).Reload();
            }

            return filasAfectadas;
        }

        // Respaldo sincronizado para proveedores no relacionales (p. ej. InMemory en tests).
        lock (_inMemoryStockLock)
        {
            var producto = Productos.FirstOrDefault(p => p.Id == productoId);
            if (producto == null || producto.Stock < cantidad)
                return 0;

            producto.Stock -= cantidad;
            SaveChanges();
            return 1;
        }
    }

    public IDbContextTransaction? IniciarTransaccionSiAplica()
    {
        if (!Database.IsRelational() || Database.CurrentTransaction != null)
            return null;

        return Database.BeginTransaction();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Producto>(entity =>
        {
            entity.Property(p => p.Precio).HasColumnType("decimal(18,2)");
            entity.ToTable(t => t.HasCheckConstraint("CK_Productos_Stock_NoNegativo", "\"Stock\" >= 0"));
        });
        modelBuilder.Entity<Pedido>(entity =>
        {
            entity.Property(p => p.Subtotal).HasColumnType("decimal(18,2)");
            entity.Property(p => p.Descuento).HasColumnType("decimal(18,2)");
            entity.Property(p => p.Impuesto).HasColumnType("decimal(18,2)");
            entity.Property(p => p.Total).HasColumnType("decimal(18,2)");
            entity.HasIndex(p => p.FechaUtc).HasDatabaseName("IX_Pedidos_FechaUtc");
        });
        modelBuilder.Entity<LineaPedido>()
            .Property(l => l.PrecioUnitario)
            .HasColumnType("decimal(18,2)");
        base.OnModelCreating(modelBuilder);
    }
}
