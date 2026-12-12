# Experimentos: validación manual

La ruta es `/experimentos`. Al entrar consulta el catálogo de Academic PMS,
que lee archivos históricos de resultados, sin consultar las tablas del PMS.
**Actualizar** renueva el catálogo y los detalles remotos seleccionados.

**Importar carpetas** es independiente de la API: procesa archivos en el
navegador y no los sube al servidor. Usá un navegador con selección de
directorios mediante `webkitdirectory`, por ejemplo Edge o Chrome. Salir de
la pantalla o recargar descarta las importaciones. Para renovar esos archivos,
importá la carpeta otra vez. Una nueva importación del mismo ID reemplaza
únicamente la copia local anterior con aviso; nunca reemplaza la entrada API.

## Abrir en Vite o Compose

Desde `apps/lab-console`, con las dependencias existentes instaladas:

```powershell
$env:LAB_CONSOLE_OFFLINE = '0'
$env:LAB_CONSOLE_ORIGIN = 'http://127.0.0.1:5173'
npm run dev
```

Abrí `http://127.0.0.1:5174/experimentos`. El origen debe ser la consola
Compose del despliegue que querés consultar. Si preferís preview, primero generá
el frontend con `npm run build`, luego `npm run preview` y abrí
`http://127.0.0.1:4173/experimentos`.

En Compose, desde la raíz y en tu proyecto habitual:

```powershell
docker compose --profile console build academic-pms lab-console
docker compose --profile console up -d --no-deps academic-pms lab-console
```

Abrí `http://127.0.0.1:5173/experimentos`, o el puerto definido en
`LAB_CONSOLE_PORT`. Estos comandos reconstruyen y recrean únicamente los dos
servicios modificados; sus dependencias deben estar disponibles. Si usás un nombre de proyecto o archivos Compose adicionales,
conservá los mismos argumentos de tu despliegue. Compose monta `./results/raw`
en `/app/results/raw` con acceso de solo lectura y configura
`ExperimentResults__RootPath` en Academic PMS. La carpeta del host debe existir;
el montaje no crea una carpeta vacía automáticamente.

Para ejecutar Academic PMS directamente, configurá `ExperimentResults__RootPath`
con la ruta absoluta de `results/raw` antes de arrancarlo. Si falta esa variable,
los endpoints de experimentos devuelven 503 sin impedir que el PMS arranque.
Los límites opcionales de configuración bajo `ExperimentResults` son
`MaxJsonBytes` (8 MiB por JSON), `MaxJsonlBytes` (128 MiB por JSONL) y
`MaxScanLines` (10000 líneas nuevas por consulta, incluida la búsqueda de
continuación). El lector no sigue enlaces de carpetas o archivos bajo la raíz.

Para validar exclusivamente las importaciones, definí
`LAB_CONSOLE_OFFLINE=1` y reiniciá Vite. Se informa que el catálogo está sin
conexión; el botón de importación sigue disponible.

## Catálogo automático y contrato de lectura

Las cuatro corridas de la tabla siguiente deben aparecer sin importarlas.
Cada entrada identifica su fuente como **API**. Inspeccioná una y contrastá
su inventario con los archivos del host. El catálogo pagina 50 carpetas por
consulta; los detalles completos se solicitan al inspeccionar o comparar.

Desde la consola se usan estos endpoints GET de solo lectura:

| Ruta relativa a `/api/pms/experiments/runs` | Contenido |
| --- | --- |
| `?page=1&limit=50` | Resúmenes de carpetas, inventarios y advertencias. |
| `/{runKey}` | `run`, `metrics`, `evidence` e `issues`. |
| `/{runKey}/observations?afterLine=0&limit=50` | JSONL con líneas físicas, revisión y siguiente cursor. Admite `phase`, `destination` y `revision`. |
| `/{runKey}/observations?projection=summary` | Resúmenes sin targets; filtros `phase`, `propertyId`, `destination`, `state`. |
| `/{runKey}/observations?projection=timeline&propertyId=…` | Evolución de una propiedad; agrega `changesOnly` y contexto de continuación. |
| `/{runKey}/observations/{line}` | Línea exacta, destinos paginados o sondeo original bajo demanda. |
| `/{runKey}/traffic?afterLine=0&limit=50` | Igual paginación; admite `destination`, `faultsOnly` y `revision`. |
| `/{runKey}/files/{fileName}` | Descarga de uno de los ocho archivos admitidos. |

`runKey` es la carpeta, no una identidad experimental alternativa. Una carpeta
sin `run.json` legible se lista con advertencias, se puede inspeccionar y no
se puede comparar como corrida. El ID experimental sigue siendo `run.json.id`.
Los JSON originales se conservan sin recalcular indicadores. Métricas inválidas
o con ID diferente quedan excluidas, sin perder el inventario.

