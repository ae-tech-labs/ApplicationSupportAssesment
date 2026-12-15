using System.Linq;
using Microsoft.EntityFrameworkCore;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;

namespace MercadoVerde.Infrastructure.Data;

public class ProductoRepository : IProductoRepository
{
    private readonly TiendaDbContext _db;

    public ProductoRepository(TiendaDbContext db)
    {
        _db = db;
    }

    // Búsqueda de productos por nombre para el catálogo público.
    // Consulta parametrizada mediante EF Core (previene inyección SQL) e insensible
    // a mayúsculas y tildes comunes en español (compatible con PostgreSQL y SQLite).
    public List<Producto> BuscarPorNombre(string termino)
    {
        var filtro = NormalizarTexto(termino);

        return _db.Productos
            .AsNoTracking()
            .Where(p => p.Activo &&
                p.Nombre.ToLower()
                    .Replace("á", "a").Replace("Á", "a")
                    .Replace("é", "e").Replace("É", "e")
                    .Replace("í", "i").Replace("Í", "i")
                    .Replace("ó", "o").Replace("Ó", "o")
                    .Replace("ú", "u").Replace("Ú", "u")
                    .Replace("ü", "u").Replace("Ü", "u")
                    .Contains(filtro))
            .ToList();
    }

    private static string NormalizarTexto(string? texto)
    {
        if (string.IsNullOrEmpty(texto))
            return string.Empty;

        return texto.ToLowerInvariant()
            .Replace("á", "a")
            .Replace("é", "e")
            .Replace("í", "i")
            .Replace("ó", "o")
            .Replace("ú", "u")
            .Replace("ü", "u");
    }

    public Producto? ObtenerPorId(int id) => _db.Productos.FirstOrDefault(p => p.Id == id);
}
