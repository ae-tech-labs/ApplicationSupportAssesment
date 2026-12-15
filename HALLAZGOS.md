# HALLAZGOS — Alexander Emestica

## Parte 0 — Conozco el sistema

### 1. Flujo de `POST /api/pedidos`
1. `PedidosController.Crear` recibe `CrearPedidoDto` (`ClienteId`, `CodigoCupon`, `Lineas`) y delega en `PedidoService.CrearPedido`.
2. Valida que el pedido tenga líneas, que el `Cliente` exista y que cada `Producto` exista, esté activo y tenga cantidad válida (`> 0`).
3. Construye las entidades `LineaPedido` tomando el `Precio` actual del catálogo y acumula el `Subtotal`.
4. Pre-valida disponibilidad de stock agrupado por producto antes de invocar la pasarela.
5. Si se envió `CodigoCupon`, busca el cupón, valida `Activo` y vigencia en UTC (`FechaExpiracionUtc >= ahoraUtc`), y calcula el `Descuento` aplicando el tope máximo de \$15.00.
6. Calcula la base imponible (`Subtotal - Descuento`), el `Impuesto` (IVA 13%) y el `Total`, redondeando al centavo.
7. Invoca `IPasarelaPagoService.Cobrar`:
   - Si aprueba con referencia válida: marca `EstadoPedido.Pagado` y guarda `ReferenciaPago`.
   - Si rechaza: marca `EstadoPedido.Rechazado`.
   - Si falla por excepción o aprueba sin referencia: mantiene `EstadoPedido.Pendiente` y registra el evento en logs.
8. Solo si el pedido quedó `Pagado`, abre transacción (en BD relacional), descuenta stock de forma atómica (`InventarioService.DescontarStock`), genera el comprobante (`GenerarLineaComprobante`) y persiste el pedido en PostgreSQL. Si no quedó `Pagado`, persiste el pedido sin descontar stock.

### 2. Capas, servicios y responsabilidades
- **`MercadoVerde.Domain`**: Entidades (`Producto`, `Cliente`, `Cupon`, `Pedido`, `LineaPedido`) y `EstadoPedido`.
- **`MercadoVerde.Application`**: Contratos/puertos (`ITiendaDbContext`, `IProductoRepository`, `IPasarelaPagoService`), DTOs y lógica de negocio (`PedidoService`, `InventarioService`, `ReporteService`).
- **`MercadoVerde.Infrastructure`**: Persistencia EF Core / PostgreSQL (`TiendaDbContext`, `ProductoRepository`, `SeedData`) e integración externa simulada (`PasarelaPagoService`).
- **`MercadoVerde.WebApi`**: Exposición HTTP (`ProductosController`, `PedidosController`, `ReportesController`), CORS, Swagger, DI y middleware de trazabilidad (`CorrelationIdMiddleware`).
- **Frontend (`frontend/`)**: Panel Next.js. El alta de pedidos se arma en `components/crear-pedido-form.tsx` (cálculo estimado en `lib/money.ts`) y el reporte en `components/reporte-ventas.tsx`, ambos consumiendo la API mediante `lib/api.ts`.

### 3. Ubicación de reglas clave
- **Cobro**: Orquestación en `PedidoService.CrearPedido` (`src/MercadoVerde.Application/Services/PedidoService.cs`); cliente del proveedor en `PasarelaPagoService.Cobrar` (`src/MercadoVerde.Infrastructure/Payments/PasarelaPagoService.cs`).
- **Inventario**: Validación en `InventarioService.DescontarStock` (`src/MercadoVerde.Application/Services/InventarioService.cs`) y actualización atómica en `TiendaDbContext.DescontarStockAtomico` (`src/MercadoVerde.Infrastructure/Data/TiendaDbContext.cs`).
- **Impuestos y descuentos**: `PedidoService.CrearPedido` y `PedidoService.CalcularDescuento` (`TasaImpuesto = 0.13m`, `TopeMaximoDescuento = 15.00m`).

---

## Parte 1 — Triage y priorización (Backend)

