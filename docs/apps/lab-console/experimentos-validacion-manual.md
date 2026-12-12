# Experimentos: validación manual

La ruta es `/experimentos`. La importación se procesa en el navegador: no sube
archivos, no consulta las APIs ni ejecuta el Runner. Usá un navegador que ofrezca
selección de directorios mediante `webkitdirectory`, por ejemplo Edge o Chrome.
La selección permanece mientras estés en la pantalla; salir de ella o recargar
descarta las importaciones. **Actualizar** no relee los archivos: para renovar
la evidencia, importá la carpeta otra vez. Los duplicados de ID en una nueva
importación reemplazan la versión anterior y muestran un aviso.

## Abrir en Vite o Compose

Desde `apps/lab-console`, con las dependencias existentes instaladas:

```powershell
$env:LAB_CONSOLE_OFFLINE = '1'
npm run dev
```

Abrí `http://127.0.0.1:5174/experimentos`. No hace falta configurar
`LAB_CONSOLE_ORIGIN` para este recorrido. Si preferís preview, primero generá
el frontend con `npm run build`, luego `npm run preview` y abrí
`http://127.0.0.1:4173/experimentos`.

En Compose, desde la raíz y en tu proyecto habitual:

```powershell
docker compose --profile console up -d --build lab-console
```

Abrí `http://127.0.0.1:5173/experimentos`, o el puerto definido en
`LAB_CONSOLE_PORT`. Este comando puede iniciar las dependencias existentes de
la consola. Si usás un nombre de proyecto o archivos Compose adicionales,
conservá los mismos argumentos de tu despliegue. No hace falta montar
`results/raw`: la carpeta se elige desde la máquina donde corre el navegador.
No se modificó Compose ni la configuración de Vite/Nginx.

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
   leyó su contenido. Verificá en Network que importar y abrir detalles no
   dispara solicitudes a APIs ni envía archivos.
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
4. Pulsá **Cargar observations.jsonl**, filtrá fase 2 y destino `ota-b`.
   Las líneas 58–61 muestran precio coincidente y disponibilidad diferente.
   La línea 62 ya muestra ambos campos coincidentes. Cambiá a OTA A y
   comprobá que sus campos ya coinciden en la línea 58. Abrí la evidencia
   de cada fila y contrastá los números de línea con el archivo original.
5. Pulsá **Cargar traffic.jsonl**. Con el filtro de regla activo, buscá
   `proxy_response` con status 503 a `21:30:40.0118852Z` y
   `21:30:42.2304688Z`. `requestId` permite seguir el resto de eventos de
   cada solicitud. No se cuentan filas de tráfico como aplicaciones únicas.
6. Distinguí los tiempos mostrados: latencia de calendario en B
   **5,0545561 s** desde la confirmación fuente; convergencia final
   **25,0565388 s** desde el último cambio confirmado; recuperación exportada
   **0,0816764 s** desde `21:31:04.730866Z`, al terminar la ventana de fallo,
   hasta `21:31:04.8125424Z`. La coincidencia de campos fue observada antes,
   a `21:30:44.8105597Z` en B.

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
   al cargarlo, no mostrar observaciones inventadas. Agregá una última línea
   JSON truncada a una copia no vacía: conserva las válidas y avisa el número
   de línea omitido. No renumera las líneas originales.
5. Probá una carpeta con métricas pero sin `run.json`: se informa que falta la
   identidad y no se inventa una corrida a partir del nombre de carpeta.
6. Reimportá las originales para recuperar la evidencia completa.

## Lectura y navegación

Repetí los recorridos en Vite y Compose. Probá entrada directa a
`/experimentos`, teclado, foco del inspector y Escape para cerrarlo, tablas con
desplazamiento horizontal, ancho de 320 px y paginación de 50 filas en JSONL.
Salir a otra pantalla y volver debe pedir reimportación, tal como indica la UI.
La vista no ofrece acciones de escritura sobre el laboratorio ni sobre los
archivos seleccionados.
