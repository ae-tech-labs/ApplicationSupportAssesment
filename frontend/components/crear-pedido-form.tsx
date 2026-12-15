"use client";

import { useRef, useState } from "react";
import { Plus, Trash2 } from "lucide-react";

import { crearPedido, formatearErrorApi } from "@/lib/api";
import {
  calcularResumenEstimado,
  calcularSubtotalLinea,
  formatearMoneda,
  TOPE_MAXIMO_DESCUENTO,
} from "@/lib/money";
import type { Pedido } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Badge } from "@/components/ui/badge";
import { Separator } from "@/components/ui/separator";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";

interface LineaForm {
  id: number;
  productoId: number;
  cantidad: string;
  precioUnitario: number;
}

// Precios de referencia del catálogo sembrado (ver SeedData).
const CATALOGO: Record<number, { nombre: string; precio: number }> = {
  1: { nombre: "Audífonos Bluetooth", precio: 25.0 },
  2: { nombre: "Teclado Mecánico", precio: 49.9 },
  3: { nombre: "Mouse Inalámbrico", precio: 15.5 },
  4: { nombre: 'Monitor 24"', precio: 180.0 },
};

function parseEnteroPositivo(valor: string): number | null {
  const limpio = valor.trim();
  if (!/^[1-9]\d*$/.test(limpio)) return null;
  const numero = Number(limpio);
  return Number.isSafeInteger(numero) && numero >= 1 ? numero : null;
}

function parsePorcentajeValido(valor: string): number | null {
  const limpio = valor.trim();
  if (limpio === "") return 0;
  const numero = Number(limpio);
  if (!Number.isFinite(numero) || numero < 0 || numero > 100) return null;
  return numero;
}

