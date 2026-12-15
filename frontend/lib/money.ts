// Utilidades de dinero para el panel de soporte.
//
// Alineado al centavo con PedidoService en el backend:
// - Redondeo a 2 decimales (half away from zero, equivalente a MidpointRounding.AwayFromZero)
// - Tope máximo de descuento por pedido de $15.00
// - IVA 13% calculado sobre la base imponible (subtotal - descuento)

export const TASA_IMPUESTO = 0.13;
export const TOPE_MAXIMO_DESCUENTO = 15.0;

const formateadorUsd = new Intl.NumberFormat("en-US", {
  style: "currency",
  currency: "USD",
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
});

export interface LineaResumen {
  precioUnitario: number;
  cantidad: number;
}

export interface ResumenEstimado {
  subtotal: number;
  descuento: number;
  descuentoCalculado: number;
  topeAplicado: boolean;
  impuesto: number;
  total: number;
}

export function redondearMoneda(valor: number): number {
  if (!Number.isFinite(valor)) return 0;
  const signo = valor < 0 ? -1 : 1;
  const centavos = Math.floor(Math.abs(valor) * 100 + 0.5 + 1e-9);
  const resultado = (signo * centavos) / 100;
  return Object.is(resultado, -0) ? 0 : resultado;
}

export function calcularSubtotalLinea(
  precioUnitario: number,
  cantidad: number
): number {
  if (!Number.isFinite(precioUnitario) || !Number.isFinite(cantidad) || cantidad <= 0) {
    return 0;
  }
  return redondearMoneda(precioUnitario * cantidad);
}

// Calcula el subtotal del pedido sumando línea por línea y redondeando al centavo.
export function calcularSubtotal(lineas: LineaResumen[]): number {
  let subtotal = 0;
  for (const l of lineas) {
    if (!Number.isFinite(l.precioUnitario) || !Number.isFinite(l.cantidad) || l.cantidad <= 0) {
      continue;
    }
    subtotal += l.precioUnitario * l.cantidad;
  }
  return redondearMoneda(subtotal);
}

// Calcula el desglose completo del pedido exactamente igual que el backend.
export function calcularResumenEstimado(
  lineas: LineaResumen[],
  porcentajeCupon: number
): ResumenEstimado {
  const subtotal = calcularSubtotal(lineas);
  const pct = Number.isFinite(porcentajeCupon) && porcentajeCupon > 0 ? porcentajeCupon : 0;

  let descuentoCalculado = 0;
  let descuento = 0;
  let topeAplicado = false;

  if (subtotal > 0 && pct > 0) {
    descuentoCalculado = redondearMoneda(subtotal * (pct / 100));
    topeAplicado = descuentoCalculado > TOPE_MAXIMO_DESCUENTO;
    descuento = topeAplicado ? TOPE_MAXIMO_DESCUENTO : descuentoCalculado;
    if (descuento > subtotal) {
      descuento = subtotal;
    }
  }

  const baseImponible = redondearMoneda(subtotal - descuento);
  const impuesto = redondearMoneda(baseImponible * TASA_IMPUESTO);
  const total = redondearMoneda(baseImponible + impuesto);

  return {
    subtotal,
    descuento,
    descuentoCalculado,
    topeAplicado,
    impuesto,
    total,
  };
}

// Calcula el total estimado a cobrar.
export function calcularTotalEstimado(
  lineas: LineaResumen[],
  porcentajeCupon: number
): number {
  return calcularResumenEstimado(lineas, porcentajeCupon).total;
}

// Formatea un monto en USD ($0.00) evitando NaN o -0.00.
export function formatearMoneda(monto: number): string {
  const seguro = redondearMoneda(monto);
  return formateadorUsd.format(seguro);
}