| Orden | Ticket | Severidad / Impacto | Urgencia | Contención inmediata | Escalo a |
|-------|--------|---------------------|----------|----------------------|----------|
| 1 | **TICK-206** | **Crítica** · Seguridad: inyección SQL en endpoint público de catálogo; riesgo de exposición/compromiso de BD. | **Inmediata** | Bloquear patrones de inyección/comillas en WAF o reverse proxy y auditar logs de acceso/BD por consultas anómalas. | Seguridad de la Información / SecOps y DBA. |
| 2 | **TICK-205** | **Crítica** · Financiero: pedidos marcados `Pagado` sin cobro real ni referencia cuando la pasarela falla, descontando stock. | **Inmediata** | Detener despacho logístico de pedidos `Pagado` sin referencia de pasarela y cruzar pedidos del día contra extracto del proveedor de pagos. | Finanzas / Conciliación y Operaciones/Logística. |
| 3 | **TICK-201** | **Alta** · Integridad de inventario/negocio: sobreventa bajo concurrencia deja stock en `-1` e incumple entregas. | **Alta** | Pausar campañas de productos con stock crítico (1–2 unidades) y auditar productos con `Stock < 0` para gestión con clientes afectados. | Logística y Atención al Cliente. |
| 4 | **TICK-202** | **Alta** · Financiero/contable: cobro excesivo de IVA en pedidos con cupón y desfase de 6 h en expiración de cupones. | **Alta** | Identificar pedidos con cupón aplicados para ajuste contable y verificar fechas de expiración activas considerando UTC. | Finanzas y Marketing. |
| 5 | **TICK-203** | **Media-Alta** · Disponibilidad: HTTP 500 al comprar con cliente sin email o con código `PROMO50` no cargado en BD. | **Media-Alta** | Dar de alta el cupón `PROMO50` en tabla `Cupones` (si la campaña está aprobada) y registrar email temporal o canal alterno para clientes sin correo. | Marketing y Atención al Cliente. |
| 6 | **TICK-204** | **Media** · Rendimiento: reporte de ventas tarda ~55 s y supera el timeout de 30 s del cliente. | **Media** | Solicitar a Finanzas consultar rangos cortos (semanales/mensuales) mientras se despliega la optimización e índice. | Finanzas. |

---

## Parte 2 — Hipótesis de causa raíz

### TICK-206 — Comportamiento anómalo / vulnerabilidad en buscador de productos
- **Sospecho:** `ProductoRepository.BuscarPorNombre` (`src/MercadoVerde.Infrastructure/Data/ProductoRepository.cs`) porque construye SQL concatenando texto de entrada del usuario en `FromSqlRaw`.
- **Evidencia:** Reporte de Seguridad sobre resultados extraños o errores al ingresar caracteres especiales en `/api/productos/buscar?termino=...`.
- **Reproducción:**
  1. `GET /api/productos/buscar?termino=x'` → error 500 por comilla sin escapar.
  2. `GET /api/productos/buscar?termino=' OR 1=1 --` → devuelve todo el catálogo activo.

### TICK-205 — Pedido en estado `Pagado` sin ingreso de dinero ni referencia
- **Sospecho:** `PedidoService.CrearPedido` (`src/MercadoVerde.Application/Services/PedidoService.cs`) en el bloque `try/catch` de `_pasarela.Cobrar(...)`, porque ante una excepción de la pasarela asigna `EstadoPedido.Pagado` y continúa descontando stock.
- **Evidencia:** `logs-produccion.txt` líneas 32–34: el pedido `1190` tarda ~5.6 s (timeout de pasarela), se registra `estado=Pagado` y Conciliación alerta `Pedido 1190 marcado Pagado pero la pasarela no devolvió referencia`.
- **Reproducción:** Forzar o simular `TimeoutException` en `IPasarelaPagoService.Cobrar` al invocar `POST /api/pedidos` y verificar que el pedido resultante queda con `Estado = Pagado` y el stock disminuye.

### TICK-201 — Stock negativo (`-1`) en compras simultáneas
- **Sospecho:** `InventarioService.DescontarStock` (`src/MercadoVerde.Application/Services/InventarioService.cs`) porque lee la entidad `Producto`, valida `producto.Stock < cantidad` en memoria y luego ejecuta `SaveChanges()` sin bloqueo ni actualización atómica en BD.
- **Evidencia:** `logs-produccion.txt` líneas 23–27: pedidos `1102` (11:48:13.119) y `1103` (11:48:13.142) sobre `Producto 4 (Monitor 24")` se procesan en paralelo y generan `WARN [Inventario] Producto 4 (Monitor 24") Stock resultante = -1`.
- **Reproducción:** Configurar un producto con `Stock = 1` y disparar 2 o más peticiones `POST /api/pedidos` concurrentes al mismo instante.

