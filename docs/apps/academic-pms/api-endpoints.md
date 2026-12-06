# API Academic PMS: endpoints y pruebas

Academic PMS es la fuente de verdad interna del laboratorio. Incrementa la versión de la ficha cuando cambia y guarda una instantánea en `property_changes`. El campo `properties.price` pertenece a esa ficha. El precio por noche se consulta en `pms_rates` y la disponibilidad observada en `calendar_days`. Ambas lecturas operativas se usan en el [alcance experimental](../../design/alcance-experimental.md).

Esta guía usa `http://localhost:5080`. Iniciá PostgreSQL y la API como indica [la guía de importación](importacion-inside-airbnb.md). En Postman, seleccioná **Body → raw → JSON** para `POST /properties` y `PUT /properties/{id}`.

## Endpoints disponibles

| Método | Ruta | Uso |
|---|---|---|
| `GET` | `/health` | Comprueba que el proceso HTTP responde. No verifica la conexión a PostgreSQL. |
| `POST` | `/properties` | Crea una propiedad en versión `1` y registra su primer cambio. |
| `GET` | `/properties?search=palermo&limit=50` | Busca por ID exacto o por un fragmento del nombre, con paginación por cursor. Con `page=1` devuelve una página numerada y los totales. |
| `GET` | `/properties/{id}` | Lee el estado actual de una propiedad. |
| `GET` | `/properties/{id}/operational-summary` | Consulta la evaluación y los conteos de datos operativos. |
| `GET` | `/properties/{id}/resources` | Lista recursos activos e inactivos e indica cuáles son reservables. |
| `GET` | `/properties/{id}/rates` | Lee tarifas por noche, con filtro opcional de fechas. |
| `GET` | `/properties/{id}/reservations` | Lee reservas y sus estados, con filtro opcional de fechas. |
| `GET` | `/properties/{id}/maintenance-orders` | Lee mantenimientos y sus estados, con filtro opcional de fechas. |
| `GET` | `/properties/{id}/calendar?from=2026-07-01&until=2026-07-09` | Lee el calendario observado en el CSV para un intervalo explícito. |
| `GET` | `/properties/{id}/operational-changes` | Lee los eventos operativos en orden de secuencia. |
| `GET` | `/properties/{id}/experimental-provenance` | Lee la marca de evaluación y la procedencia de los registros sintéticos. |
| `PUT` | `/properties/{id}` | Reemplaza el estado sincronizable; aumenta la versión solo si hay diferencias. |
| `GET` | `/changes?after=0&limit=50` | Lee cambios ordenados por `sequence`, en lotes. |
| `GET` | `/channels` | Lista los canales configurados. |
| `GET` | `/channels/{id}` | Consulta un canal. |
| `GET` | `/publications` | Lista publicaciones de todos los alojamientos con filtros y paginación numerada. |
| `GET` | `/publication-operations` | Lista operaciones de todos los alojamientos con filtros y paginación numerada. |
| `POST` | `/channels` | Crea un canal. |
| `PUT` | `/channels/{id}` | Actualiza el nombre y la habilitación de un canal. |
| `GET` | `/properties/{propertyId}/publications` | Lista las publicaciones de una propiedad. |
| `GET` | `/properties/{propertyId}/publications/{channelId}` | Consulta la publicación de una propiedad en un canal. |
| `PUT` | `/properties/{propertyId}/publications/{channelId}` | Crea o actualiza la publicación de una propiedad en un canal. |
| `GET` | `/properties/{propertyId}/publications/{channelId}/operations` | Consulta los comandos lógicos de publicación y sus resultados conocidos. |
| `POST` | `/properties/{propertyId}/publications/{channelId}/operations` | Solicita `Publish`, `Close`, `Open` o `Remove` para una publicación. |
| `PUT` | `/properties/{propertyId}/publications/{channelId}/operations/{operationId}/result` | Registra el resultado conocido de un comando solicitado. |
| `POST` | `/imports/inside-airbnb` | Carga el CSV elegido; ver [guía de importación](importacion-inside-airbnb.md). |
| `POST` | `/imports/inside-airbnb/calendar` | Carga `calendar.csv` después de importar las propiedades. |
| `POST` | `/experimental-scenarios/pms-v1/initialize` | Genera datos de prueba para los alojamientos importados pendientes, por lotes. |
| `GET` | `/experimental-scenarios/pms-v1/status` | Consulta el avance acumulado de la evaluación. |