Los filtros de JSONL se aplican antes de paginar. Cada página contiene hasta
50 registros JSON, no necesariamente 50 filas de destino. No se informa un
total sin recorrer todo el archivo. Las revisiones de tamaño y modificación
detectan cambios entre páginas (409); no certifican una exportación atómica.
**Recargar** reinicia desde la primera página y conserva los filtros.

La respuesta JSONL agrega los campos `continuation`, `scannedLines`,
`validRecords` e `invalidRecords`. Conserva los campos anteriores:
`hasMore` significa que se puede continuar y `nextAfterLine` es un cursor
físico exclusivo. La continuación distingue:

| `continuation` | Significado | Acción de interfaz |
| --- | --- | --- |
| `matches` | Se confirmó otra coincidencia dentro del presupuesto. | Siguiente. |
| `scan-limit` | Se alcanzó MaxScanLines y quedan líneas sin explorar; no se confirmó otra coincidencia. | Continuar exploración, con aviso. |
| `end` | Se llegó al final sin otra coincidencia. | Sin continuación; `hasMore=false`, cursor null. |

El lector busca como máximo una coincidencia adicional, dentro del mismo
presupuesto de escaneo, sin incluirla en `entries`. El cursor queda antes de
esa coincidencia para no perderla en la próxima consulta. Los contadores
describen el tramo examinado, incluida esa comprobación; no son totales del
archivo ni métricas experimentales. Un vistazo físico de una línea permite
detectar EOF, pero no se interpreta fuera del presupuesto. Las líneas previas
al cursor se releen para posicionarse: todavía no hay índices.

Una consulta con `scan-limit` puede no tener resultados: se informa búsqueda
incompleta y no se ofrece como una página con coincidencias confirmadas.
Continuar avanza el cursor sin cambiar la revisión. Los clientes antiguos
pueden seguir usando `hasMore` y `nextAfterLine`; no distinguen esta situación.
La nueva interfaz también admite un backend anterior: muestra una continuación
sin verificar y usa **Continuar exploración**, sin prometer coincidencias.

El tráfico Local conserva el parseo completo y la caché por importación. Calcula
`matches`/`end` sobre las coincidencias reales, verifica la revisión local y
conserva las líneas físicas; no usa MaxScanLines ni presenta contadores de
escaneo. Sus avisos de registros inválidos abarcan todo el archivo importado,
mientras los avisos API corresponden al tramo examinado. El procesamiento
incremental Local pertenece a una etapa posterior. Observaciones usa el contrato
y el presupuesto local acotado documentados en la etapa B.

## Importar las cuatro corridas

Usá **Importar carpetas** para seleccionar cada directorio siguiente dentro de
`results/raw/`, o seleccioná `results/raw` completo (también importará otras
corridas que encuentre):

| Alias | Directorio |
| --- | --- |
| E1 base | `sync-run-4ff5411dd016419c93557fa36ba95470` |
| E2 base | `sync-run-7c530a851fb34d42909213424ad45492` |
| E3 base | `sync-run-3d88ad6777fd45109dbed65f1bc033a0` |
| E2 con fallo | `sync-run-fa8b5fa94fed437991b41eaa24f57316` |

1. Verificá ID, carpeta de procedencia, estrategia, escenario y estado
   `completed`. Las bases tienen 3 propiedades y 8 fases; E2 con fallo, 1 y 2.
   Las cuatro tienen 8/8 archivos contemplados y métricas vinculadas.
2. Inspeccioná cada corrida y desplegá **Archivos y procedencia**. El inventario
   distingue presencia y tamaño de lectura/verificación. Los CSV se conservan
   como descargas, sin reinterpretarlos para calcular métricas.
3. Comprobá que el detalle de observaciones y tráfico indique que todavía no
   leyó su contenido. Importar no envía archivos ni consulta sus detalles a la
   API; el catálogo remoto se consulta por separado al entrar. Al cargar JSONL
   de una entrada local no se realiza una solicitud HTTP. Al cargarlo desde
   una entrada API se solicita únicamente la página y los filtros elegidos.
4. Abrí **run.json** desde el detalle: el inspector identifica el archivo y la
   hora de importación, distinta de los tiempos históricos de la evidencia.
   El entorno de APIs de la barra superior no se atribuye a la corrida.

## Comparar las tres bases

Marcá **Comparar** únicamente en E1, E2 y E3 base.