export function CrearPedidoForm() {
  const [clienteId, setClienteId] = useState("1");
  const [codigoCupon, setCodigoCupon] = useState("");
  const [porcentajeCupon, setPorcentajeCupon] = useState("0");
  const [lineas, setLineas] = useState<LineaForm[]>([
    { id: 1, productoId: 2, cantidad: "1", precioUnitario: 49.9 },
  ]);
  const [pedido, setPedido] = useState<Pedido | null>(null);
  const [errorApi, setErrorApi] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);
  const enviandoRef = useRef(false);
  const nextLineaIdRef = useRef(2);

  function agregarLinea() {
    const id = nextLineaIdRef.current++;
    setLineas((prev) => [
      ...prev,
      { id, productoId: 1, cantidad: "1", precioUnitario: 25.0 },
    ]);
  }

  function eliminarLinea(id: number) {
    setLineas((prev) => prev.filter((l) => l.id !== id));
  }

  function actualizarProductoLinea(id: number, productoId: number) {
    setLineas((prev) =>
      prev.map((l) =>
        l.id === id
          ? {
              ...l,
              productoId,
              precioUnitario: CATALOGO[productoId]?.precio ?? 0,
            }
          : l
      )
    );
  }

  function actualizarCantidadLinea(id: number, cantidad: string) {
    setLineas((prev) =>
      prev.map((l) => (l.id === id ? { ...l, cantidad } : l))
    );
  }

  const clienteIdValido = parseEnteroPositivo(clienteId);
  const porcentajeValido = parsePorcentajeValido(porcentajeCupon);
  const hayLineas = lineas.length > 0;
  const todasCantidadesValidas =
    hayLineas && lineas.every((l) => parseEnteroPositivo(l.cantidad) !== null);

  const erroresValidacion: string[] = [];
  if (clienteIdValido === null) {
    erroresValidacion.push("Ingresa un ID de cliente entero positivo.");
  }
  if (!hayLineas) {
    erroresValidacion.push("Agrega al menos una línea al pedido.");
  } else if (!todasCantidadesValidas) {
    erroresValidacion.push(
      "Todas las líneas deben tener una cantidad entera mayor o igual a 1."
    );
  }
  if (porcentajeValido === null) {
    erroresValidacion.push(
      "El porcentaje de descuento estimado debe estar entre 0 y 100."
    );
  }

  const formularioValido = erroresValidacion.length === 0;

  const resumenEstimado = calcularResumenEstimado(
    lineas.map((l) => ({
      precioUnitario: l.precioUnitario,
      cantidad: parseEnteroPositivo(l.cantidad) ?? 0,
    })),
    porcentajeValido ?? 0
  );

  async function enviar() {
    if (!formularioValido || clienteIdValido === null) return;
    if (enviandoRef.current) return;
    enviandoRef.current = true;
    setEnviando(true);
    setErrorApi(null);
    try {
      const creado = await crearPedido({
        ClienteId: clienteIdValido,
        CodigoCupon: codigoCupon.trim() || null,
        Lineas: lineas.map((l) => ({
          ProductoId: l.productoId,
          Cantidad: parseEnteroPositivo(l.cantidad) ?? 1,
        })),
      });
      setPedido(creado);
    } catch (err) {
      setPedido(null);
      setErrorApi(formatearErrorApi(err));
    } finally {
      enviandoRef.current = false;
      setEnviando(false);
    }
  }

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_360px]">
      <Card>
        <CardHeader>
          <CardTitle>Crear pedido</CardTitle>
          <CardDescription>
            Registra un pedido a nombre de un cliente. Cobra y descuenta stock
            igual que el flujo real de la tienda.
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-6">
          <div className="grid gap-4 sm:grid-cols-2">
            <div className="space-y-2">
              <Label htmlFor="clienteId">Cliente (ID)</Label>
              <Input
                id="clienteId"
                type="number"
                min={1}
                step={1}
                inputMode="numeric"
                aria-invalid={clienteIdValido === null}
                value={clienteId}
                onChange={(e) => setClienteId(e.target.value)}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="cupon">Código de cupón (opcional)</Label>
              <Input
                id="cupon"
                placeholder="Ej. BIENVENIDA10"
                value={codigoCupon}
                onChange={(e) => setCodigoCupon(e.target.value)}
              />
            </div>
          </div>

          <Separator />

          <div className="space-y-3">
            <div className="flex items-center justify-between">
              <Label>Líneas del pedido</Label>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={agregarLinea}
              >
                <Plus className="mr-1 h-4 w-4" /> Agregar línea
              </Button>
            </div>

            {lineas.map((linea, index) => {
              const cantidadNum = parseEnteroPositivo(linea.cantidad);
              const cantidadInvalida = cantidadNum === null;
              return (
                <div key={linea.id} className="flex items-end gap-3">
                  <div className="flex-1 space-y-1">
                    <Label
                      htmlFor={`producto-${linea.id}`}
                      className="text-xs text-muted-foreground"
                    >
                      Producto
                    </Label>
                    <select
                      id={`producto-${linea.id}`}
                      className="flex h-10 w-full rounded-md border border-input bg-background px-3 py-2 text-sm"
                      value={linea.productoId}
                      onChange={(e) =>
                        actualizarProductoLinea(
                          linea.id,
                          Number(e.target.value)
                        )
                      }
                    >
                      {Object.entries(CATALOGO).map(([id, info]) => (
                        <option key={id} value={id}>
                          {info.nombre}
                        </option>
                      ))}
                    </select>
                  </div>
                  <div className="w-24 space-y-1">
                    <Label
                      htmlFor={`cantidad-${linea.id}`}
                      className="text-xs text-muted-foreground"
                    >
                      Cantidad
                    </Label>
                    <Input
                      id={`cantidad-${linea.id}`}
                      type="number"
                      min={1}
                      step={1}
                      inputMode="numeric"
                      aria-invalid={cantidadInvalida}
                      className={
                        cantidadInvalida
                          ? "border-destructive focus-visible:ring-destructive"
                          : undefined
                      }
                      value={linea.cantidad}
                      onChange={(e) =>
                        actualizarCantidadLinea(linea.id, e.target.value)
                      }
                    />
                  </div>
                  <div className="w-28 pb-2 text-right text-sm font-medium tabular-nums">
                    {formatearMoneda(
                      calcularSubtotalLinea(
                        linea.precioUnitario,
                        cantidadNum ?? 0
                      )
                    )}
                  </div>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    disabled={lineas.length <= 1}
                    aria-label={`Eliminar línea ${index + 1}`}
                    onClick={() => eliminarLinea(linea.id)}
                  >
                    <Trash2 className="h-4 w-4 text-destructive" />
                  </Button>
                </div>
              );
            })}
          </div>

          <Separator />

          <div className="grid gap-4 sm:grid-cols-2">
            <div className="space-y-2">
              <Label htmlFor="porcentaje">
                % de descuento del cupón (para estimar)
              </Label>
              <Input
                id="porcentaje"
                type="number"
                min={0}
                max={100}
                step={1}
                aria-invalid={porcentajeValido === null}
                value={porcentajeCupon}
                onChange={(e) => setPorcentajeCupon(e.target.value)}
              />
            </div>
          </div>

          {!formularioValido && (
            <div
              role="alert"
              className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive"
            >
              {erroresValidacion.map((err) => (
                <p key={err}>{err}</p>
              ))}
            </div>
          )}

          {errorApi && (
            <div
              role="alert"
              className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive"
            >
              {errorApi}
            </div>
          )}

          <Button
            type="button"
            onClick={enviar}
            disabled={enviando || !formularioValido}
            aria-busy={enviando}
          >
            {enviando ? "Confirmando y cobrando…" : "Confirmar y cobrar pedido"}
          </Button>
        </CardContent>
      </Card>

      <div className="space-y-6">
        <Card>
          <CardHeader>
            <CardTitle className="text-lg">Estimado del panel</CardTitle>
            <CardDescription>
              Cálculo local para confirmar el monto con el cliente.
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-2 text-sm">
            <Row
              label="Subtotal"
              value={formatearMoneda(resumenEstimado.subtotal)}
            />
            <Row
              label="Descuento"
              value={formatearMoneda(resumenEstimado.descuento)}
            />
            {resumenEstimado.topeAplicado && (
              <p className="text-xs text-amber-600">
                Tope máximo de {formatearMoneda(TOPE_MAXIMO_DESCUENTO)} aplicado
                (calculado: {formatearMoneda(resumenEstimado.descuentoCalculado)}).
              </p>
            )}
            <Row
              label="Impuesto (13%)"
              value={formatearMoneda(resumenEstimado.impuesto)}
            />
            <Separator />
            <div className="flex items-center justify-between pt-1 text-lg font-semibold">
              <span>Total estimado</span>
              <span>{formatearMoneda(resumenEstimado.total)}</span>
            </div>
          </CardContent>
        </Card>

        {pedido && (
          <Card>
            <CardHeader>
              <CardTitle className="text-lg">Pedido #{pedido.Id}</CardTitle>
              <CardDescription>Respuesta de la API.</CardDescription>
            </CardHeader>
            <CardContent className="space-y-2 text-sm">
              <Row label="Subtotal" value={formatearMoneda(pedido.Subtotal)} />
              <Row label="Descuento" value={formatearMoneda(pedido.Descuento)} />
              {pedido.ObservacionDescuento && (
                <p className="text-xs text-amber-600">
                  {pedido.ObservacionDescuento}
                </p>
              )}
              <Row label="Impuesto" value={formatearMoneda(pedido.Impuesto)} />
              <Separator />
              <Row
                label="Total cobrado"
                value={formatearMoneda(pedido.Total)}
                bold
              />
              {pedido.ReferenciaPago && (
                <Row label="Referencia" value={pedido.ReferenciaPago} />
              )}
              <div className="pt-2">
                <Badge
                  variant={
                    pedido.Estado === "Pagado" || pedido.Estado === 1
                      ? "success"
                      : "warning"
                  }
                >
                  {formatearEstadoPedido(pedido.Estado)}
                </Badge>
              </div>
            </CardContent>
          </Card>
        )}
      </div>
    </div>
  );
}

function formatearEstadoPedido(estado: Pedido["Estado"]): string {
  switch (estado) {
    case 0:
    case "Pendiente":
      return "Pendiente";
    case 1:
    case "Pagado":
      return "Pagado";
    case 2:
    case "Rechazado":
      return "Rechazado";
    case 3:
    case "Cancelado":
      return "Cancelado";
    default:
      return String(estado);
  }
}

function Row({
  label,
  value,
  bold,
}: {
  label: string;
  value: string;
  bold?: boolean;
}) {
  return (
    <div
      className={`flex items-center justify-between ${
        bold ? "font-semibold" : ""
      }`}
    >
      <span className="text-muted-foreground">{label}</span>
      <span>{value}</span>
    </div>
  );
}