## Inspeccionar un alojamiento procesado en Postman

Configurá `baseUrl` con `http://localhost:5080` y ejecutá estas solicitudes GET sin cuerpo. El ejemplo usa **Excelente Recoleta Calas** (`1000043599728796614`), el primer alojamiento por ID del snapshot y parte del primer lote si se inicializó después de cargar el calendario.

| Solicitud | Respuesta esperada |
|---|---|
| `{{baseUrl}}/properties?search=1000043599728796614&limit=1` | `items` con el ID como texto, el nombre, `neighbourhood: "Recoleta"` y `roomType: "ENTIRE_HOME"`. Guardá `items[0].id` como `propertyId`. |
| `{{baseUrl}}/properties/{{propertyId}}` | Ficha descriptiva del alojamiento. |
| `{{baseUrl}}/properties/{{propertyId}}/operational-summary` | `evaluationStatus: "evaluated"`, `resourceCount: 1` y `rateCount: 1`. |
| `{{baseUrl}}/properties/{{propertyId}}/rates?from=2026-07-08&until=2026-07-09` | Una tarifa en ARS con `isSynthetic: true`, vigente desde el `2026-07-08` hasta el `2026-08-07` exclusivo. Copiá su `id` y `resourceId`. |
| `{{baseUrl}}/properties/{{propertyId}}/resources` | Un recurso activo y reservable cuyo `id` coincide con `resourceId` de la tarifa. |
| `{{baseUrl}}/properties/{{propertyId}}/reservations?from=2026-07-08&until=2026-08-07` | Una reserva `Confirmed` con el mismo `resourceId` de la tarifa. |
| `{{baseUrl}}/properties/{{propertyId}}/maintenance-orders?from=2026-07-08&until=2026-08-07` | `200 OK` con `items: []` en este alojamiento. |
| `{{baseUrl}}/properties/{{propertyId}}/calendar?from=2026-07-01&until=2026-07-09` | El 1 figura `unobserved`, el 2 figura `unavailable` y el 8 figura `available` según el CSV. |
| `{{baseUrl}}/properties/{{propertyId}}/operational-changes?after=0&limit=50` | Eventos como `CalendarSnapshotImported` y `RateDefined`. El `RateDefined` generado tiene el mismo `resourceId` e intervalo que la tarifa. |
| `{{baseUrl}}/properties/{{propertyId}}/experimental-provenance?limit=50` | La marca de evaluación y la procedencia de la tarifa. Buscá `entityType: "PmsRate"` con `entityId` igual al ID de la tarifa. La fila incluye `ruleVersion`, `seed` y `sourceSnapshot`. |
| `{{baseUrl}}/experimental-scenarios/pms-v1/status` | Con 27.890 alojamientos importados y solo el primer lote de 5.000 evaluado, devuelve `totalImportedProperties: 27890`, `evaluatedProperties: 5000` y `pendingProperties: 22890`. |

La ficha operativa puede indicar `pending`, `pendingReevaluation`, `evaluated` o `notApplicable` para un alta manual. `evaluationOutcome` y `evaluatedAt` muestran la última marca guardada. El estado acumulado divide los pendientes en `propertiesNotEvaluated` y `propertiesPendingReevaluation`. Un alojamiento evaluado sin calendario pasa al segundo grupo cuando llegan observaciones. Los contadores `propertiesWithoutCalendar`, `propertiesWithoutAvailableDates` y `propertiesWithoutSuitableStay` corresponden a la evaluación vigente de los alojamientos ya evaluados.

Las colecciones paginadas por cursor devuelven `items`, `nextAfter` y `hasMore`. `limit` acepta de 1 a 100 y vale 50 por defecto. Si `hasMore` es `true`, copiá `nextAfter` a `after` y conservá los filtros. Los cursores se devuelven como texto. El orden es por ID de alojamiento, clave de recurso, UUID del registro, secuencia de evento o ID de procedencia, según la ruta.

