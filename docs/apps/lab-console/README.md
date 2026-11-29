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
3. En **Sincronizaciones**, elegí un canal. Abrí el detalle de un comando registrado para inspeccionar su `operationId`, resultado y fechas. El estado deseado viene de la publicación PMS y los resultados provienen del historial del comando.
4. En **Estado en OTA**, consultá una propiedad que tenga IDs externos registrados en el PMS. Elegí unidad y plan de A y aplicá un rango. Si ambos destinos responden, sus observaciones se alinean por día. Los importes de B conservan la unidad menor y el origen de precio devueltos por el simulador.
5. En **Observabilidad**, comprobá las sondas de cada API. El PMS expone respuesta HTTP y las OTA agregan una sonda de conexión a PostgreSQL.

El proxy de la consola admite únicamente las rutas de lectura que usa el frontend. La excepción de método es `POST /availability/list` de OTA A, que es una consulta. Para preparar registros de verificación, usá las APIs directas en una instancia o una muestra de laboratorio preparada para ese fin.
