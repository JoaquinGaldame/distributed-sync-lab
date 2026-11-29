# API Academic PMS: endpoints y pruebas

Academic PMS es la fuente de verdad interna del laboratorio. Guarda propiedades, incrementa su versión cuando cambia el estado, registra una instantánea de cada versión en `property_changes` y define en qué canales debe estar publicada cada propiedad.

Esta guía usa `http://localhost:5080`. Iniciá PostgreSQL y la API como indica [la guía de importación](importacion-inside-airbnb.md). En Postman, seleccioná **Body → raw → JSON** para `POST /properties` y `PUT /properties/{id}`.

## Endpoints disponibles

| Método | Ruta | Uso |
|---|---|---|
| `GET` | `/health` | Comprueba que el proceso HTTP responde. No verifica la conexión a PostgreSQL. |
| `POST` | `/properties` | Crea una propiedad en versión `1` y registra su primer cambio. |
| `GET` | `/properties/{id}` | Lee el estado actual de una propiedad. |
| `PUT` | `/properties/{id}` | Reemplaza el estado sincronizable; aumenta la versión solo si hay diferencias. |
| `GET` | `/changes?after=0&limit=50` | Lee cambios ordenados por `sequence`, en lotes. |
| `GET` | `/channels` | Lista los canales configurados. |
| `GET` | `/channels/{id}` | Consulta un canal. |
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

> El cursor actual se basa en `sequence`. Antes de usarlo como mecanismo confiable bajo escrituras simultáneas, hay que resolver el posible desfase entre el orden de asignación de secuencias y el orden de confirmación de transacciones.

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

## Publicaciones por propiedad

Cada fila de `publications` relaciona una propiedad con un canal. `published` indica si la propiedad debe considerarse publicada en ese destino y `externalPropertyId` conserva su identidad externa cuando está disponible.

El siguiente `PUT` es idempotente: crea la asociación si no existe y, en caso contrario, actualiza sus valores.

```http
PUT http://localhost:5080/properties/1312225894362522385/publications/1
Content-Type: application/json
```

```json
{
  "externalPropertyId": "OTA-A-847291",
  "published": true
}
```

Una nueva asociación devuelve `201 Created`; una existente devuelve `200 OK`. La propiedad y el canal deben existir. Dentro de un mismo canal, un `externalPropertyId` no puede pertenecer a dos propiedades diferentes.

El futuro Worker deberá seleccionar únicamente asociaciones con `published: true` cuyos canales también tengan `isEnabled: true`. Las credenciales y direcciones HTTP de las OTAs no se almacenan en Academic PMS.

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

El adaptador comunica después el resultado final conocido usando el `operationId` que devolvió el `POST`. Una publicación exitosa puede incluir el ID externo que generó el canal; queda guardado tanto en el registro de operación como en `publications.external_property_id`.

```http
PUT http://localhost:5080/properties/1312225894362522385/publications/1/operations/00000000-0000-0000-0000-000000000000/result
Content-Type: application/json
```

```json
{
  "status": "Succeeded",
  "observedState": "Published",
  "externalPropertyId": "OTA-A-847291",
  "resultCode": null,
  "resultMessage": "Publicación confirmada por el adaptador"
}
```

Los resultados admitidos son `Succeeded`, `Failed` y `OutcomeUnknown`; estados observados: `Absent`, `Published`, `Closed` y `Removed`. Un resultado exitoso debe concordar con el comando: `Publish`/`Open` con `Published`, `Close` con `Closed` y `Remove` con `Removed`. Repetir el mismo resultado es idempotente; intentar cambiar uno ya registrado devuelve conflicto. La respuesta incluye `isCurrentOperation` para indicar si no existe un comando posterior más reciente.

`PUT /properties/{propertyId}/publications/{channelId}` sigue disponible para administrar directamente la relación y su estado deseado. Las rutas de operaciones se usan cuando se necesita historial explícito del ciclo de vida y correlación con la sincronización.

## Cuidado con el estado experimental

Crear o actualizar propiedades manualmente después de importar Inside Airbnb modifica los conteos y el historial del PMS. Para comprobar el baseline importado, ejecutá primero las verificaciones de la guía de importación; reservá las pruebas de este tutorial para antes de la carga o para una ejecución local que luego reiniciarás de forma controlada.