- Deben coincidir las condiciones completas: muestra efectiva con propiedad,
  recurso y tarifa; canales; ventana `[2026-07-08, 2026-07-15)`; los cinco
  hashes; perfiles; fases; ritmo `sequential`; límite 600 s y sondeo 2 s.
- La versión de código debe aparecer **No registrada**, con correspondencia
  **Sin verificar**. La procedencia del dataset también queda **Sin verificar**
  porque conserva un texto pendiente, aunque coincida entre corridas.
- Verificá estos resultados contra `metrics.json` y `metrics.csv`:

| Indicador | E1 base | E2 base | E3 base |
| --- | ---: | ---: | ---: |
| Ventana medida (s) | 438,0874545 | 214,1081103 | 214,1287527 |
| Convergencia final (s) | 9,363294 | 2,0154199 | 2,0692844 |
| Unidades confirmadas / verificadas | 24 / 24 | 24 / 24 | 24 / 24 |
| Tasas de convergencia | 100 % | 100 % | 100 % |
| Envíos externos | 912 | 498 | 498 |
| Escrituras externas | 117 | 129 | 129 |
| Reintentos nativos | No aplicable | 0 | 0 |
| Duplicados externos | 0 | 0 | 0 |

Desplegá la muestra: el primer ID debe conservarse exactamente como
`1024889841859108610`. Los intentos nativos tienen contexto de unidad distinto
para E2 y E3; no se calcula ranking ni promedio.

## Inspeccionar E2 con fallo por separado

1. Agregala temporalmente a la comparación: deben marcarse diferencias de
   muestra efectiva, escenario/workload, hashes de escenario y workload,
   ritmo, tiempos, fases y regla de fallo. Los hashes de dumps coinciden.
   Debe indicarse que se conserven como escenarios separados.
2. Limpiá la comparación e inspeccioná E2 con fallo. En fases aparecen
   `publish` y `calendar`; en operaciones, cuatro filas verificadas.
3. En fallos, `disponibilidad-b` debe tener 2 coincidencias y 2 aplicaciones.
   Contrastá con `faults.csv`. La regla filtra `PUT` a OTA B, sufijo
   `/availability`, ventana de 55 a 85 s y `maxHits: 2`.
4. Pulsá **Cargar observations.jsonl**, elegí fase 2 y destino `ota-b`, y pulsá
   **Aplicar filtros**. Cada línea aparece una vez; desplegá sus destinos.
   Las líneas 58–61 muestran precio coincidente y disponibilidad diferente.
   La línea 62 ya muestra ambos campos coincidentes. Cambiá a OTA A y
   comprobá que sus campos ya coinciden en la línea 58. Abrí la evidencia
   de cada fila y contrastá los números de línea con el archivo original.
5. Pulsá **Cargar traffic.jsonl** y activá **Solo eventos con regla de fallo**
   (inicialmente desactivado). Con el filtro activo, buscá
   `proxy_response` con status 503 a `21:30:40.0118852Z` y
   `21:30:42.2304688Z`. `requestId` permite seguir el resto de eventos de
   cada solicitud. No se cuentan filas de tráfico como aplicaciones únicas.
6. Distinguí los tiempos mostrados: latencia de calendario en B
   **5,0545561 s** desde la confirmación fuente; convergencia final
   **25,0565388 s** desde el último cambio confirmado; recuperación exportada
   **0,0816764 s** desde `21:31:04.730866Z`, al terminar la ventana de fallo,
   hasta `21:31:04.8125424Z`. La coincidencia de campos fue observada antes,
   a `21:30:44.8105597Z` en B.

## Etapa A: contexto, selección y continuación

Usá estas dos corridas existentes, sin ejecutar nuevamente el Runner:

| Corrida | Propiedades / fases | Sondeos / eventos | Bytes observations / traffic |
| --- | --- | --- | --- |
| `sync-run-7c530a851fb34d42909213424ad45492` | 3 / 8 | 99 / 1992 | 167648 / 395316 |
| `sync-run-fa8b5fa94fed437991b41eaa24f57316` | 1 / 2 | 146 / 306 | 102052 / 60765 |

1. Pulsá **Inspeccionar** en la base. La fila queda marcada y el foco pasa a
   la región de inspección, que permanece montada durante la carga y ante un
   error. El encabezado identifica **E2 — Worker Orchestration (RabbitMQ)**,
   escenario `ciclo-de-publicacion`, ID copiable, API, estado y muestra/fases.
   Las otras estrategias se nombran **E1 — Batch** y **E3 — Event Driven (Kafka)**,
   exclusivamente a partir de `run.json.strategy`.
