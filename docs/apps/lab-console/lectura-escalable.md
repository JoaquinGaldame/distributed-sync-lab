# Lectura incremental de evidencias experimentales

Lab Console consulta resúmenes y colecciones paginadas. Los originales de
`results/raw` siguen siendo la fuente de identidad, métricas y evidencia.
No se ejecuta Experiment Runner ni se consulta el estado operativo del PMS
para reconstruir resultados históricos.

## Servicios y despliegue

Se deben reconstruir **Academic PMS y Lab Console** desde la raíz del repositorio:

```powershell
docker compose --profile console build academic-pms lab-console
docker compose --profile console run --rm --no-deps experiment-cache-init
docker compose --profile console up -d --no-deps academic-pms lab-console
```

Estos comandos presuponen que las dependencias habituales ya están levantadas.
El servicio `experiment-cache-init` prepara los permisos del volumen para el
usuario no administrador de Academic PMS, incluso si el volumen ya existía.
Debe ejecutarse explícitamente al desplegar con `--no-deps`; un arranque normal
de Academic PMS espera que esta inicialización termine satisfactoriamente.
No recrean PostgreSQL, simuladores ni estrategias. No requieren migraciones de
la base PMS. Si el despliegue usa argumentos adicionales de Compose, conservarlos.

Compose mantiene el bind de `results/raw` como solo lectura y agrega el volumen
`experiment-cache`, montado en `/app/experiment-cache`. SQLite almacena únicamente
proyecciones e índices derivados, nunca cambios sobre los originales. Los índices
se construyen bajo demanda y pueden reconstruirse. No hace falta importar de nuevo
las campañas a una base de datos operacional.

La primera consulta puede mostrar «Preparando evidencia». La API construye un
índice por vez en segundo plano y la consola consulta su disponibilidad mediante
peticiones cortas cancelables. No es necesario ejecutar comandos de precarga.

## Contratos

Rutas relativas a `/api/pms/experiments/runs`:

| GET | Contenido |
| --- | --- |
| `?page=1&limit=50` | Catálogo, inventario, incidencias y estado `processing`. |
| `/{runKey}/summary` | Metadatos, métricas agregadas, contadores, revisión y estado de preparación. |
| `/{runKey}/sample` | Tuplas de la muestra, ordenadas de forma determinista. |
| `/{runKey}/phases` | Pasos e hitos; contadores de estados esperados y confirmaciones fuente. |
| `/{runKey}/phases/{phase}/mutations` | Mutaciones originales individuales. |
| `/{runKey}/phases/{phase}/expected` | Estados esperados originales individuales. |
| `/{runKey}/operations` | Resultados individuales originales de `metrics.json`. |
| `/{runKey}/faults` | Resultados de fallos exportados por el Runner. |
| `/{runKey}/journalOutcomes` | Resúmenes de resultados de journal exportados. |
| `/{runKey}/observations?projection=summary` | Resúmenes paginados de sondeos. |
| `/{runKey}/observations?projection=timeline&propertyId=...` | Evolución de un alojamiento. |
| `/{runKey}/observations/{line}` | Sondeo exacto, destinos paginados u original bajo demanda. |
| `/{runKey}/traffic?projection=requests` | Solicitudes HTTP agrupadas e indexadas. |
| `/{runKey}/traffic?projection=events` | Eventos individuales con contexto de solicitud. |
| `/{runKey}/traffic/requests?requestId=...` | Resumen y eventos de la solicitud. |
| `/{runKey}/traffic/lines/{line}` | Localización exacta por línea física. |
| `/{runKey}/files/{fileName}` | Descarga original mediante streaming. |

Las colecciones nuevas aceptan `limit` (50 predeterminado, 100 máximo), `cursor`
y `revision`. Según la colección se aplican `propertyId`, `destination`, `phase`,
`outcome` o `search`. La búsqueda de muestra por `propertyId` es exacta;
`search` busca una parte del ID. Los estados esperados se filtran usando
`source.content.propertyId` y `source.publication.channelCode`.

```json
{
  "items": [{ "index": 0, "data": {} }],
  "revision": "...",
  "nextCursor": null,
  "hasMore": false,
  "total": 1,
  "issues": []
}
```

`index` conserva el ordinal del elemento en el archivo original. El cursor
pertenece a una corrida, colección, filtros y revisión. Cambiar la consulta
requiere reiniciarlo. `total: null` significa que no se calculó un total; no es cero.

