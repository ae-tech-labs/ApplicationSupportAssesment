"use client";

import { useCallback, useEffect, useRef, useState } from "react";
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

const DEBOUNCE_MS = 300;

export function BuscadorProductos() {
  const [termino, setTermino] = useState("");
  const [terminoMostrado, setTerminoMostrado] = useState("");
  const [resultados, setResultados] = useState<Producto[]>([]);
  const [buscado, setBuscado] = useState(false);
  const [cargando, setCargando] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const abortControllerRef = useRef<AbortController | null>(null);
  const debounceTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const solicitudIdRef = useRef(0);

  const cancelarPendientes = useCallback(() => {
    if (debounceTimerRef.current) {
      clearTimeout(debounceTimerRef.current);
      debounceTimerRef.current = null;
    }
    if (abortControllerRef.current) {
      abortControllerRef.current.abort();
      abortControllerRef.current = null;
    }
  }, []);

  const lanzarBusqueda = useCallback(
    async (consulta: string) => {
      cancelarPendientes();
      const idActual = ++solicitudIdRef.current;
      const controller = new AbortController();
      abortControllerRef.current = controller;

      setCargando(true);
      setError(null);

      try {
        const productos = await buscarProductos(consulta, {
          signal: controller.signal,
        });
        if (idActual !== solicitudIdRef.current || controller.signal.aborted) {
          return;
        }
        setResultados(productos);
        setTerminoMostrado(consulta);
        setBuscado(true);
      } catch (err) {
        if (esErrorAborto(err) || idActual !== solicitudIdRef.current) {
          return;
        }
        setResultados([]);
        setBuscado(false);
        setError(formatearErrorApi(err));
      } finally {
        if (idActual === solicitudIdRef.current) {
          setCargando(false);
        }
      }
    },
    [cancelarPendientes]
  );

  // Búsqueda con debounce (300 ms) y cancelación de peticiones obsoletas
  // para evitar saturar la API y condiciones de carrera al teclear rápido.
  useEffect(() => {
    const limpio = termino.trim();
    if (!limpio) {
      cancelarPendientes();
      solicitudIdRef.current++;
      setResultados([]);
      setTerminoMostrado("");
      setBuscado(false);
      setCargando(false);
      setError(null);
      return;
    }

    debounceTimerRef.current = setTimeout(() => {
      void lanzarBusqueda(limpio);
    }, DEBOUNCE_MS);

    return () => {
      if (debounceTimerRef.current) {
        clearTimeout(debounceTimerRef.current);
        debounceTimerRef.current = null;
      }
    };
  }, [termino, cancelarPendientes, lanzarBusqueda]);

  // Limpiar peticiones en vuelo al desmontar el componente.
  useEffect(() => {
    return () => {
      cancelarPendientes();
    };
  }, [cancelarPendientes]);

  function ejecutarBusqueda() {
    void lanzarBusqueda(termino.trim());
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
            aria-label="Buscar productos por nombre"
            placeholder="Ej. mouse, teclado, monitor…"
            value={termino}
            onChange={(e) => setTermino(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") ejecutarBusqueda();
            }}
          />
          <Button
            type="button"
            aria-label="Buscar productos"
            onClick={ejecutarBusqueda}
            disabled={cargando}
          >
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
              {terminoMostrado ? (
                <>
                  Resultados para <strong>{terminoMostrado}</strong> —{" "}
                  {resultados.length} producto(s).
                </>
              ) : (
                <>Catálogo completo — {resultados.length} producto(s).</>
              )}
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