2. Desplazate hasta observaciones y tráfico: la cabecera permanece visible
   bajo la barra superior. Probá también ancho de 320 px, zoom y el inspector
   abierto. No debe tapar la barra superior; la identidad puede envolver sus
   líneas. Cada sección identifica corrida/procedencia y separa la ruta del
   archivo original, el endpoint paginado y el de descarga.
3. Cargá ambas evidencias de la base. El tráfico comienza sin filtro de
   reglas: debe mostrar eventos. Activá el filtro: debe explicar que no hay
   reglas aplicables y permitir desactivarlo; no debe decir que el archivo es
   inválido. L50 de observaciones aparece una vez como sondeo principal; al
   desplegarla se consultan sus seis pares, tres propiedades por dos destinos.
4. Abrí una evidencia de la base y volvé al listado con la acción del detalle.
   Inspeccioná la corrida con fallo: el inspector anterior debe cerrarse y las
   dos evidencias deben empezar sin cargar, sin filtros ni cursores heredados.
   El encabezado ahora identifica `validacion-e2-disponibilidad-503`, 1 propiedad
   y 2 fases. Usá teclado y comprobá Escape al abrir una nueva evidencia.
5. Cargá observaciones, filtrá fase 2/OTA B y verificá L58–L61 divergentes y
   L62 coincidente. Cargá tráfico y activá el filtro de reglas: seis eventos,
   requests 46 y 61, con 503 únicamente en L182 y L241. Los ingress/finish
   indican HTTP **No aplica**; las respuestas indican su código original.
   El filtro no convierte seis eventos en seis aplicaciones.
6. Con filtros y páginas avanzadas en ambas tablas, agregá otra corrida a
   Comparar, quitala y pulsá **Limpiar comparación**. Deben permanecer la
   corrida, procedencia, filas, filtros, páginas y revisión. En Network no
   deben repetirse los GET del detalle activo ni los JSONL por esos cambios.
   Comparar tampoco desplaza ni vuelve a enfocar la inspección.
7. Pulsá **Actualizar**: renueva los detalles remotos y el catálogo; al recibir
   un detalle nuevo reinicia la evidencia bajo demanda. Si falla el detalle,
   conserva la lectura anterior con su fecha y aviso. No renueva archivos
   locales. Para un JSONL ya cargado en su primera página, bloqueá solo su
   endpoint y pulsá Recargar: conserva esa página con aviso de lectura anterior.
   Cambiar filtros o reiniciar desde una página posterior no muestra registros
   de la consulta anterior como si pertenecieran a la nueva.
8. Importá la misma corrida mediante Local y alterná con API: la identidad
   experimental puede coincidir, pero la procedencia y el inspector se
   reinician. Reemplazá la importación local mientras tiene evidencia abierta:
   no debe conservar JSON de la importación anterior. Local no hace GET JSONL.
9. Volvé al listado y alterná selecciones con solicitudes demoradas usando
   las herramientas del navegador. Una respuesta anterior no debe reemplazar
   la nueva selección. Bloquear un detalle debe dejar una región identificada,
   con el error, reintento y regreso al listado; sin scroll nuevo al comparar,
   modificar filtros o actualizar.

Consultas de continuación sobre la corrida con fallo, después de reconstruir
los servicios modificados. Ejecutalas directamente contra PMS; para comprobar
el gateway reemplazá el prefijo por `http://127.0.0.1:5173/api/pms`:

```powershell
$run = 'sync-run-fa8b5fa94fed437991b41eaa24f57316'
$base = "http://127.0.0.1:5080/experiments/runs/$run"
Invoke-RestMethod "$base/traffic?faultsOnly=true&limit=3&afterLine=183"
Invoke-RestMethod "$base/traffic?faultsOnly=true&limit=6"
Invoke-RestMethod "$base/traffic?faultsOnly=true&destination=ota-a&limit=50"
```

Las dos primeras deben devolver respectivamente L240–L242 y los seis eventos,
ambas con `continuation=end`, `hasMore=false` y cursor null con el presupuesto
por defecto. La tercera devuelve cero coincidencias, sin errores de lectura.
También comprobá `limit=3` desde cero: confirma la siguiente coincidencia sin
perder L240 cuando se sigue `nextAfterLine`.

Para probar MaxScanLines usá una instancia de validación configurada con
`ExperimentResults__MaxScanLines=3`, sin alterar los originales. Desde
`afterLine=183`, el filtro de reglas debe producir `scan-limit`, cursor
creciente y **Continuar exploración** hasta encontrar los eventos. Acumulá
las entradas siguiendo cada cursor y revisión: deben aparecer los seis
eventos exactamente una vez, aunque existan consultas vacías intermedias.
No debe ofrecerse **Siguiente** como coincidencia confirmada al alcanzar el
límite. Si la siguiente coincidencia cae justo fuera del presupuesto, debe
recuperarse al continuar. Para revisión incorrecta:

