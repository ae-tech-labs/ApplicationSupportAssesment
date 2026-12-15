import type { CrearPedidoDto, FilaReporte, Pedido, Producto } from "./types";

// URL base de la API MercadoVerde.
// Configurable por entorno (NEXT_PUBLIC_API_BASE en .env.local); por defecto
// la API de .NET levanta en http://localhost:5080/swagger (ver README de la raíz).
const API_BASE = process.env.NEXT_PUBLIC_API_BASE ?? "http://localhost:5080";

export class ApiError extends Error {
  readonly status?: number;
  readonly correlationId?: string | null;

  constructor(
    message: string,
    status?: number,
    correlationId?: string | null
  ) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.correlationId = correlationId;
  }
}

export function esErrorAborto(err: unknown): boolean {
  return (
    typeof err === "object" &&
    err !== null &&
    "name" in err &&
    (err as { name?: string }).name === "AbortError"
  );
}

export function formatearErrorApi(err: unknown): string {
  if (err instanceof ApiError) {
    return err.correlationId
      ? `${err.message} (ID de rastreo: ${err.correlationId})`
      : err.message;
  }
  if (err instanceof Error && err.message) {
    return err.message;
  }
  return "Ocurrió un error inesperado al comunicarse con la API.";
}

async function peticionJson<T>(url: string, init?: RequestInit): Promise<T> {
  let res: Response;
  try {
    res = await fetch(url, init);
  } catch (err) {
    if (esErrorAborto(err)) {
      throw err;
    }
    throw new ApiError(
      "No se pudo conectar con la API de MercadoVerde. Verifica que el servicio esté disponible."
    );
  }

  const correlationId = res.headers.get("X-Correlation-Id");

  if (!res.ok) {
    let detalle = `La API respondió con error (HTTP ${res.status}).`;
    try {
      const texto = await res.text();
      if (texto) {
        const json = JSON.parse(texto) as {
          detail?: string;
          title?: string;
          error?: string;
        };
        detalle = json.detail || json.error || json.title || detalle;
      }
    } catch {
      // Cuerpo no JSON; conservar mensaje HTTP por código de estado.
    }
    throw new ApiError(detalle, res.status, correlationId);
  }

  try {
    return (await res.json()) as T;
  } catch {
    throw new ApiError(
      "La respuesta de la API no tiene un formato JSON válido.",
      res.status,
      correlationId
    );
  }
}

export async function buscarProductos(
  termino: string,
  options?: { signal?: AbortSignal }
): Promise<Producto[]> {
  const query = encodeURIComponent(termino);
  return peticionJson<Producto[]>(
    `${API_BASE}/api/productos/buscar?termino=${query}`,
    { signal: options?.signal }
  );
}

export async function crearPedido(dto: CrearPedidoDto): Promise<Pedido> {
  return peticionJson<Pedido>(`${API_BASE}/api/pedidos`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(dto),
  });
}

export async function obtenerReporteVentas(
  desde: string,
  hasta: string,
  options?: { signal?: AbortSignal }
): Promise<FilaReporte[]> {
  const params = new URLSearchParams({ desde, hasta });
  return peticionJson<FilaReporte[]>(
    `${API_BASE}/api/reportes/ventas?${params.toString()}`,
    { signal: options?.signal }
  );
}