Para el catálogo general con paginación numerada, usá `GET /properties?page=1&limit=50`. Devuelve `items`, `page`, `pageSize`, `totalItems` y `totalPages`. Los totales incluyen solo los resultados de `search` cuando se envía ese filtro. Si pedís una página posterior a la última, la API devuelve la última página disponible. Con cero resultados, devuelve `items: []`, `page: 1` y `totalPages: 0`. Enviá solo uno de los parámetros `page` y `after`.

Para tarifas, reservas y mantenimientos podés omitir ambas fechas o enviar el par `from` y `until` en formato `YYYY-MM-DD`. Se incluyen los registros que se superponen con `[from, until)`. El calendario requiere ambas fechas, admite hasta 366 días y devuelve un item por día. Una reserva sintética puede coincidir con un día que el CSV marcó `available`. Los filtros inválidos devuelven `400 Bad Request` y un alojamiento inexistente devuelve `404 Not Found`.

## Inicializar el escenario experimental en Postman

Con Academic PMS levantado y el esquema PMS v2 aplicado, abrí una solicitud **POST** y elegí **Body → none**. Para procesar solo hasta 5.000 pendientes en esa llamada, usá:

```text
http://localhost:5080/experimental-scenarios/pms-v1/initialize?batchSize=5000&maxProperties=5000
```

`batchSize` indica cuántos pendientes se guardan en una transacción y vale 5.000 por defecto. `maxProperties` limita el total de esa solicitud. Ambos parámetros deben ser enteros positivos. Al omitir `maxProperties`, el PMS sigue hasta agotar los pendientes de la llamada. Por ejemplo:

```text
http://localhost:5080/experimental-scenarios/pms-v1/initialize?batchSize=10000
```

Si quedaban 2.000 pendientes, el PMS confirma un lote de 2.000 y devuelve `200 OK`. La respuesta incluye `totalImportedProperties`, `pendingAtStart`, `propertiesConsidered`, `pendingRemaining`, `batchesCommitted` y los contadores de creación. Al repetir la llamada sobre el mismo snapshot, observá que solo se procesan los que quedaron pendientes. Una vez completada la población, todos los contadores de esa llamada quedan en cero, salvo el total importado. Si otra inicialización está en curso, el PMS devuelve `409 Conflict`.

## Crear una propiedad manual

Usá un ID que no coincida con un identificador importado del dataset:

```http
POST http://localhost:5080/properties
Content-Type: application/json
```

```json
{
  "id": "LAB-TEST-001",
  "sourceListingId": null,
  "name": "Casa de prueba",
  "price": 150,
  "roomType": "ENTIRE_HOME",
  "neighbourhood": "Palermo",
  "latitude": -34.58,
  "longitude": -58.42,
  "minimumNights": 2
}
```

Respuesta esperada: **`201 Created`**, cabecera `Location: /properties/LAB-TEST-001` y un JSON con esos campos, `version: 1` y `updatedAt`. Si el ID ya existe, responde `409 Conflict`; un estado inválido responde `400 Bad Request`.

`sourceListingId` vincula una propiedad importada con su identificador original y no se cambia mediante `PUT`. Para una propiedad manual puede ser `null`. Los valores aceptados de `roomType` son `ENTIRE_HOME`, `PRIVATE_ROOM`, `HOTEL_ROOM` y `SHARED_ROOM`. El precio debe ser no negativo y admitir como máximo dos decimales; `minimumNights` debe ser al menos `1`.

## Consultar y actualizar

```http
GET http://localhost:5080/properties/LAB-TEST-001
```

Respuesta esperada: **`200 OK`** con el estado y su versión. Un ID inexistente devuelve `404 Not Found`.

Para actualizar, enviá el **estado completo**, aunque solo cambie un valor:

```http
PUT http://localhost:5080/properties/LAB-TEST-001
Content-Type: application/json
```

```json
{
  "name": "Casa de prueba",
  "price": 170,
  "roomType": "ENTIRE_HOME",
  "neighbourhood": "Palermo",
  "latitude": -34.58,
  "longitude": -58.42,
  "minimumNights": 2
}
```

