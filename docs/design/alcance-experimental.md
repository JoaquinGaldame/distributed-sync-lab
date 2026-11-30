# Alcance experimental de la sincronización de alojamientos

## Operación y datos fuente

La campaña compara E1, E2 y E3 al publicar alojamientos del Academic PMS en OTA A y OTA B, actualizar contenido, sincronizar precios y disponibilidad, abrir, cerrar y retirar publicaciones. El PMS es la fuente de verdad. Los simuladores son independientes y comienzan con sus propios catálogos y sin alojamientos importados. Las estrategias publican la muestra desde el PMS y persisten las identidades obtenidas. El escenario de calendario conserva un recurso activo y reservable por alojamiento, capacidad externa de una unidad, moneda ARS y disponibilidad binaria.

La unidad de sincronización es un alojamiento. El contenido y el estado de publicación se verifican por destino. El calendario se verifica por recurso, destino y dimensión en una ventana fija por escenario, con fechas civiles `YYYY-MM-DD` e intervalo `[from, until)`. La validación inicial cubre siete noches. Ambas OTA y `DateWindow` admiten 730 noches por solicitud o ventana. La lectura HTTP del calendario del PMS admite 366 por consulta.

Cada noche del escenario de calendario requiere una observación en `calendar_days` y exactamente una tarifa positiva aplicable en `pms_rates`. Una tarifa general y otra del recurso que coinciden se consideran ambiguas. El precio de `properties.price` pertenece a la ficha. La proyección de contenido cubre los campos que soportan los builders, incluidas las restricciones de estancia representables. Reservas, mantenimientos y conversión de moneda quedan fuera de la comparación. [Lecturas del PMS](../apps/academic-pms/api-endpoints.md), [matrices de proyección](integrations-core-y-ciclo-de-publicacion.md).

## Preparación y correspondencias

