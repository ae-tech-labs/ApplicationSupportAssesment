"use client";

import { useEffect, useState } from "react";
import { Search } from "lucide-react";

import {
  buscarProductos,
  esErrorAborto,
  formatearErrorApi,
} from "@/lib/api";
import { formatearMoneda } from "@/lib/money";
import type { Producto } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";

export function BuscadorProductos() {
  const [termino, setTermino] = useState("");
  const [resultados, setResultados] = useState<Producto[]>([]);
  const [buscado, setBuscado] = useState(false);
  const [cargando, setCargando] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Búsqueda "mientras escribes": se dispara con cada cambio del término para
  // que los resultados se sientan instantáneos.
  useEffect(() => {
    if (!termino) {
      setResultados([]);
      setBuscado(false);
      setError(null);
      return;
    }
    setCargando(true);
    setError(null);
    buscarProductos(termino)
      .then((productos) => {
        setResultados(productos);
        setBuscado(true);
      })
      .catch((err) => {
        if (esErrorAborto(err)) return;
        setResultados([]);
        setBuscado(false);
        setError(formatearErrorApi(err));
      })
      .finally(() => {
        setCargando(false);
      });
  }, [termino]);

  async function ejecutarBusqueda() {
    setCargando(true);
    setError(null);
    try {
      const productos = await buscarProductos(termino);
      setResultados(productos);
      setBuscado(true);
    } catch (err) {
      if (esErrorAborto(err)) return;
      setResultados([]);
      setBuscado(false);
      setError(formatearErrorApi(err));
    } finally {
      setCargando(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Buscador de catálogo</CardTitle>
        <CardDescription>
          Busca productos por nombre, igual que el catálogo público de la tienda.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-6">
        <div className="flex gap-2">
          <Input
            placeholder="Ej. mouse, teclado, monitor…"
            value={termino}
            onChange={(e) => setTermino(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") ejecutarBusqueda();
            }}
          />
          <Button onClick={ejecutarBusqueda} disabled={cargando}>
            <Search className="h-4 w-4" />
          </Button>
        </div>

        {error && (
          <div
            role="alert"
            className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive"
          >
            {error}
          </div>
        )}

        {buscado && !error && (
          <div className="space-y-4">
            <p className="text-sm text-muted-foreground">
              Resultados para <strong>{termino}</strong> — {resultados.length}{" "}
              producto(s).
            </p>

            <div className="grid gap-3 sm:grid-cols-2">
              {resultados.map((p) => (
                <div
                  key={p.Id}
                  className="flex items-center justify-between rounded-lg border p-4"
                >
                  <div className="space-y-1">
                    <p className="font-medium">{p.Nombre}</p>
                    <p className="text-sm text-muted-foreground">
                      {formatearMoneda(p.Precio)}
                    </p>
                  </div>
                  <Badge variant={p.Stock > 0 ? "success" : "warning"}>
                    {p.Stock} en stock
                  </Badge>
                </div>
              ))}
            </div>

            {resultados.length === 0 && (
              <p className="text-sm text-muted-foreground">
                No se encontraron productos.
              </p>
            )}
          </div>
        )}
      </CardContent>
    </Card>
  );
}
