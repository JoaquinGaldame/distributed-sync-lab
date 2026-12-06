# Consola local del laboratorio

La consola permite inspeccionar propiedades, cambios y operaciones de publicación del Academic PMS, y consultar el estado de las OTA simuladas. Los datos de cada fuente se muestran con la hora de consulta en UTC. Experimentos indica que las ejecuciones todavía no están disponibles.

## Probar solo el frontend

Desde la raíz, con Node.js 24 y npm:

```powershell
cd apps/lab-console
npm ci
npm run build
npm run preview
```

Abrí [la consola compilada](http://127.0.0.1:4173). El build comprueba TypeScript y genera `apps/lab-console/dist/`. Para editar y ver los cambios al instante, usá `npm run dev` y abrí [la consola de desarrollo](http://127.0.0.1:5174).

En `dev` y `preview`, la consola consulta por defecto el Academic PMS en `http://localhost:5080`. Levantalo por separado con `dotnet run --project apps/academic-pms/AcademicPms.csproj --urls http://localhost:5080`. **Propiedades PMS** abre el catálogo general y muestra el total de resultados, el rango visible y la cantidad de páginas. Podés elegir 10, 25, 50 o 100 registros por página, ir directamente a un número de página y buscar por ID o nombre. Al buscar, los totales corresponden a los resultados del filtro.

Si el PMS usa otro puerto, definí `LAB_PMS_ORIGIN`. Si querés consultar también las OTA desde `preview` o `dev`, iniciá el perfil de Compose y definí `$env:LAB_CONSOLE_ORIGIN = 'http://127.0.0.1:5173'`. Reiniciá Vite al cambiar estas variables. Para abrir solamente la interfaz sin conexión a ninguna API, definí `$env:LAB_CONSOLE_OFFLINE = '1'` antes de iniciar Vite.

## Probar con datos reales mediante Compose

Desde la raíz del repositorio:

```powershell
docker compose --profile console up -d --build --wait
```

Abrí [la consola en Compose](http://127.0.0.1:5173). Las APIs también se publican en loopback para la preparación y verificación manual. PMS usa el puerto `5080`, OTA A `5160` y OTA B `5161`. Para cambiar los puertos, podés definir `LAB_CONSOLE_PORT`, `LAB_PMS_PORT`, `LAB_OTA_A_PORT` y `LAB_OTA_B_PORT` antes de arrancar.

Si la base es nueva o está incompleta, aplicá los procedimientos correspondientes de [Academic PMS](../academic-pms/importacion-inside-airbnb.md), [OTA A](../ota-a-simulator/guide.md) y [OTA B](../ota-b-simulator/README.md). En esas guías, usá los puertos indicados arriba para las solicitudes HTTP a las APIs y omití `dotnet run` si Compose ya las está sirviendo. Compose reutiliza el volumen PostgreSQL y deja la migración, la carga del dataset y los catálogos como pasos explícitos.

Para volver al entorno con solo PostgreSQL, detené los servicios del perfil:

```powershell
docker compose --profile console stop lab-console academic-pms ota-a-simulator ota-b-simulator
```

## Recorrido de verificación

1. En **Resumen**, contrastá los conteos con `GET /experimental-scenarios/pms-v1/status` del PMS.
2. En **Propiedades PMS**, buscá `1000043599728796614` con el snapshot preparado. Consultá calendario, tarifa, cambios operativos y procedencia utilizando los intervalos de la [guía de endpoints](../academic-pms/api-endpoints.md). Comprobá también la paginación del listado y del flujo descriptivo global.
3. Desde el menú, **Publicaciones** muestra las asociaciones de todos los alojamientos y **Sincronizaciones** muestra las solicitudes más recientes. Filtrá por nombre, ID, canal o estado y comprobá sus totales y paginación. Desde una fila podés abrir la propiedad, sus operaciones o el destino externo. El estado deseado viene de la publicación PMS y los resultados provienen del historial del comando.
4. En **Estado en OTA**, consultá una propiedad que tenga IDs externos registrados en el PMS. Elegí unidad y plan de A y aplicá un rango. Si ambos destinos responden, sus observaciones se alinean por día. Los importes de B conservan la unidad menor y el origen de precio devueltos por el simulador.
5. En **Observabilidad**, comprobá las sondas de cada API. El PMS expone respuesta HTTP y las OTA agregan una sonda de conexión a PostgreSQL.

El proxy de la consola admite únicamente las rutas de lectura que usa el frontend. La excepción de método es `POST /availability/list` de OTA A, que es una consulta. Para preparar registros de verificación, usá las APIs directas en una instancia o una muestra de laboratorio preparada para ese fin.

## Inspección funcional de publicaciones

El menú conserva el catálogo PMS y agrega **Canales** y **Publicaciones**. **Publicaciones** y **Sincronizaciones** abren sus listados globales al ingresar desde el menú. Al abrir una propiedad, la pestaña **Publicaciones** muestra su canal, estado deseado (`published`), ID externo y fechas. Los enlaces de una propiedad y la navegación contextual conservan el parámetro `property` y, cuando corresponde, `channel`. Las acciones **Ver todas las publicaciones** y **Ver todas las operaciones** vuelven a los listados globales.

Los listados globales consultan páginas de 25 registros por defecto y permiten elegir 10, 25, 50 o 100. La búsqueda, los filtros, los totales y la paginación se aplican en el servidor sobre todo el conjunto. Cada fila muestra el nombre del alojamiento y el canal. Los filtros se conservan en la URL y al cambiar un filtro se vuelve a la primera página. El selector de propiedad sigue disponible como filtro opcional, con búsquedas por nombre o ID paginadas en grupos de diez alojamientos.

**Sincronizaciones** presenta cada operación con su secuencia, `operationId`, comando, estado de procesamiento (`status`), estado observado reportado (`observedState`), ID externo del resultado, código, mensaje y fechas UTC. Ofrece las representaciones Tabla y Cronología. El listado global ordena primero las solicitudes más recientes. En la consulta contextual, el resumen identifica la última operación de la pareja propiedad/canal por su secuencia, los filtros actúan sobre el historial recibido y la tabla muestra hasta 25 operaciones por página. El endpoint contextual conserva la devolución del historial completo de esa pareja.

**Estado en OTA** permite recorrer los catálogos externos en páginas de 25 registros y abrir directamente un ID entero de OTA A o un UUID de OTA B. La búsqueda y el filtro de estado de esos catálogos se aplican solamente a la página consultada, porque los endpoints no ofrecen esos filtros en el servidor. Los detalles conservan los nombres de campos de la API junto a sus etiquetas para facilitar la comparación manual.

OTA A muestra ficha, ubicación, contactos, descripciones, instalaciones, políticas y cargos. Las unidades y planes se consultan por páginas de 50 registros. Al seleccionar una unidad se muestra su detalle, instalaciones y baños. Al seleccionar un plan se muestran sus condiciones y política de cancelación. El calendario requiere unidad, plan e intervalo explícitos. OTA B muestra el contenido completo del listing, habitaciones, reglas, tarifa base y cargos, además de su calendario con importes en unidades menores y origen del precio.

Cuando se accede desde PMS, la navegación externa usa exclusivamente `externalPropertyId` del canal correspondiente y ofrece el regreso a la propiedad original. La exploración independiente de una OTA carece de una búsqueda inversa de asociaciones PMS en las APIs actuales.

### Fuentes de lectura

Las rutas siguientes son relativas a cada API. La consola las consulta mediante `/api/pms`, `/api/ota-a` y `/api/ota-b`.

| Servicio | Rutas | Información |
|---|---|---|
| PMS | `GET /properties?page=…&limit=…&search=…` | Catálogo paginado y total de resultados. |
| PMS | `GET /experimental-scenarios/pms-v1/status` | Preparación del conjunto importado. |
| PMS | `GET /channels` | Canales y habilitación global. |
| PMS | `GET /publications?page=…&limit=…` | Publicaciones globales, nombres de alojamientos y canales, filtros y totales. |
| PMS | `GET /publication-operations?page=…&limit=…` | Operaciones globales, nombres de alojamientos y canales, filtros y totales. |
| PMS | `GET /properties/{id}` y sus lecturas operativas existentes | Ficha, resumen operativo, recursos, tarifas, reservas, mantenimientos, calendario, cambios y procedencia. |
| PMS | `GET /properties/{id}/publications` | Asociaciones e identificadores externos por propiedad. |
| PMS | `GET /properties/{id}/publications/{channelId}/operations` | Comandos y resultados de la pareja propiedad/canal. |
| OTA A | `GET /properties?page=…&pageSize=25` y `GET /properties/{id}` | Catálogo con total y contenido completo de una propiedad. |
| OTA A | `GET /properties/{id}/units` y `GET /properties/{id}/units/{unitId}` | Unidades paginadas y detalle de la unidad seleccionada. |
| OTA A | `GET /properties/{id}/units/{unitId}/rate-plans` y `GET /properties/{id}/units/{unitId}/rate-plans/{planId}` | Planes paginados y condiciones del plan seleccionado. |
| OTA A | `POST /availability/list` | Lectura de precios, inventario, código de cierre y estado por fecha. |
| OTA B | `GET /listings?page=…&pageSize=25` y `GET /listings/{id}` | Catálogo con total y contenido completo de un anuncio. |
| OTA B | `GET /listings/{id}/calendar?from=…&until=…` | Precio efectivo, origen y disponibilidad por noche. |

### Límites de los contratos actuales

El resumen muestra el total del catálogo PMS, canales registrados y habilitados, preparación del dataset y cantidad de registros en cada simulador. Para la propiedad activa muestra sus publicaciones y los conteos reales de operaciones del canal seleccionado, con acceso al historial. Los totales globales de publicaciones y operaciones se consultan en sus respectivos listados paginados. Estas lecturas consultan directamente los registros de publicación y operación, con sus relaciones de propiedad y canal.

El estado deseado proviene de `published`, el estado observado reportado proviene de `observedState` de cada operación y el estado actual del registro externo proviene de la respuesta del simulador. Cada lectura conserva su fuente y hora de consulta. Las respuestas independientes pueden corresponder a instantes distintos.

### Reconstruir el PMS y la consola

Con PostgreSQL y las OTA levantadas, ejecutá desde la raíz del repositorio.

```powershell
docker compose --profile console build academic-pms lab-console
docker compose --profile console up -d --no-deps academic-pms lab-console
```

La consola usa por defecto `http://127.0.0.1:5173`. Esta ampliación incorpora dos endpoints del Academic PMS y las rutas permitidas por el proxy Nginx de la consola, por lo que requiere reconstruir ambas imágenes.

La implementación se revisó estáticamente. La compilación y la validación funcional con las APIs quedan pendientes de ejecución manual.