```powershell
Invoke-RestMethod "$base/traffic?afterLine=183&revision=incorrecta"
```

Debe devolver HTTP 409; la interfaz ofrece recargar desde el inicio. Cambiá
filtros desde páginas posteriores y verificá que cursor, historial y revisión
se reinicien. Repetí la navegación Local: la última página no ofrece una
continuación vacía por líneas físicas sin coincidencias.

En copias temporales, verificá además un evento de respuesta sin `status`:
debe indicar **Falta evidencia del status**. `transport_error` y `cancelled`
deben distinguirse de una respuesta HTTP de error. `faultId=null` significa
**Sin regla asociada**; un campo ausente o mal formado indica información
insuficiente. Los 404/409 upstream de la base siguen siendo códigos originales,
sin atribuirles inyección. Para cero aplicaciones, usá una copia con reglas
aplicables y `metrics.json.faults[].applied=0` para todas ellas: el mensaje se
basa en esas métricas, nunca solamente en una página vacía.

## Etapa B: Observaciones experimentales

### Vistas y trazabilidad

La carga de `observations.jsonl` continúa siendo explícita. **Evolución por
sondeo** es la vista inicial: una fila principal por línea física, con hora
del sondeo, fase descriptiva y conteos derivados. **Ver destinos** consulta
un solo sondeo y pagina sus targets de 50 en 50. Solo hay un sondeo desplegado
en el listado. Una consulta puntual de **Ir a línea** puede mantenerse abierta
además: cada detalle tiene su propio límite de 50 targets.

**Evolución por alojamiento** usa el ID PMS de la muestra efectiva. El buscador
sugiere hasta 20 coincidencias parciales; **Aplicar filtros** exige el ID
completo y compara texto exacto. No convierte los IDs a Number ni consulta
el PMS actual. Al cambiar a esta vista se selecciona el primer ID de la muestra
si no había una selección; Limpiar filtros deja la selección vacía para elegir
otra propiedad. **Ver evolución** desde un target conserva fase/destino,
selecciona su ID y restablece estado=Todos y cambios=false para no ocultar
una posterior coincidencia.

La hora de consulta de página/detalle se presenta aparte de `atUtc` del sondeo
y de `atUtc` del destino. Los timestamps completos y las fracciones originales
se conservan. La evolución sigue el orden físico histórico del archivo; las
comparaciones verifican el orden temporal de las lecturas individuales. Un
retroceso de hora o timestamp no interpretable se marca como incierto, sin
deducir una transición. Los cambios de fase establecen una referencia nueva.

**Ver target original** abre en el inspector el target, la línea, su índice
cuando está disponible y los campos originales del sondeo sin el arreglo
masivo de targets. El título identifica propiedad y destino. **Ver sondeo
original** obtiene la línea completa bajo demanda; no sustituye los resúmenes
por datos de otro origen. La descarga del archivo íntegro continúa disponible
en el inventario de la corrida.

### Definiciones verificables

Los indicadores de ayuda no modifican `metrics.json` ni los cálculos del Runner.
La implementación de referencia es `Convergence.cs`, modelos
`TargetObservation`/`Observation`, y el ciclo de sondeo de `Execution.cs`.

| Indicador | Definición |
| --- | --- |
| Propiedades | IDs PMS distintos y presentes entre los targets del sondeo. No es el tamaño de muestra de run.json. |
| Pares | Cantidad de entradas en targets; un registro por propiedad/destino en una exportación normal. |
| Problemas de lectura | Targets con `issue` presente y no null. Tienen prioridad sobre matchesAll y no se cuentan como divergencia de datos. |
| Coincidentes | Sin issue no nulo y `matchesAll=true` registrado. |
| Divergentes | Sin issue no nulo y `matchesAll=false` registrado. |
| Sin determinar | Sin issue no nulo y matchesAll ausente, null o no booleano. |
| Sondeo completo | Conteos de todos los targets originales de esa línea. |
| Subconjunto filtrado | Conteos de targets que cumplen conjuntamente propiedad, destino y estado. |

El filtro de fase selecciona sondeos; los otros filtros se evalúan sobre el
mismo target, nunca mediante coincidencias independientes entre targets.
`matchesAll` global permanece como valor registrado y puede ser false aunque
todos los targets visibles coincidan: el sondeo completo también depende de
`unmatchedA`/`unmatchedB`, no solo del destino filtrado.