### TICK-202 — Impuesto incorrecto con cupón y desfase horario en vigencia
- **Sospecho:** `PedidoService.CrearPedido` (`src/MercadoVerde.Application/Services/PedidoService.cs`) porque calcula `impuesto = subtotal * TasaImpuesto` (ignorando el descuento) y valida vigencia con `cupon.FechaExpiracionUtc >= DateTime.Now` en un servidor configurado en `America/El_Salvador` (`UTC-6`).
- **Evidencia:** Reporte de Finanzas sobre cobro mayor de IVA con `BIENVENIDA10` y cabecera de `logs-produccion.txt` línea 3 (`Zona del servidor de aplicación: America/El_Salvador (UTC-6)`).
- **Reproducción:** Crear un pedido de \$100.00 con cupón de 10%: el sistema calcula IVA de \$13.00 (total \$103.00) en lugar de \$11.70 sobre la base descontada de \$90.00 (total \$101.70). Probar un cupón expirado hace 2 horas en UTC: en `UTC-6` `DateTime.Now` sigue siendo menor y lo acepta indebidamente.

### TICK-203 — Errores HTTP 500 con un cliente específico y con el cupón `PROMO50`
- **Sospecho:** Dos puntos sin validación de nulos en `PedidoService` (`src/MercadoVerde.Application/Services/PedidoService.cs`):
  1. `GenerarLineaComprobante`: invoca `cliente.Email.ToUpper()` cuando `Cliente.Email` es `null` (cliente `2`, Bruno Díaz en `SeedData`).
  2. `CrearPedido`: busca el cupón con `FirstOrDefault` y accede a `cupon.FechaExpiracionUtc` sin verificar `cupon != null` (`PROMO50` no existe en BD).
- **Evidencia:** `logs-produccion.txt` líneas 10–15 (`NullReferenceException` en `GenerarLineaComprobante` para `cliente=2`) y líneas 17–21 (`NullReferenceException` en `CrearPedido line 64` con `cupon=PROMO50`).
- **Reproducción:**
  1. `POST /api/pedidos` con `clienteId = 2` → HTTP 500.
  2. `POST /api/pedidos` con `clienteId = 1` y `codigoCupon = "PROMO50"` → HTTP 500.

### TICK-204 — Reporte de ventas lento / timeout
- **Sospecho:** `ReporteService.GenerarReporteVentas` (`src/MercadoVerde.Application/Services/ReporteService.cs`) por patrón N+1 (`1` consulta de pedidos + `2` consultas por cada pedido dentro de un `foreach`) sin `AsNoTracking()` y sin índice en `Pedidos.FechaUtc`.
- **Evidencia:** `logs-produccion.txt` líneas 29–30: `GET /api/reportes/ventas` demora `54.812 s` frente a un timeout de cliente de `30s`.
- **Reproducción:** Consultar `/api/reportes/ventas` sobre un volumen alto de pedidos o instrumentar EF Core con un interceptor de comandos SQL verificando `1 + 2N` consultas ejecutadas.

---

## Parte 3 — Correcciones (Backend)

### TICK-206 — Parametrización del buscador y normalización de tildes · commit `cd79a4e`
- **Síntoma:** Error 500 al buscar texto con comillas simples (`x'`), exposición de todo el catálogo con payloads SQLi (`' OR 1=1 --`), error 400 si `termino` se omitía y ausencia de resultados al buscar sin tilde (`audifonos` no encontraba `Audífonos Bluetooth`).
- **Causa raíz:** `src/MercadoVerde.Infrastructure/Data/ProductoRepository.cs:23-24` concatenaba `termino` directamente en `FromSqlRaw`, y `src/MercadoVerde.WebApi/Controllers/ApiControllers.cs:17` declaraba `termino` como no nullable.
- **Corrección:**
  - **Antes:** `FromSqlRaw("SELECT * FROM \"Productos\" WHERE \"Activo\" = true AND LOWER(\"Nombre\") LIKE '%" + termino.ToLower() + "%'")`.
  - **Después:** Consulta LINQ parametrizada en EF Core con `AsNoTracking()`, normalización simétrica de vocales acentuadas (`á, é, í, ó, ú, ü`) en término y expresión SQL, y parámetro `string? termino` en `ProductosController.Buscar`.
  - **Por qué es correcta:** EF Core envía el filtro como parámetro SQL (elimina SQL injection y fallos por comillas/comodines), ejecuta el filtrado en BD siendo compatible con PostgreSQL y SQLite, y permite encontrar productos acentuados sin escribir tildes.