Respuesta esperada: **`200 OK`**, `price: 170` y `version: 2`. Si repetís exactamente el mismo `PUT`, permanece en versión `2` y no aparece otro cambio. Un ID inexistente devuelve `404 Not Found`; un estado inválido, `400 Bad Request`; un conflicto de actualización concurrente detectado, `409 Conflict`.

## Consultar cambios por lotes

```http
GET http://localhost:5080/changes?after=0&limit=2
```

La respuesta contiene `items`, `nextAfter` y `hasMore`. Cada item incluye `sequence`, un `event` con ID, propiedad, versión y fecha, y `desiredState` con la instantánea de esa versión. Para leer el lote siguiente, usá el `nextAfter` recibido:

```text
GET /changes?after=<nextAfter anterior>&limit=2
```

Continuá hasta recibir `items: []` y `hasMore: false`. `after` debe ser mayor o igual a `0`; `limit` debe estar entre `1` y `100` (por defecto, `50`). Leer un evento **no confirma** que una OTA esté sincronizada: el futuro Worker conservará su avance después del procesamiento.

> El cursor se basa en `sequence`. Una transacción con secuencia mayor puede confirmar primero y hacer que el consumidor omita la menor al avanzar `after`. `/changes` registra cambios de ficha. La [frontera experimental](../../design/alcance-experimental.md#frontera-experimental) describe la activación de cada estrategia.

## Canales de publicación

`channels` es el catálogo de destinos lógicos disponibles. El esquema incorpora inicialmente `ota-a`, `ota-b` y `ota-replace-simulator`. El campo `isEnabled` permite deshabilitar globalmente un destino sin alterar las publicaciones asociadas. El código es estable y no se modifica mediante `PUT`.

Para crear otro canal:

```http
POST http://localhost:5080/channels
Content-Type: application/json
```

```json
{
  "code": "ota-example",
  "name": "OTA Example",
  "isEnabled": true
}
```

El código debe contener solamente letras minúsculas, números y guiones. Una creación válida devuelve `201 Created`; un código repetido devuelve `409 Conflict`.

Para modificar su nombre o habilitación:

```http
PUT http://localhost:5080/channels/1
Content-Type: application/json
```

```json
{
  "name": "OTA A",
  "isEnabled": false
}
```

## Catálogos globales de publicaciones y operaciones

`GET /publications` y `GET /publication-operations` permiten descubrir registros existentes antes de seleccionar una propiedad. Ambos devuelven `items`, `page`, `pageSize`, `totalItems` y `totalPages`. Cada item incluye `propertyId`, `propertyName`, `channelId`, `channelName` y `channelCode`, además de los campos propios de la publicación u operación.

| Parámetro | Alcance | Uso |
|---|---|---|
| `page` | Ambos | Página positiva, por defecto `1`. |
| `limit` | Ambos | Entre `1` y `100`, por defecto `25`. |
| `search` | Ambos | Hasta 255 caracteres. Busca por ID PMS exacto, fragmento del nombre del alojamiento, nombre o código del canal e ID externo. En operaciones también admite UUID de operación exacto, fragmentos del código y mensaje del resultado. |
| `propertyId` | Ambos | ID PMS exacto, opcional. |
| `channelId` | Ambos | ID positivo del canal, opcional. |
| `published` | Publicaciones | Estado deseado, `true` o `false`. |
| `operation` | Operaciones | `Publish`, `Open`, `Close` o `Remove`. |
| `status` | Operaciones | `Requested`, `Succeeded`, `Failed` u `OutcomeUnknown`. |
| `from`, `until` | Operaciones | Par opcional de fechas `YYYY-MM-DD`. Filtra solicitudes en el intervalo UTC `[from, until)`. |

Las publicaciones se ordenan por `updatedAt` descendente, con desempate por propiedad y canal. Las operaciones se ordenan por `requestedAt` descendente, con desempate por su ID interno descendente. La secuencia de una operación conserva su alcance por pareja propiedad/canal.

Los filtros, el conteo y la paginación se resuelven en PostgreSQL. El conteo y los items de cada respuesta comparten una transacción de lectura con aislamiento `RepeatableRead`. Cada solicitud devuelve únicamente su página y los nombres asociados mediante joins. Una página posterior a la última se ajusta a la última disponible. Con cero resultados se devuelve `page: 1`, `totalPages: 0` e `items: []`. Los filtros inválidos responden `400 Bad Request`.

Estas rutas realizan lecturas del estado e historial existentes. Las rutas por propiedad y canal siguen disponibles para las consultas contextuales y las operaciones de escritura conservan sus contratos.

## Publicaciones por propiedad

Cada fila de `publications` relaciona una propiedad con un canal. `published` indica si la propiedad debe considerarse publicada en ese destino y `externalPropertyId` conserva su identidad externa cuando está disponible.

El siguiente `PUT` es idempotente: crea la asociación si no existe y, en caso contrario, actualiza sus valores.

```http
PUT http://localhost:5080/properties/1312225894362522385/publications/1
Content-Type: application/json
```

```json
{
  "externalPropertyId": "847291",
  "published": true
}
```

Una nueva asociación devuelve `201 Created`; una existente devuelve `200 OK`. La propiedad y el canal deben existir. Dentro de un mismo canal, un `externalPropertyId` no puede pertenecer a dos propiedades diferentes.

Las estrategias consideran los canales habilitados. E1 puede publicar alojamientos sin asociación previa y procesa las intenciones del ciclo de vida de las asociaciones existentes. Las credenciales y direcciones HTTP de las OTA se configuran en la estrategia.

## Ciclo de operaciones de publicación

Las rutas de operaciones complementan las rutas existentes de `channels` y `publications`; no las reemplazan. Cada solicitud recibe un `operationId` y una secuencia creciente dentro de la pareja propiedad/canal. `publication_operations` guarda el comando y su resultado de negocio. Los intentos de red, reintentos y errores técnicos individuales corresponden al almacén operacional de la estrategia de sincronización y se correlacionan usando `operationId`.

Solicitar un comando devuelve **`202 Accepted`** y registra la intención del PMS. `Publish` y `Open` dejan `publications.published` en `true`; `Close` y `Remove` lo dejan en `false`. El adaptador del canal decide cómo ejecutar cada comando. En particular, el PMS no supone que `Remove` signifique lo mismo que `Close` en todos los canales.

```http
POST http://localhost:5080/properties/1312225894362522385/publications/1/operations
Content-Type: application/json
```

```json
{ "operation": "Publish" }
```

El solicitante puede enviar `ifUnrequested: true` con `Publish` para el alta inicial. Si ya existe un comando para esa pareja, el PMS devuelve el último sin crear otro ni cambiar el estado deseado. El adaptador comunica el resultado conocido mediante el `operationId`. Un resultado exitoso vigente persiste el ID externo y un retiro exitoso vigente lo limpia. Los resultados de comandos superados quedan en el historial.

```http
PUT http://localhost:5080/properties/1312225894362522385/publications/1/operations/00000000-0000-0000-0000-000000000000/result
Content-Type: application/json
```

```json
{
  "status": "Succeeded",
  "observedState": "Published",
  "externalPropertyId": "847291",
  "resultCode": null,
  "resultMessage": "Publicación confirmada por el adaptador"
}
```

Los resultados admitidos son `Succeeded`, `Failed` y `OutcomeUnknown`; estados observados: `Absent`, `Published`, `Closed` y `Removed`. Un resultado exitoso debe concordar con el comando: `Publish`/`Open` con `Published`, `Close` con `Closed` y `Remove` con `Removed`. Repetir el mismo resultado es idempotente; intentar cambiar uno ya registrado devuelve conflicto. La respuesta incluye `isCurrentOperation` para indicar si no existe un comando posterior más reciente.

`PUT /properties/{propertyId}/publications/{channelId}` sigue disponible para administrar directamente la relación y su estado deseado. Las rutas de operaciones se usan cuando se necesita historial explícito del ciclo de vida y correlación con la sincronización.

## Cuidado con el estado experimental

Crear o actualizar propiedades manualmente después de importar Inside Airbnb modifica los conteos y el historial del PMS. Para comprobar el baseline importado, ejecutá primero las verificaciones de la guía de importación; reservá las pruebas de este tutorial para antes de la carga o para una ejecución local que luego reiniciarás de forma controlada.