En campos comparados, true significa Coincide y false Difiere. null con
`issue` no nulo significa Sin lectura; null sin ese problema significa No
evaluado, por ejemplo durante retiro. Un campo ausente muestra Falta evidencia,
y un valor mal formado se indica sin transformarlo en false. Duplicados=0 se
conserva como cero; null es Sin determinar y ausencia es Falta evidencia.
`pmsLifecycleConfirmed=null` significa Sin evaluar en este sondeo. La estabilidad
de escrituras se presenta aparte de la coincidencia. Ninguna de esas señales
por sí sola acredita el inicio del tramo final estable.

Las transiciones comparan `lifecycle`, `content`, `price`, `availability`,
`duplicates`, `issue` y `matchesAll` del mismo ID/destino/fase. **Solo cambios
de estado** incluye también la referencia inicial, el inicio de fase y los
casos inciertos para conservar contexto; omite únicamente `unchanged`.
Primero se actualizan los antecedentes y después se filtra por estado/fase:
filtrar divergencias no convierte registros separados en observaciones
consecutivas. Para observar la recuperación hay que consultar estado=Todos.

Un registro inválido, una línea vacía o la falta de un target rompe el
antecedente de lectura. La siguiente observación indica inicio o hueco, sin
afirmar una degradación. Pares repetidos del mismo ID/destino son ambiguos:
no se comparan ni multiplican las filas de evolución, se informa su línea y
se permite auditar mediante Ir a línea. El resto de pares se conserva.

### Contrato nuevo y límites

El endpoint sin `projection` conserva el contrato crudo anterior. La consola
nueva usa `projection=summary` o `timeline` y requiere reconstruir PMS y consola.
Las respuestas mantienen `entries`, `issues`, revisión, cursores, contadores
de lectura y `continuation` de la etapa A. Cada `entries[].data` contiene los
campos globales originales más `summary` y `visible`, ambos derivados. Summary
omite `targets`; timeline agrega hasta dos targets por sondeo (un alojamiento,
OTA A/OTA B), `changes` y `ambiguousPairs`.

Parámetros adicionales:

- `propertyId`: ID textual exacto.
- `state`: `all`, `matching`, `different` o `reading-error`.
- `changesOnly`: significativo en timeline.
- `context`: contexto opaco devuelto como `nextContext` en la página anterior.

Timeline exige propertyId y, para afterLine>0, exige el contexto correspondiente.
En la API es un token firmado, ligado a carpeta, revisión, propiedad y cursor;
mantiene los antecedentes de como máximo dos destinos, sin índices persistentes.
El token transporta referencias, estado y huellas de los siete campos comparados,
sin incluir targets completos; su tamaño no crece con la muestra ni el historial.
No se actualiza con la coincidencia adelantada que se reservará a la página
siguiente. Sirve también cuando MaxScanLines produce páginas exploratorias
vacías. Reiniciar el proceso invalida sus firmas: devuelve 409
`experiment_observation_context_changed` y se recarga desde el inicio.
No está preparado para réplicas sin afinidad; queda para la etapa D.

Los filtros operan antes del límite de resultados y se conserva la revisión
al avanzar y retroceder. La API mantiene MaxJsonlBytes y MaxScanLines. Local
mantiene el parseo completo y la caché por importación, con un límite de
128 MiB para Observaciones y hasta 10000 líneas nuevas exploradas por consulta.
Sus tokens son internos a esa importación. Puede tener el archivo completo
en memoria aunque renderice únicamente resúmenes/destinos acotados.

`GET /observations/{line}` devuelve `kind=valid|invalid|empty|missing`, revisión,
`data`, `totalTargets`, `targetAfter`, `hasMoreTargets` y `excluded`. Admite los
filtros anteriores, `revision`, `targetAfter`, `targetLimit` (máximo 100; UI 50)
y `raw=true`. El modo normal devuelve solo los targets de esa página y sus
índices originales; raw devuelve el sondeo original completo. Una línea
inválida o vacía puede devolver `rawText`. Una línea excluida permite
**Consultar esta línea sin filtros**, sin cambiar los filtros del listado.

La búsqueda de línea, los detalles y las páginas reabren el archivo y releen
el prefijo para posicionarse. No hay índices ni acceso aleatorio por offsets.
El tamaño del archivo limita ese trabajo; cancelación y timeout siguen
aplicándose. Cada sondeo se parsea completo en servidor para resumirlo.
Abrir explícitamente el JSON original puede producir una respuesta y un
inspector grandes; la lista y los detalles normales evitan esa transferencia.
Workers, índices, streaming Local y mayores optimizaciones son trabajo de D.

### Validación con las dos corridas reales

1. Inspeccioná E2 base y cargá Observaciones. Debe iniciar en Evolución por
   sondeo y mostrar L1–L50, una fila principal por línea. La revisión y hora de
   consulta deben estar separadas de la hora histórica. Avanzar completa 99
   sondeos; sus conteos suman 594 targets.