- **Regresiones / efectos colaterales:** El uso de funciones sobre `"Nombre"` no aprovecha índices B-Tree (igual que el `LIKE '%...%'` original). Para catálogos masivos en PostgreSQL se recomienda índice GIN con `unaccent` + `pg_trgm`.

### TICK-205 — Manejo seguro de fallos de pasarela y trazabilidad de pago · commit `1601a90`
- **Síntoma:** Pedidos quedaban en estado `Pagado` sin referencia de pasarela y con stock descontado cuando el proveedor de cobro fallaba por timeout/indisponibilidad.
- **Causa raíz:** `src/MercadoVerde.Application/Services/PedidoService.cs:86-94` capturaba cualquier excepción con `catch` vacío asignando `EstadoPedido.Pagado`, no persistía la referencia del cobro y descontaba inventario sin verificar el estado del pago. Además, `PasarelaPagoService` usaba `static Random` no *thread-safe* en un servicio Singleton.
- **Corrección:**
  - **Antes:** En `catch`, `pedido.Estado = EstadoPedido.Pagado;` y ejecución incondicional de `DescontarStock` y `GenerarLineaComprobante`.
  - **Después:** Se agregó `ReferenciaPago` a `Pedido` (con DDL idempotente en `SeedData` para PostgreSQL). Solo se marca `Pagado` si `resultado.Aprobado` y `Referencia` no es vacía; si lanza excepción o falta referencia, queda `Pendiente` y se registra en `ILogger`. El descuento de stock y comprobante solo se ejecutan cuando `Estado == Pagado`. En `PasarelaPagoService` se reemplazó `static Random` por `Random.Shared`.
  - **Por qué es correcta:** Impide confirmar ventas no cobradas, conserva inventario ante caídas de pasarela y deja evidencia auditable (`ReferenciaPago` y logs) para conciliación.
- **Regresiones / efectos colaterales:** Ninguna sobre flujos aprobados. Los pedidos cuya pasarela falla por timeout ahora se persisten como `Pendiente` (sin descontar stock) para reintento o conciliación.

### TICK-201 — Descuento atómico de inventario bajo concurrencia · commit `a2ecab8`
- **Síntoma:** Dos compras simultáneas del último artículo dejaban `Stock = -1`.
- **Causa raíz:** `src/MercadoVerde.Application/Services/InventarioService.cs:19-29` realizaba lectura, validación en memoria y escritura (`SaveChanges`) sin atomicidad (*check-then-act*), sin transacción por pedido ni restricción `CHECK` en BD.
- **Corrección:**
  - **Antes:** `if (producto.Stock < cantidad) throw ...; producto.Stock = producto.Stock - cantidad; _db.SaveChanges();`.
  - **Después:** Se agregaron `DescontarStockAtomico` e `IniciarTransaccionSiAplica` en `ITiendaDbContext`/`TiendaDbContext`, ejecutando un `UPDATE` condicional atómico (`Where(p => p.Id == productoId && p.Stock >= cantidad).ExecuteUpdate(...)`) en BD relacional (y bloqueo `lock` para InMemory en tests). Se añadió constraint `CK_Productos_Stock_NoNegativo` (`"Stock" >= 0`), validación de `cantidad > 0`, pre-validación de stock agrupado antes del cobro y transacción atómica ordenada por `ProductoId` al confirmar el pedido.
  - **Por qué es correcta:** El motor relacional bloquea la fila durante el `UPDATE` y evalúa `Stock >= cantidad` contra el valor confirmado más reciente, haciendo imposible obtener stock negativo o descuentos parciales entre múltiples líneas.
- **Regresiones / efectos colaterales:** Si el stock se agota exactamente en la ventana entre el cobro en pasarela y el `UPDATE` atómico, la transacción revierte el descuento y emite `LogCritical` con `ReferenciaPago` para gestión de reembolso.

