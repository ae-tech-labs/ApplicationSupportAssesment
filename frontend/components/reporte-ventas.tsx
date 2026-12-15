"use client";

import { useState } from "react";

import { formatearErrorApi, obtenerReporteVentas } from "@/lib/api";
import { formatearMoneda } from "@/lib/money";
import type { FilaReporte } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";

function obtenerFechaLocalIso(fecha = new Date()): string {
  const anio = fecha.getFullYear();
  const mes = String(fecha.getMonth() + 1).padStart(2, "0");
  const dia = String(fecha.getDate()).padStart(2, "0");
  return `${anio}-${mes}-${dia}`;
}

// Convierte una fecha calendario local (YYYY-MM-DD) al instante UTC exacto del
// inicio (00:00:00.000) o fin (23:59:59.999) del día en la zona del navegador.
// Se envía sin sufijo 'Z' para que el model binder DateTime de ASP.NET Core no
// reconvierta el valor a hora local del servidor al comparar contra Pedidos.FechaUtc.
function construirLimiteDiaUtc(
  fechaIso: string,
  finDeDia: boolean
): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(fechaIso.trim());
  if (!match) return null;

  const anio = Number(match[1]);
  const mes = Number(match[2]);
  const dia = Number(match[3]);

  const fechaLocal = finDeDia
    ? new Date(anio, mes - 1, dia, 23, 59, 59, 999)
    : new Date(anio, mes - 1, dia, 0, 0, 0, 0);

  if (
    Number.isNaN(fechaLocal.getTime()) ||
    fechaLocal.getFullYear() !== anio ||
    fechaLocal.getMonth() !== mes - 1 ||
    fechaLocal.getDate() !== dia
  ) {
    return null;
  }

  return fechaLocal.toISOString().slice(0, -1);
}

export function ReporteVentas() {
  const [desde, setDesde] = useState("2026-01-01");
  const [hasta, setHasta] = useState(() => obtenerFechaLocalIso());
  const [filas, setFilas] = useState<FilaReporte[]>([]);
  const [cargando, setCargando] = useState(false);
  const [consultado, setConsultado] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const desdeUtc = construirLimiteDiaUtc(desde, false);
  const hastaUtc = construirLimiteDiaUtc(hasta, true);
  const fechasIncompletas = !desdeUtc || !hastaUtc;
  const rangoInvertido = !fechasIncompletas && desde > hasta;
  const errorRango = fechasIncompletas
    ? "Selecciona fechas válidas para 'Desde' y 'Hasta'."
    : rangoInvertido
      ? "La fecha 'Desde' no puede ser posterior a 'Hasta'."
      : null;

  async function generar() {
    if (!desdeUtc || !hastaUtc || rangoInvertido) return;
    setCargando(true);
    setError(null);
    try {
      const data = await obtenerReporteVentas(desdeUtc, hastaUtc);
      setFilas(data);
      setConsultado(true);
    } catch (err) {
      setFilas([]);
      setConsultado(false);
      setError(formatearErrorApi(err));
    } finally {
      setCargando(false);
    }
  }

  // Total general de todas las ventas del rango.
  const totalGeneral = filas.reduce((acc, f) => acc + f.Total, 0);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Reporte de ventas</CardTitle>
        <CardDescription>
          Ventas por rango de fechas. En producción la tabla de pedidos tiene
          cientos de miles de filas.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-6">
        <div className="flex flex-wrap items-end gap-3">
          <div className="space-y-2">
            <Label htmlFor="desde">Desde</Label>
            <Input
              id="desde"
              type="date"
              value={desde}
              onChange={(e) => setDesde(e.target.value)}
            />
          </div>
          <div className="space-y-2">
            <Label htmlFor="hasta">Hasta</Label>
            <Input
              id="hasta"
              type="date"
              value={hasta}
              onChange={(e) => setHasta(e.target.value)}
            />
          </div>
          <Button
            type="button"
            onClick={generar}
            disabled={cargando || Boolean(errorRango)}
          >
            {cargando ? "Generando…" : "Generar reporte"}
          </Button>
        </div>

        {errorRango && (
          <div
            role="alert"
            className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive"
          >
            {errorRango}
          </div>
        )}

        {error && (
          <div
            role="alert"
            className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive"
          >
            {error}
          </div>
        )}

        {consultado && !error && filas.length === 0 && (
          <p className="text-sm text-muted-foreground">
            No se encontraron pedidos en el rango seleccionado.
          </p>
        )}

        {filas.length > 0 && (
          <>
            <div className="flex items-center justify-between rounded-lg border bg-muted/40 p-4">
              <span className="text-sm text-muted-foreground">
                {filas.length} pedidos en el rango
              </span>
              <span className="text-lg font-semibold">
                Total: {formatearMoneda(totalGeneral)}
              </span>
            </div>

            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Pedido</TableHead>
                  <TableHead>Cliente</TableHead>
                  <TableHead className="text-right">Artículos</TableHead>
                  <TableHead className="text-right">Total</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filas.map((fila, index) => (
                  <TableRow key={index}>
                    <TableCell className="font-medium">{fila.PedidoId}</TableCell>
                    <TableCell>{fila.Cliente}</TableCell>
                    <TableCell className="text-right">
                      {fila.CantidadArticulos}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatearMoneda(fila.Total)}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </>
        )}
      </CardContent>
    </Card>
  );
}