2. En **Ir a línea**, consultá 50 desde cualquier página. Debe indicar
   `4 · Actualización de disponibilidad` con nombre técnico `availability`
   accesible en la fase, tres propiedades, seis pares y coincidencia global.
   Desplegá: seis destinos, IDs exactos `1024889841859108610`,
   `1028357574119555600`, `1114603945061315090` y sus horas/IDs externos.
   Abrí el sondeo y un target en el inspector y contrastá con el JSONL.
3. Buscá parte del segundo ID, aplicá el ID completo y elegí Evolución por
   alojamiento. Comprobá ambos destinos y después solo OTA A. Ninguna consulta
   debe usar el estado actual de `/properties`. Limpiar filtros debe volver
   al inicio y requerir elegir un alojamiento en la vista por alojamiento.
4. Inspeccioná E2 con fallo. La evidencia anterior debe cerrarse y el archivo
   debe comenzar sin cargar. Cargalo: 146 sondeos y 292 targets en total.
   Elegí `2 · Actualización de calendario`, OTA B y Solo discrepancias; pulsá
   Aplicar filtros. Deben aparecer L58–L61, aunque estaban fuera de la primera
   página sin filtros. No debe confundirse calendar con availability.
5. Consultá L58 y L62 mediante Ir a línea con esos filtros. L58 debe mostrar
   precio coincidente y disponibilidad diferente en OTA B; L62 debe informar
   exclusión por filtros y permitir abrirla sin filtros. Ese acceso puntual
   conserva el filtro de discrepancias del listado.
6. Desde un target de OTA B en L58 pulsá Ver evolución. Debe seleccionar
   `1024889841859108610`, conservar fase/destino y habilitar Todos los estados.
   L58–L61 divergen y L62 coincide. Activá Solo cambios y aplicá: L58 aparece
   como referencia de fase y L62 como divergencia a coincidencia, antecedente
   L61, con disponibilidad/resultado entre los cambios. No presentar una
   causalidad automática ni confundirlo con la recuperación oficial exportada.
7. Probá state=Todos, límite 1 mediante API y repetí las páginas de evolución.
   L62 debe conservar el antecedente de L61 aunque ambas estén en páginas
   diferentes. Seguí siempre nextAfterLine, fileRevision y nextContext.
   Usá MaxScanLines=3 en una instancia de validación para comprobar continuidad
   también entre respuestas `scan-limit`, sin duplicar ni perder registros.
8. Compará API y Local para las mismas consultas y líneas; los tokens internos
   y algunos cursores pueden ser diferentes, pero los targets, estados,
   transiciones y números de línea deben corresponder al mismo original.
9. En copias temporales fuera de results/raw, probá línea inexistente, vacía,
   JSON truncado, campo ausente y valores null durante retiro. Insertá un
   registro inválido entre dos lecturas: no debe inventarse una transición a
   través del hueco. Probá timestamps no interpretables o regresivos y un par
   repetido: se comunica incertidumbre y se conserva acceso al original.
10. Comprobá con una copia de muchos targets que el listado recibe resúmenes
    sin el arreglo de destinos, y que solo se consultan 50 targets al abrir
    un detalle. El botón Más destinos debe conservar índices originales.
    No requiere ejecutar campañas ni modificar originales.
11. Repetí comparación/inspección, reemplazo de importación, errores, regreso
    al listado, teclado, inspector y ancho de 320 px de la etapa A. Tráfico
    conserva su tabla por eventos, filtro y continuación anteriores.

Ejemplos de GET, después de reconstruir ambos servicios:

```powershell
$run = 'sync-run-fa8b5fa94fed437991b41eaa24f57316'
$base = "http://127.0.0.1:5080/experiments/runs/$run/observations"
Invoke-RestMethod "$base`?projection=summary&phase=2&destination=ota-b&propertyId=1024889841859108610&state=different"
Invoke-RestMethod "$base/58?targetLimit=50"
$page = Invoke-RestMethod "$base`?projection=timeline&propertyId=1024889841859108610&phase=2&destination=ota-b&changesOnly=true&limit=1"
$context = [uri]::EscapeDataString($page.nextContext)
$revision = [uri]::EscapeDataString($page.fileRevision)
Invoke-RestMethod "$base`?projection=timeline&propertyId=1024889841859108610&phase=2&destination=ota-b&changesOnly=true&limit=1&afterLine=$($page.nextAfterLine)&revision=$revision&context=$context"
```

El gateway equivalente usa `http://127.0.0.1:5173/api/pms` como prefijo. No se
ejecutaron estos comandos, builds ni tests durante esta implementación.