### TICK-202 — Base imponible con descuento, redondeo y vigencia UTC · commit `88f796f`
- **Síntoma:** El IVA se cobraba de más cuando había cupón válido y la expiración de cupones variaba según la hora del servidor.
- **Causa raíz:** `src/MercadoVerde.Application/Services/PedidoService.cs:62-70` calculaba `impuesto = subtotal * TasaImpuesto` en vez de gravar `subtotal - descuento`, no redondeaba a 2 decimales y comparaba `FechaExpiracionUtc` contra `DateTime.Now` (`UTC-6`) en vez de UTC.
- **Corrección:**
  - **Antes:** Validación con `DateTime.Now` e `impuesto = subtotal * TasaImpuesto`.
  - **Después:** Uso de `TimeProvider` en UTC (`ahoraUtc = _timeProvider.GetUtcNow().UtcDateTime`), cálculo de `impuesto` sobre `baseImponible = subtotal - descuento`, redondeo a 2 decimales (`MidpointRounding.AwayFromZero`) y precisión `decimal(18,2)` en `Subtotal`, `Descuento`, `Impuesto`, `Total` y `PrecioUnitario` en `TiendaDbContext`.
  - **Por qué es correcta:** Alinea el cálculo tributario al centavo con Finanzas y garantiza que la expiración de cupones sea independiente del huso horario del contenedor/servidor.
- **Regresiones / efectos colaterales:** Ninguna; inyección de `TimeProvider` es opcional con `TimeProvider.System` por defecto.

### TICK-203 — Control de nulos en cupones/comprobantes y respuestas HTTP de dominio · commit `d4b9ab1`
- **Síntoma:** Error HTTP 500 al crear pedidos para clientes sin email (cliente `2`) o al enviar códigos de cupón inexistentes (`PROMO50`).
- **Causa raíz:** `src/MercadoVerde.Application/Services/PedidoService.cs:62` desreferenciaba `cupon` sin validar `null`, `PedidoService.cs:110` ejecutaba `cliente.Email.ToUpper()` sobre `Email == null`, y `PedidosController.Crear` no traducía excepciones de validación de negocio a códigos HTTP 4xx.
- **Corrección:**
  - **Antes:** Acceso directo a `cupon.FechaExpiracionUtc` y `cliente.Email.ToUpper()`; excepciones de negocio devolvían HTTP 500.
  - **Después:** Verificación de `cupon == null` (registra `LogWarning` y continúa con `descuento = 0`), manejo seguro de `cliente == null` o `Email` vacío en `GenerarLineaComprobante`, validación de líneas vacías y productos inactivos, y mapeo en `PedidosController.Crear` a `ProblemDetails` (`409 Conflict` para stock insuficiente, `400 Bad Request` para datos inválidos).
  - **Por qué es correcta:** Elimina las `NullReferenceException` y devuelve códigos HTTP semánticos con detalle controlado para el cliente/panel.
- **Regresiones / efectos colaterales:** Clientes que dependieran erróneamente de recibir HTTP 500 ante errores de validación ahora reciben `400`/`409` estándar con `application/problem+json`.

### TICK-204 — Eliminación de consultas N+1 e índice por fecha en reportes · commit `1cf8b0b`
- **Síntoma:** `GET /api/reportes/ventas` tardaba ~55 s y expiraba en el cliente al crecer la tabla `Pedidos`.
- **Causa raíz:** `src/MercadoVerde.Application/Services/ReporteService.cs:27-46` cargaba entidades con tracking y ejecutaba 2 consultas adicionales por pedido (`LineasPedido` y `Clientes`) dentro de un bucle (`1 + 2N` consultas), además de carecer de índice en `Pedidos.FechaUtc`.
- **Corrección:**
  - **Antes:** `ToList()` de `Pedidos` seguido de `foreach` con consultas por cada fila.
  - **Después:** Proyección directa en una única consulta SQL con `AsNoTracking()`, `Select` hacia `FilaReporte` y `Sum` en servidor, validación `desdeUtc <= hastaUtc` (devolviendo `400` en `ReportesController`) e índice `IX_Pedidos_FechaUtc` en `TiendaDbContext` y `SeedData`.
  - **Por qué es correcta:** Reduce cientos de miles de viajes a BD a una sola consulta indexada sin sobrecarga del `ChangeTracker` (verificado con `DbCommandInterceptor` en tests: 1 comando SQL exacto).
- **Regresiones / efectos colaterales:** El reporte ahora devuelve las filas con orden determinista (`FechaUtc DESC, Id DESC`).

### Mejora adicional (Hardening / Observabilidad) — `X-Correlation-Id` por petición · commit `bcc07dd`
- **Motivación:** En `logs-produccion.txt` las líneas concurrentes de distintos pedidos se intercalan sin un identificador único por solicitud HTTP, dificultando el rastreo de incidentes.
- **Implementación:** `CorrelationIdMiddleware` (`src/MercadoVerde.WebApi/Middleware/CorrelationIdMiddleware.cs`) acepta un `X-Correlation-Id` entrante (validado con `^[a-zA-Z0-9._-]+$` y longitud `<= 64` contra *log forging*) o genera un `Guid`, lo asigna a `HttpContext.TraceIdentifier`, lo expone en la respuesta/CORS y abre un scope en `ILogger` registrando método, ruta, código HTTP y duración en milisegundos.