Partir del snapshot documentado de Inside Airbnb, su calendario y la inicialización determinista del PMS. Confirmar el historial EF y los catálogos. Registrar las versiones, hashes, regla y semilla, ventana e IDs internos de la muestra. Seleccionar alojamientos con cobertura de ambas dimensiones, y conservar los valores fuente de las noches seleccionadas como línea base. [Importación del snapshot](../apps/academic-pms/importacion-inside-airbnb.md), [inicialización y procedencia](../database/academic-pms/v2/README.md#fixture-determinista-sin-otra-importación).

| Identidad | Fuente de la correspondencia |
| --- | --- |
| Alojamiento del PMS y recurso | `properties.id` y `property_resources.resource_key`. Conservar también el UUID de recurso para verificar su tarifa. |
| Destinos habilitados | `channels.code` igual a `ota-a` u `ota-b`, con `is_enabled=true`. Usar el ID del canal del entorno. |
| Propiedad A y anuncio B | La estrategia obtiene el ID al publicar y lo comunica mediante el resultado del comando en el PMS. `publications.external_property_id` conserva el ID principal de la operación exitosa vigente. |
| Unidad y plan de A | La estrategia conserva los `ExternalMapping` obtenidos al publicar, asociados al mismo `resource_key`. Cada estrategia los recupera de su registro JSONL. |

La preparación fija la muestra, la ventana y los perfiles con valores de los catálogos efectivos. El arranque del escenario de publicación usa OTA vacías y un PMS con la muestra disponible. Para comparar cambios posteriores puede usarse como línea base la proyección ya verificada que produjo la misma estrategia. El reset restaura en conjunto el PMS, los simuladores y el estado de la estrategia. [Diseño de identidades](integrations-core-y-ciclo-de-publicacion.md#ciclo-de-publicación-e-identidades).

## Frontera experimental

| Estrategia | Activación aprobada |
| --- | --- |
| E1, batch centralizado | Descubre el estado confirmado del PMS mediante barrido periódico de la muestra. |
| [E2, Worker Orchestration](../../apps/main-worker/worker-orchestration/README.md) | Recibe pedidos posteriores al commit en RabbitMQ. El Main Worker consume, lee el PMS y coordina los dos servicios especializados por HTTP síncrono. |
| [E3, Event Driven](../../apps/main-worker/event-driven/README.md) | Tras la activación posterior al commit, el Main Worker lee una instantánea común y publica un evento por alojamiento en Kafka. Cada OTA procesa y confirma offsets en su propio grupo. |

La pérdida del disparo inicial entre el commit y la entrega a la estrategia queda fuera de la primera campaña. Los resultados cubren fallos posteriores a la activación, incluida la comunicación con las OTA. El protocolo deja fuera Transactional Outbox y CDC. Las variantes reactivas pueden correlacionar el trabajo con el alojamiento, la mutación confirmada o el `operationId` del PMS. Cada estrategia define sus contratos internos.

El instrumento experimental es responsable de las mutaciones. Usa la API existente para ficha y ciclo de vida. Para calendario aplica valores absolutos en una sola transacción sobre una copia restaurable del PMS, valida las filas afectadas y registra cada mutación sintética con IDs de corrida y mutación, valores previos y nuevos, y momento de confirmación. Las estrategias leen las tablas fuente en modo de solo lectura, usan la API de operaciones del PMS para registrar comandos y resultados de publicación y se comunican con las OTA por HTTP.

`properties.version` y `/changes` corresponden a cambios de ficha. Si una transacción confirma una secuencia menor después de que el consumidor avanzó, el cursor puede omitirla. `operational_changes` registra hechos de inicialización y su secuencia de identidad tampoco representa el orden de confirmación ni permite reconstruir calendarios históricos. La campaña sincroniza el estado confirmado disponible al leer. Una operación de lectura y proyección debe usar un mismo estado operativo coherente para ambas OTA. Los esquemas [`PropertyChangedEvent` y `SyncPropertyCommand` v1](../../packages/contracts/README.md) quedan como contratos históricos.

## Proyección, éxito y convergencia

| Dimensión | OTA A | OTA B |
| --- | --- | --- |
| Precio | Decimal exacto de hasta dos decimales dentro de `numeric(12,2)`, asociado al plan. | Entero exacto en centavos de ARS, asociado al anuncio. La lectura debe informar `OVERRIDE`. |
| Disponible / cerrado | Inventario de unidad `(available_units, closed)` igual a `(1,0)` o `(0,1)`. | Estado de anuncio por fecha `OPEN` o `BLOCKED`. |
| Escritura y lectura | `POST /availability/sync` puede escribir ambas dimensiones juntas en una transacción. Leer con `POST /availability/list`. | `PUT /listings/{id}/prices` y `PUT /listings/{id}/availability` confirman en transacciones independientes. Leer con `GET /listings/{id}/calendar`. |

- **Estado inicial.** PMS con la muestra y, para la prueba de publicación inicial, ambas OTA con catálogos y sin alojamientos. Para otras operaciones, estado alcanzado y verificado mediante la estrategia.
- **Unidad de workload.** Un cambio confirmado de un alojamiento en ficha, calendario o ciclo de publicación. Un alta masiva agrupa varias unidades y una unidad puede provocar varias escrituras externas.
- **Estado deseado.** Proyección del último estado fuente confirmado, incluida la intención de publicación vigente para cada canal.
- **Estado observado.** Detalle, estado o ausencia del recurso y calendario leídos por HTTP. La comparación usa identidad, campos proyectados y, en calendario, fecha, moneda y dimensión.
- **Éxito de una operación.** La lectura acredita los valores esperados de las dimensiones aplicables. Si una mutación posterior sustituyó la expectativa antes de poder verificarla, se registra como superada. Una respuesta HTTP exitosa, por sí sola, es insuficiente.
- **Convergencia.** Tras el último cambio y el cese de los fallos, ambos destinos coinciden con el oráculo final en las operaciones, campos y dimensiones aplicables dentro del plazo del escenario. La comprobación final exige que hayan terminado las entregas pendientes o tardías.

Un fallo parcial conserva evidencia por destino y dimensión. Si B solo aplicó el precio, la disponibilidad sigue pendiente. Un timeout o respuesta perdida deja el resultado desconocido hasta reconciliarlo por lectura. Las API pueden aceptar una escritura tardía con valores obsoletos. Cada estrategia debe tratar entregas superadas y reconciliar el estado vigente.

Para comparar se fijan estado inicial, muestra, contratos y versión de la biblioteca, horario y orden de mutaciones, recursos, condiciones de fallo externo, plazo y frecuencia de comprobación. La latencia parte del commit fuente e incluye la espera del barrido en E1. Los fallos propios de una arquitectura se informan con su punto de inyección y se interpretan por separado de los fallos comunes.

El Runner distingue cargas secuenciales dependientes de la convergencia observada y cargas a ritmo fijo con un plazo común. Las lecturas externas son independientes del proxy que introduce fallos y contabiliza tráfico. El resultado indica convergencia observada dentro del plazo y registra por separado las expectativas superadas, los fallos efectivamente aplicados y las métricas sin evidencia suficiente. [Protocolo del Experiment Runner](../../apps/experiment-runner/README.md).

`integrations-core` aporta lectura de fuente, representación semántica, validación, transformaciones, solicitudes declarativas e interpretación verificable de respuestas. La coordinación, el envío, la persistencia operacional, los reintentos y la recuperación pertenecen a las estrategias. La [biblioteca existente](../../apps/main-worker/integrations-core/README.md) y sus contratos compatibles son el punto de partida de la etapa 2.

## Validación manual

Los comandos siguientes se usan desde la raíz del repositorio con las tres API apuntando a bases dedicadas a la validación. Para esquemas, migraciones y arranque, seguir la [guía local](../setup/configuracion-local-windows.md), sustituyendo las conexiones predeterminadas por las bases de prueba mediante `ConnectionStrings__PmsDb`, `ConnectionStrings__OtaADb` y `ConnectionStrings__OtaBDb`. Verificar el nombre de cada base antes de aplicar esquemas, importar o escribir. Se puede usar una copia restaurada del PMS o una base de prueba vacía con las migraciones aplicadas. En este último caso, importar los dos CSV con los POST de la [guía de importación](../apps/academic-pms/importacion-inside-airbnb.md) y omitir el paso de borrado.

### Verificar el entorno y seleccionar siete noches

Con el PMS en `5080` y las OTA en `5160` y `5161`, o ajustando los puertos al entorno de prueba:

```powershell
$pms = 'http://127.0.0.1:5080'
$a = 'http://127.0.0.1:5160'
$b = 'http://127.0.0.1:5161'
Get-FileHash data/inside-airbnb/listings.csv,data/inside-airbnb/calendar.csv
Invoke-RestMethod "$pms/health"
Invoke-RestMethod "$a/health/ready"
Invoke-RestMethod "$b/health/ready"
Invoke-RestMethod "$pms/experimental-scenarios/pms-v1/status"
```

Si falta inicializar la copia, ejecutar el `POST /experimental-scenarios/pms-v1/initialize` según la [guía de la API](../apps/academic-pms/api-endpoints.md#inicializar-el-escenario-experimental-en-postman). Luego, en `psql` conectado a la copia, ejecutar la selección. La consulta elige un caso sencillo con una sola tarifa para toda la ventana y siete filas de calendario, y usa el ID del alojamiento como desempate reproducible.

```sql
TABLE "__EFMigrationsHistory";

SELECT r.property_id, u.id AS resource_id, u.resource_key, r.id AS rate_id,
       r.starts_on AS from_date, r.starts_on + 7 AS until_date, r.nightly_amount
FROM pms_rates r
JOIN property_resources u ON u.property_id = r.property_id
  AND (r.resource_id IS NULL OR r.resource_id = u.id)
WHERE u.is_active AND u.is_reservable AND r.currency_code = 'ARS'
  AND r.nightly_amount BETWEEN 0.01 AND 9999999998.98
  AND r.ends_on >= r.starts_on + 7
  AND (SELECT count(*) FROM property_resources x
       WHERE x.property_id = r.property_id AND x.is_active AND x.is_reservable) = 1
  AND (SELECT count(*) FROM calendar_days d WHERE d.property_id = r.property_id
       AND d.date >= r.starts_on AND d.date < r.starts_on + 7) = 7
  AND NOT EXISTS (
    SELECT 1 FROM pms_rates other WHERE other.property_id = r.property_id AND other.id <> r.id
      AND (other.resource_id IS NULL OR other.resource_id = u.id)
      AND other.starts_on < r.starts_on + 7 AND other.ends_on > r.starts_on
  )
ORDER BY r.property_id COLLATE "C", r.id
LIMIT 1;
```

Anotar los resultados como `$propertyId`, `$from` y `$until` en PowerShell. Usar el ID de tarifa de la consulta para identificar la fila en la respuesta. Guardar los valores de las siete noches para comparar y restaurar.

```powershell
Invoke-RestMethod "$pms/properties/$propertyId/resources"
Invoke-RestMethod "$pms/properties/$propertyId/rates?from=$from&until=$until"
Invoke-RestMethod "$pms/properties/$propertyId/calendar?from=$from&until=$until"
Invoke-RestMethod "$pms/channels"
```

### Preparar y observar la línea base

Confirmar que `GET /properties` de A y `GET /listings` de B devuelven colecciones vacías. Resolver el perfil con los [catálogos de A](../apps/ota-a-simulator/guide.md) y [metadatos de B](../apps/ota-b-simulator/README.md). Configurar los IDs internos de la muestra, los perfiles, la ventana y las conexiones. Ejecutar el [barrido inicial de E1](../../apps/main-worker/batch/README.md). E1 solicita y ejecuta los comandos de alta que falten.

Consultar `GET /properties/{propertyId}/publications` del PMS y las operaciones por canal. Confirmar `Succeeded` y ambos IDs principales vinculados. Obtener los IDs secundarios de A del registro de E1 o de las lecturas de la jerarquía externa. Guardar una lectura de la ficha y el calendario de cada destino.


```powershell
# Usar los IDs obtenidos por la estrategia.
$aRead = @{
  property_id = [long]$aProperty; unit_id = [long]$aUnit
  rate_plan_id = [long]$aPlan; start_date = $from; days = 7
} | ConvertTo-Json
(Invoke-RestMethod "$a/availability/list" -Method Post -ContentType 'application/json' -Body $aRead).data.days
(Invoke-RestMethod "$b/listings/$listingId/calendar?from=$from&until=$until").data.days
```

Comparar las siete fechas de ambas lecturas con la línea base. En B verificar además `currencyCode` en `data` y `priceSource=OVERRIDE`. En A confirmar la moneda en el detalle de propiedad.

### Mutar, observar el estado parcial y restaurar

Registrar, por ejemplo, una mutación sintética que suba la tarifa absoluta en ARS 1,00 y cambie de estado la primera noche. En este ejemplo se modifica una fila de cada tabla. Sustituir los literales del ejemplo por los IDs, fecha y valores comprobados. Cambiar `stage1_pms` por el nombre exacto de la copia si se creó con otro nombre. En `psql`, ejecutar con `ON_ERROR_STOP` activado. Un error en el bloque impide confirmar ambas escrituras.

```sql
BEGIN;
DO $$
DECLARE
    touched integer;
BEGIN
    IF current_database() <> 'stage1_pms' THEN
        RAISE EXCEPTION 'La conexión no apunta a la copia experimental';
    END IF;
    UPDATE pms_rates
    SET nightly_amount = 50001.00
    WHERE id = '00000000-0000-0000-0000-000000000000'::uuid
      AND property_id = 'ID_PMS' AND currency_code = 'ARS'
      AND nightly_amount = 50000.00;
    GET DIAGNOSTICS touched = ROW_COUNT;
    IF touched <> 1 THEN
        RAISE EXCEPTION 'Se esperaba una tarifa, afectadas %', touched;
    END IF;
    UPDATE calendar_days
    SET is_available = false
    WHERE property_id = 'ID_PMS' AND date = DATE '2026-06-29' AND is_available = true;
    GET DIAGNOSTICS touched = ROW_COUNT;
    IF touched <> 1 THEN
        RAISE EXCEPTION 'Se esperaba una noche, afectadas %', touched;
    END IF;
END $$;
COMMIT;
```

1. Releer el PMS y ejecutar otro barrido. Confirmar que ambas OTA reflejan el precio nuevo en las siete noches y el cambio de disponibilidad en la fecha seleccionada. Con un fallo controlado en la escritura de disponibilidad de B, verificar el precio nuevo y la disponibilidad anterior antes de recuperar la segunda dimensión.
2. Restaurar el PMS con la misma transacción, intercambiando valores previos y nuevos en `SET` y `WHERE`. Ejecutar otro barrido y comparar las lecturas externas con la línea base.
3. Cambiar la ficha mediante la API del PMS y comprobar el detalle externo. Solicitar `Close`, `Open` y `Remove` para cada canal. Barrer y verificar cada fase antes de solicitar la siguiente. Cierre y apertura conservan los IDs. El retiro se verifica con un `404` y una referencia principal vacía en el PMS. Solicitar un nuevo `Publish` para comprobar la republicación. [Rutas del PMS](../apps/academic-pms/api-endpoints.md#ciclo-de-operaciones-de-publicación)