## Evidencia incompleta e inconsistente

Trabajá sobre **copias temporales fuera de results/raw**; conservá los originales.
Estos pasos son preparación manual para la validación, no alteraciones del Runner.

1. Creá una carpeta temporal y copiá únicamente `run.json` de E2 con fallo.
   Importala: reemplaza la importación anterior del mismo ID con aviso. Debe
   seguir apareciendo `completed` como estado registrado, con 1/8 archivos,
   aviso de métricas faltantes, fases disponibles y métricas **Faltante**.
   Los botones de JSONL quedan deshabilitados; no se convierten faltantes en 0.
2. Reimportá la carpeta original: vuelve a 8/8 y recupera sus métricas.
3. En otra copia, conservá `run.json` de E2 con fallo y agregá `metrics.json`
   de E1 base. Debe advertir ID diferente y excluir todas esas métricas y sus
   operaciones/fallos. El ID de la corrida sigue siendo el de `run.json`.
4. En una copia completa, vaciá `observations.jsonl`: debe figurar 0 bytes y,
   mostrar **El archivo existe, pero no contiene registros**. Agregá una última línea
   JSON truncada a una copia no vacía: conserva las válidas y avisa el número
   de línea omitido. No renumera las líneas originales.
5. Probá una carpeta con métricas pero sin `run.json`: se informa que falta la
   identidad y no se inventa una corrida a partir del nombre de carpeta.
6. Reimportá las originales para recuperar la evidencia completa. Las copias
   API y locales del mismo ID deben permanecer separadas, con su procedencia
   y su fecha de lectura visibles en la comparación.

## No disponibilidad, reintentos y recuperación

Hacé estas comprobaciones en un entorno de validación; no alteres las cuatro
corridas originales. Para carpetas incompletas en la API, usá copias temporales
bajo una raíz de resultados de validación.

1. **API detenida:** la pantalla debe informar el error del catálogo y la hora
   del intento. Importá una corrida y verificá que pueda inspeccionarse y
   compararse con otras importaciones mientras el catálogo no responde.
2. **Raíz no configurada o inaccesible:** configurá una instancia de validación
   sin raíz o con una ruta inválida. Debe devolver un `ProblemDetails` 503 con
   `experiment_results_not_configured` o `experiment_results_unavailable`;
   la UI informa esa causa y ofrece **Reintentar**. No muestra catálogo vacío.
3. **Raíz vacía y legible:** debe responder 200 con una lista vacía y mostrar
   que no hay corridas en esa página, sin un aviso de error.
4. **Actualización fallida:** después de una carga exitosa, interrumpí la API
   y pulsá **Actualizar**. Conserva el catálogo y los detalles previamente
   leídos con fechas y advertencias de lectura anterior. La comparación no
   debe presentar esas lecturas como una actualización exitosa.
5. **Recuperación:** restablecé la API y pulsá **Reintentar**. Renueva datos y
   elimina el error correspondiente sin borrar las importaciones.
6. **Timeout y respuesta inválida:** mediante las herramientas de red del
   navegador, simulá una respuesta demorada o un cuerpo inválido del catálogo.
   Debe distinguir espera agotada y respuesta no interpretable; nunca dejar
   la pantalla cargando indefinidamente ni convertir la falla en cero corridas.
7. **Falla de detalle o JSONL:** bloqueá únicamente ese endpoint. El error
   debe quedar en la operación afectada, sin borrar catálogo ni datos locales.
   Un archivo retirado devuelve `experiment_evidence_not_found`; un cambio de
   revisión devuelve `experiment_evidence_changed` y permite recargar.
8. **Selecciones rápidas:** cambiá corrida, página y filtros con solicitudes
   pendientes. Las respuestas canceladas no deben reemplazar la selección
   actual ni generar avisos de error de navegación.
9. **Descargas:** verificá un archivo válido y una descarga fallida. El error
   informa el intento y permite reintentar ese mismo archivo.

El módulo no abre un `PmsDbContext`: una falla de lectura de resultados no se
traduce en cambios de estado experimental ni afecta las importaciones locales.

## Lectura y navegación

Repetí los recorridos en Vite y Compose. Probá entrada directa a
`/experimentos`, teclado, foco del inspector y Escape para cerrarlo, tablas con
desplazamiento horizontal, ancho de 320 px y paginación de 50 registros JSONL
(cada sondeo puede expandirse en varias filas).
Salir a otra pantalla y volver debe pedir reimportación, tal como indica la UI.
La vista no ofrece acciones de escritura sobre el laboratorio ni sobre los
archivos seleccionados.