El resumen informa `pending`, `building`, `ready` o `failed`. Una colección cuyo
índice todavía se construye responde 409 con `experiment_index_building`;
la consola reintenta hasta disponibilidad o cancelación. Un cambio del original
invalida el cursor y requiere recargar la corrida.

El endpoint heredado `/{runKey}` conserva la respuesta completa y el límite de
8 MiB por JSON. Las consultas JSONL sin proyección conservan el contrato básico
y su límite histórico de 128 MiB. Lab Console usa los contratos proyectados para
la inspección habitual. Los CSV continúan disponibles como descargas originales;
no reemplazan silenciosamente un JSON inválido o con identidad discrepante.

## Límites y almacenamiento

Opciones de Academic PMS, bajo `ExperimentResults`:

| Opción | Predeterminado | Aplicación |
| --- | --- | --- |
| `RootPath` | Sin configurar | Raíz de originales; Compose configura `/app/results/raw`. |
| `CachePath` | `.cache/experiments` | Directorio derivado, fuera de `results/raw`. |
| `MaxCacheBytes` | 2 GiB | Cuota de índices publicados; se liberan los menos usados. |
| `MaxRecordBytes` | 4 MiB | Registro JSON individual o grupo HTTP materializado. |
| `MaxTokenBytes` | 1 MiB | Token en lectura incremental de documentos JSON. |
| `MaxResponseBytes` | 1 MiB | Presupuesto de respuestas de las consultas proyectadas. |
| `MaxDepth` | 64 | Profundidad JSON. |
| `MaxPendingBuilds` | 100 | Cola de construcciones; un consumidor. |
| `MaxJsonBytes` | 8 MiB | Objetos completos del endpoint heredado. |
| `MaxJsonlBytes` | 128 MiB | Lectura JSONL básica heredada. |
| `MaxScanLines` | 10.000 | Presupuesto de exploración de observaciones por consulta. |

El tamaño total de un archivo no impone el antiguo rechazo de 32 MiB o 50.000
líneas en las consultas proyectadas de tráfico. Siguen existiendo presupuestos
por registro, respuesta y almacenamiento. Una evidencia que los excede informa
un error explícito y conserva la descarga del original.

Una construcción escribe primero una base temporal y publica el índice al
terminar. Comprueba que la revisión de los originales no cambió durante la lectura.
Los errores de construcción no publican resultados parciales. La revisión usa
tamaño y fecha de modificación; no certifica una exportación atómica del Runner.

El visor JSON mantiene sus propios límites de representación: 20.000 valores,
500.000 caracteres y 64 niveles. «Ver resumen» no representa el archivo completo;
las colecciones permiten inspeccionar sus elementos y la descarga conserva el original.

## Importación local

La selección de carpetas se procesa en un Web Worker. El worker lee bloques de
256 KiB, valida el JSON y almacena índices temporales en IndexedDB. La interfaz
recibe resúmenes y páginas, sin subir los archivos al servidor. Observaciones y
tráfico se preparan al abrir esas secciones.

La cuota estimada por importación es de 512 MiB de índices. También se aplica la
cuota del navegador: si no hay espacio, se informa el problema. Los workers se
cancelan y sus bases se liberan al reemplazar una importación o salir de la pantalla.
El cierre abrupto del proceso del navegador puede impedir esa limpieza; los datos
derivados restantes pueden liberarse desde el almacenamiento del sitio.

Las muestras se comparan por sus tuplas completas, ordenadas de manera determinista,
leyendo páginas. Los pasos se comparan en orden de fase. Mientras termina esta lectura
la consola muestra «Verificando»; una lectura incompleta queda «Sin verificar».
Las métricas agregadas se muestran tal como fueron exportadas. La convergencia final
y los resultados `verified`/`superseded` de operaciones intermedias permanecen separados.

## Identidad y errores

`metrics_id_mismatch` requiere dos IDs leídos que realmente difieran.
`metrics_identity_unverified` indica que falta una identidad validada con la que
vincular las métricas. Un JSON truncado produce `invalid_json`; no se acepta su
identidad solo por haber encontrado `id` antes del punto de truncamiento.

El procesamiento de índices no modifica Experiment Runner, E1, E2 ni E3.
La validación funcional y el build de la versión final quedan a cargo del operador.