---

## Parte 4 — Tope de descuento (\$15.00) · commit `1fe9d0e`

- **Dónde se implementó y por qué:** En la capa de Aplicación (`PedidoService.CalcularDescuento` y constante `TopeMaximoDescuento = 15.00m` en `src/MercadoVerde.Application/Services/PedidoService.cs`), porque es una regla invariante del cálculo financiero del pedido que debe cumplirse independientemente del canal que consuma el servicio y aplicarse antes de calcular la base imponible del IVA.
- **Constancia para soporte:** Se implementó en dos niveles complementarios:
  1. **Datos y respuesta de API (`Pedido`):** Propiedades `TopeDescuentoAplicado` (`bool`) y `ObservacionDescuento` (`string?`, indicando el tope de \$15.00, el código del cupón y el monto original calculado), persistidas en PostgreSQL.
  2. **Logs operativos:** Registro estructurado `LogInformation` en `PedidoService` con `cliente`, `cupon`, `subtotal`, `descuentoCalculado`, `descuentoAplicado` y `tope`.
- **Cómo se probó:** Mediante el método puro `PedidoService.CalcularDescuento` y pruebas integradas con `CrearPedido` en `FixesEsperadosTests.cs`:
  - `Parte4_CuponQueSuperaTope_Aplica15DolaresYDejaConstancia`: pedido de \$200.00 con cupón de 10% (\$20.00 calculado) aplica \$15.00, grava IVA sobre \$185.00 (\$24.05), cobra \$209.05 y registra `TopeDescuentoAplicado = true` y `ObservacionDescuento`.
  - `Parte4_CuponIgualOInferiorAlTope_NoActivaConstanciaDeTope`: verifica frontera exacta (\$150.00 al 10% = \$15.00 sin activar marca de recorte), monto menor (\$10.00) y monto mayor (\$90.00 recortado a \$15.00).

---

## Parte 5 — Comunicación

### 1. RCA para el equipo técnico (Incidente seleccionado: `TICK-205`)
- **Causa raíz:** En `PedidoService.CrearPedido`, el bloque `catch` que envolvía la llamada síncrona a `IPasarelaPagoService.Cobrar` capturaba cualquier excepción de infraestructura (ej. `TimeoutException` del proveedor externo), asignaba `pedido.Estado = EstadoPedido.Pagado` sin registrar el error y permitía que el flujo continuara descontando stock y confirmando el pedido sin referencia de transacción.
- **Impacto:** Pérdida financiera directa y descuadre de inventario: pedidos cuyo cobro nunca se procesó en la pasarela fueron confirmados como `Pagado` sin `ReferenciaPago` (ej. Pedido `1190`), comprometiendo mercadería no cobrada y bloqueando la conciliación contable.
- **Corrección aplicada:** Se modificó `PedidoService` (commit `1601a90`) para que `EstadoPedido.Pagado` solo se asigne cuando la pasarela responde explícitamente `Aprobado = true` junto con una `Referencia` no vacía (persistida ahora en `Pedido.ReferenciaPago`). Ante excepciones de comunicación o ausencia de referencia, el pedido queda en `EstadoPedido.Pendiente`, se registra el error con contexto en `ILogger` y no se descuenta stock.
- **Acción preventiva:** Incorporar en CI la batería de pruebas de fallos de integración (`PasarelaCae`, `PasarelaApruebaSinReferencia`) como requisito de merge y establecer una regla de revisión/análisis estático que prohíba bloques `catch` genéricos sin logging ni manejo explícito de estado de fallo en flujos transaccionales.

### 2. Mensaje al área de negocio
> Detectamos que, cuando el proveedor externo de pagos tardaba en responder, el sistema confirmaba erróneamente el pedido como pagado y reservaba el inventario aunque el cobro no se hubiera concretado. Ya desplegamos la corrección: ahora ningún pedido se marca como pagado ni descuenta stock sin contar con la confirmación y el número de referencia del proveedor. A partir de este momento, si la pasarela presenta intermitencias, el pedido quedará en estado **Pendiente** sin afectar inventario, y compartimos con Conciliación el criterio para identificar los pedidos previos sin referencia.
