using System.Linq;
using Microsoft.EntityFrameworkCore;
using MercadoVerde.Application.Abstractions;

namespace MercadoVerde.Application.Services;

public class ReporteService
{
    private readonly ITiendaDbContext _db;

    public ReporteService(ITiendaDbContext db)
    {
        _db = db;
    }

    public class FilaReporte
    {
        public int PedidoId { get; set; }
        public string Cliente { get; set; } = string.Empty;
        public int CantidadArticulos { get; set; }
        public decimal Total { get; set; }
    }

    // Genera el reporte de ventas de un rango de fechas en una única consulta proyectada
    // sin tracking (evita el problema N+1 sobre cientos de miles de filas).
    public List<FilaReporte> GenerarReporteVentas(DateTime desdeUtc, DateTime hastaUtc)
    {
        if (desdeUtc > hastaUtc)
            throw new ArgumentException("La fecha 'desde' no puede ser posterior a 'hasta'.");

        return _db.Pedidos
            .AsNoTracking()
            .Where(p => p.FechaUtc >= desdeUtc && p.FechaUtc <= hastaUtc)
            .OrderByDescending(p => p.FechaUtc)
            .ThenByDescending(p => p.Id)
            .Select(p => new FilaReporte
            {
                PedidoId = p.Id,
                Cliente = p.Cliente != null ? p.Cliente.Nombre : "(desconocido)",
                CantidadArticulos = p.Lineas.Sum(l => (int?)l.Cantidad) ?? 0,
                Total = p.Total
            })
            .ToList();
    }
}
