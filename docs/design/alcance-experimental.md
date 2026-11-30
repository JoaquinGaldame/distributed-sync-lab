# Alcance experimental de la sincronización de calendarios

## Operación y datos fuente

La campaña compara E1, E2 y E3 al sincronizar el precio nocturno y la disponibilidad binaria de alojamientos del Academic PMS hacia OTA A y OTA B. El PMS es la fuente de verdad. Cada alojamiento tiene un único recurso activo y reservable, capacidad externa de una unidad, moneda ARS y publicaciones verificadas en ambos canales antes de cada corrida.

La unidad de sincronización es un alojamiento y su recurso durante una ventana fija por escenario. Se expresa con fechas civiles `YYYY-MM-DD` y el intervalo `[from, until)`. La validación inicial cubre siete noches. Para corridas oficiales se configura el tamaño de la ventana dentro de los límites de los contratos utilizados. Ambas OTA y `DateWindow` admiten 730 noches por solicitud o ventana. La lectura HTTP del calendario del PMS admite 366 por consulta.

Cada noche requiere una observación en `calendar_days` y exactamente una tarifa positiva aplicable en `pms_rates`. Una tarifa general y una del recurso que coinciden se consideran ambiguas. Una fecha sin observación invalida una muestra de esta campaña y se conserva como desconocida en el modelo general. El precio de la ficha en `properties.price` pertenece al snapshot descriptivo. El contenido, las restricciones de estancia, las reservas, los mantenimientos, la conversión de moneda y el ciclo de publicación quedan fuera de la campaña. [Lecturas del PMS](../apps/academic-pms/api-endpoints.md), [reglas de proyección](integrations-core-y-ciclo-de-publicacion.md#matriz-de-calendario).

## Preparación y correspondencias

Partir del snapshot documentado de Inside Airbnb, su calendario y la inicialización determinista del PMS. Confirmar el historial EF y los catálogos. Registrar las versiones, hashes, regla y semilla, ventana e IDs internos de la muestra. Seleccionar alojamientos con cobertura de ambas dimensiones, y conservar los valores fuente de las noches seleccionadas como línea base. [Importación del snapshot](../apps/academic-pms/importacion-inside-airbnb.md), [inicialización y procedencia](../database/academic-pms/v2/README.md#fixture-determinista-sin-otra-importación).

| Identidad | Fuente de la correspondencia |
| --- | --- |
| Alojamiento del PMS y recurso | `properties.id` y `property_resources.resource_key`. Conservar también el UUID de recurso para verificar su tarifa. |
| Destinos habilitados | `channels.code` igual a `ota-a` u `ota-b`, con `is_enabled=true`. Usar el ID del canal del entorno. |
| Propiedad A y anuncio B | `publications` por `(property_id, channel_id)`, con `published=true`. El campo `external_property_id` guarda un entero positivo de A o el UUID del anuncio B. Confirmar propiedad `active` en A y anuncio `LIVE` en B. |
| Unidad y plan de A | Fixture experimental con `ExternalMapping` para `ReservableResource` y `PricingConfiguration`, asociados al mismo `resource_key`. Verificar la jerarquía propiedad → unidad → plan y que unidad y plan estén activos. |

La preparación registra los IDs devueltos por las altas o confirma los de recursos ya existentes. Los códigos externos de correlación de A son distintos de sus IDs generados. Verificar la moneda de ambos recursos externos, escribir el calendario inicial mediante las APIs y comprobarlo por lectura. El fixture y las publicaciones permanecen fijos durante la corrida. Si una restauración recrea recursos con IDs distintos, regenerar sus correspondencias antes de usar el escenario. [Diseño de identidades](integrations-core-y-ciclo-de-publicacion.md#ciclo-de-publicación-e-identidades).

## Frontera experimental

| Estrategia | Activación aprobada |
| --- | --- |
| E1, batch centralizado | Descubre el estado confirmado del PMS mediante barrido periódico de la muestra. |
| E2, orquestación HTTP | Recibe una solicitud HTTP posterior al commit del cambio fuente. |
| E3, eventos | Se activa con una notificación posterior al commit y la procesa mediante RabbitMQ. |

La pérdida del disparo inicial entre el commit y la entrega a la estrategia queda fuera de la primera campaña. Los resultados cubren fallos posteriores a la activación, incluida la comunicación con las OTA. El protocolo de la campaña deja fuera Transactional Outbox y CDC. Las variantes reactivas pueden correlacionar el trabajo con el alojamiento y la mutación confirmada, con la ventana fijada en la configuración. Cada estrategia define sus contratos internos.

El instrumento experimental es responsable de las mutaciones y el futuro Experiment Runner asumirá esa función. Aplica valores absolutos en una sola transacción sobre una copia experimental y restaurable del PMS, valida las identidades, cobertura y filas afectadas, y registra cada cambio como sintético con identificador de corrida y mutación, valores previos y nuevos, y momento de confirmación. Los archivos originales y la procedencia importada se preservan. Las estrategias tienen acceso de solo lectura al PMS y se comunican con las OTA mediante sus APIs HTTP.

`properties.version` y `/changes` corresponden a cambios de ficha. Si una transacción confirma una secuencia menor después de que el consumidor avanzó, el cursor puede omitirla. `operational_changes` registra hechos de inicialización y su secuencia de identidad tampoco representa el orden de confirmación ni permite reconstruir calendarios históricos. La campaña sincroniza el estado confirmado disponible al leer. Una operación de lectura y proyección debe usar un mismo estado operativo coherente para ambas OTA. Los esquemas [`PropertyChangedEvent` y `SyncPropertyCommand` v1](../../packages/contracts/README.md) quedan como contratos históricos.

## Proyección, éxito y convergencia

| Dimensión | OTA A | OTA B |
| --- | --- | --- |
| Precio | Decimal exacto de hasta dos decimales dentro de `numeric(12,2)`, asociado al plan. | Entero exacto en centavos de ARS, asociado al anuncio. La lectura debe informar `OVERRIDE`. |
| Disponible / cerrado | Inventario de unidad `(available_units, closed)` igual a `(1,0)` o `(0,1)`. | Estado de anuncio por fecha `OPEN` o `BLOCKED`. |
| Escritura y lectura | `POST /availability/sync` puede escribir ambas dimensiones juntas en una transacción. Leer con `POST /availability/list`. | `PUT /listings/{id}/prices` y `PUT /listings/{id}/availability` confirman en transacciones independientes. Leer con `GET /listings/{id}/calendar`. |

- **Estado inicial.** Calendario fuente y proyección equivalente confirmada en ambos destinos, para todos los IDs y noches de la muestra.
- **Unidad de workload.** Una mutación confirmada para un alojamiento que cambia precio, disponibilidad o ambos. Una unidad lógica puede provocar más de una escritura externa.
- **Estado deseado.** Calendario proyectado de un estado coherente y confirmado del PMS. El último estado fuente confirmado determina el oráculo final.
- **Estado observado.** Valores leídos de cada destino, comparados por identidad, fecha, moneda y dimensión con su proyección esperada.
- **Éxito de una operación.** La lectura acredita los valores esperados de las dimensiones aplicables. Si una mutación posterior sustituyó la expectativa antes de poder verificarla, se registra como superada. Una respuesta HTTP exitosa, por sí sola, es insuficiente.
- **Convergencia.** Tras la última mutación y el cese de los fallos, ambos destinos coinciden con el oráculo final en todas las noches y dimensiones dentro del plazo del escenario. La comprobación final exige que hayan terminado las entregas pendientes o tardías que puedan revertir el estado.

Un fallo parcial conserva evidencia por destino y dimensión. Si B solo aplicó el precio, la disponibilidad sigue pendiente. Un timeout o respuesta perdida deja el resultado desconocido hasta reconciliarlo por lectura. Las API pueden aceptar una escritura tardía con valores obsoletos. Cada estrategia debe tratar entregas superadas y reconciliar el estado vigente.

Para comparar se fijan estado inicial, muestra, contratos y versión de la biblioteca, horario y orden de mutaciones, recursos, condiciones de fallo externo, plazo y frecuencia de comprobación. La latencia parte del commit fuente e incluye la espera del barrido en E1. Los fallos propios de una arquitectura se informan con su punto de inyección y se interpretan por separado de los fallos comunes.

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

Crear o verificar la jerarquía activa de A con `POST /properties`, `POST /properties/{aProperty}/units` y `POST /properties/{aProperty}/units/{aUnit}/rate-plans`. Resolver moneda, tipos, idioma y política de cancelación con `GET /catalogs/currencies`, `/catalogs/property-types`, `/catalogs/unit-types`, `/catalogs/languages` y `/catalogs/cancellation-policies`. Crear o verificar el anuncio `LIVE` de B con `POST /listings` y `GET /listings/{listingId}`. Usar ARS en ambas OTA y `totalUnits=1` en A. Cada alta devuelve `data.id`. [Cuerpos preparados para A](../../apps/main-worker/integrations-core/OtaA/OtaAAdapter.cs), [ejemplos HTTP de B](../../apps/ota-b-simulator/OtaBSimulator.http).

Registrar las publicaciones con `PUT /properties/{propertyId}/publications/{channelId}`, pasando `externalPropertyId` como texto y `published` como `true`. Verificar con `GET /properties/{propertyId}/publications` y con los detalles de los recursos externos. Conservar los cuatro IDs externos y el mapping del recurso.

Para proyectar un estado, preparar tres cuerpos JSON conforme a la tabla de proyección. `a-calendar.json` contiene los tres IDs numéricos y una entrada por noche en `days`. `b-prices.json` y `b-availability.json` contienen `periods` de una noche, con `from`, `until` y `amountMinor` o `stateCode` según corresponda. El final de cada intervalo es el día siguiente. Los archivos son auxiliares locales. Usar los mismos comandos con los cuerpos de cada fase.

```powershell
# Completar $aProperty, $aUnit, $aPlan y $listingId con los IDs verificados.
$aRead = @{
  property_id = [long]$aProperty; unit_id = [long]$aUnit
  rate_plan_id = [long]$aPlan; start_date = $from; days = 7
} | ConvertTo-Json
Invoke-RestMethod "$a/availability/sync" -Method Post -ContentType 'application/json' -InFile a-calendar.json
Invoke-RestMethod "$b/listings/$listingId/prices" -Method Put -ContentType 'application/json' -InFile b-prices.json
Invoke-RestMethod "$b/listings/$listingId/availability" -Method Put -ContentType 'application/json' -InFile b-availability.json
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

1. Releer el PMS y comprobar que el nuevo precio cubre las siete noches y que cambió únicamente el estado de la fecha elegida. Preparar los cuerpos de los tres requests a partir de ese estado.
2. Aplicar el cambio en A. En B ejecutar solo el `PUT` de precios y releer el calendario. El precio nuevo con `OVERRIDE` y la disponibilidad anterior del día mutado son evidencia de estado parcial.
3. Completar el `PUT` de disponibilidad de B y releer ambas OTA. La prueba pasa cuando las siete noches de ambos destinos coinciden con el PMS en las dos dimensiones.
4. Restaurar el PMS con la misma transacción, intercambiando valores previos y nuevos en los `SET` y los `WHERE`. Releer el PMS y aplicar los cuerpos de la línea base a ambas OTA. Repetir las lecturas y comparar con el estado inicial guardado. Conservar evidencia de los IDs, ventana, valores por fase y resultados de cada verificación.
