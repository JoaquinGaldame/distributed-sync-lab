# Experiment Runner

CLI .NET 10 para repetir un escenario con E1, E2 o E3 desde la misma línea base. Requiere Docker Compose 2.24.4 o posterior y acceso local a Docker y a los puertos de loopback publicados por Compose.

## Verificar la compilación

Desde la raíz del repositorio, con el SDK de .NET 10:

```powershell
dotnet build apps/experiment-runner/ExperimentRunner.csproj -c Release
```

El comando restaura las dependencias y compila el Runner.

## Preparar una línea base

1. Prepará un PMS con migraciones, importación e inicialización del escenario. Prepará los esquemas y catálogos de las dos OTA con los alojamientos vacíos. [Preparación del laboratorio](../../docs/setup/configuracion-local-windows.md) · [Alcance experimental](../../docs/design/alcance-experimental.md)
2. Con la línea base sin actividad, exportá cada base mediante `pg_dump -Fc` de PostgreSQL 17. Usá los mismos tres archivos para las tres corridas. Por ejemplo, desde la raíz y con el PostgreSQL de preparación en el puerto 5433:

   ```powershell
   New-Item -ItemType Directory -Force tmp/experiment-seeds
   pg_dump -h 127.0.0.1 -p 5433 -U postgres -Fc -f tmp/experiment-seeds/pms.dump rental_management
   pg_dump -h 127.0.0.1 -p 5433 -U postgres -Fc -f tmp/experiment-seeds/ota-a.dump ota_a_simulator_db
   pg_dump -h 127.0.0.1 -p 5433 -U postgres -Fc -f tmp/experiment-seeds/ota-b.dump ota_b_simulator_db
   ```

3. Copiá [el escenario de ejemplo](../../experiments/scenarios/lifecycle.example.json) en `experiments/scenarios/`. Completá la procedencia del dataset y verificá las rutas, ventana y perfiles contra los catálogos restaurados. Las rutas se resuelven desde la raíz. Si el PMS tiene otra cobertura, ajustá la ventana. La semilla ordena por hash del ID entre los alojamientos elegibles. La selección exige un recurso, una tarifa ARS positiva que cubra toda la ventana, calendario completo, ficha utilizable y ausencia de publicaciones previas y comandos en los canales estudiados.

## Ejecutar

```powershell
dotnet run --project apps/experiment-runner -- run experiments/scenarios/lifecycle.json e1
dotnet run --project apps/experiment-runner -- run experiments/scenarios/lifecycle.json e2
dotnet run --project apps/experiment-runner -- run experiments/scenarios/lifecycle.json e3
```

Ejecutá las corridas secuencialmente con el mismo escenario. Cada una restaura los tres dumps en un proyecto Compose exclusivo, con volúmenes nuevos para PostgreSQL, JSONL y el broker de esa estrategia. El Runner usa puertos locales asignados por Docker. Detiene el proyecto al finalizar y elimina sus volúmenes tras recopilar la evidencia. Los archivos de origen se abren en modo lectura.

El [workload de ejemplo](../../experiments/workloads/lifecycle.json) solicita el alta masiva, cambia la ficha, asigna un precio absoluto a la tarifa elegida, invierte la disponibilidad de una noche, cierra, abre, retira y vuelve a publicar. Usa la API del PMS para contenido y ciclo de vida y SQL transaccional en la copia del PMS para calendario. El nuevo precio rige para toda la fila de tarifa y el experimento observa su ventana configurada. Cada fase toca la misma muestra. Una fase `calendar` confirma el precio y la disponibilidad de una noche en la misma transacción fuente.

- **`pace: "sequential"`** sirve para comprobar el ciclo de vida y observar fallos por operación. `atSeconds` indica el inicio más temprano de una fase. La siguiente fase espera la observación externa completa y la confirmación del comando vigente en el PMS. La duración efectiva puede variar entre estrategias.
- **`pace: "fixed"`** programa el inicio de cada mutación respecto de un reloj monotónico y mantiene la observación hasta `durationSeconds`. Las mutaciones del PMS son seriales y la activación de E2/E3 tiene su propia secuencia después de los commits. El ritmo prescinde de las respuestas de las OTA, los resultados publicados por la estrategia y la confirmación de cada activación. Si un commit o la captura de su estado fuente se extienden, `phases.csv` expone el retraso de la siguiente fase. Una fase superada antes de poder verificarla queda registrada con ese resultado.

E1 arranca el Batch periódico tras confirmar los comandos iniciales. E2 usa la entrada existente que confirma el pedido en RabbitMQ y E3 la entrada existente que registra el despacho a Kafka. El Runner registra los errores de activación sin reemitir pedidos. `setupSeconds` cubre la preparación y `durationSeconds` limita la carga y la observación. `pollSeconds` fija el intervalo de sondeo. Las lecturas lentas pueden reducir la frecuencia efectiva.

## Inyectar fallos

Un proxy HTTP del proyecto Compose recibe las solicitudes de las estrategias hacia las OTA. Se inicia también en la línea base para medir los mismos límites. Cada regla de `faults` tiene un `id`, un `kind` y una ventana `[fromSeconds, untilSeconds)` desde el inicio de la carga. Para HTTP, la primera regla que coincida se aplica según `destination` (`ota-a` o `ota-b`), `method`, `pathPrefix` y `pathSuffix`, cuando estén presentes. El filtro usa la ruta sin query. `maxHits` limita cuántas solicitudes pueden coincidir con la regla. Omitir `strategy` aplica una regla HTTP a las tres estrategias.

| `kind` | Efecto y evidencia |
| --- | --- |
| `unavailable` | Corta la conexión antes de enviar la solicitud al simulador. |
| `latency` | Retrasa el envío `delayMilliseconds`; el cliente puede cancelar durante la espera. |
| `timeout` | Retiene la solicitud sin enviarla. Espera `delayMilliseconds` y devuelve 504 si el cliente sigue conectado. Para agotar el timeout del cliente, usar un retraso mayor que su plazo. |
| `http429` / `http5xx` | Devuelve 429 con `Retry-After: 1`, o 503, antes de enviar al simulador. |
| `unknown` | Ejecuta la solicitud en el simulador, registra su respuesta y corta la conexión antes de entregársela al cliente. Para simular una confirmación de escritura perdida, filtrar un método y una ruta de escritura. |
| `duplicate` | Envía dos copias de la misma solicitud, incluidos el cuerpo y la clave de idempotencia cuando exista. Registra cada envío. |
| `reorder` | Retiene una escritura (`maxHits: 1`) durante `delayMilliseconds`, incluso si el cliente se desconecta. Cuenta como desorden aplicado si una escritura posterior al mismo destino, método y ruta la adelanta. En clientes seriales, usar un retraso que supere su timeout y dejar margen para el siguiente intento. Usar muestra de un alojamiento si la ruta identifica una colección compartida. |
| `broker-pause` | Pausa y reanuda el broker del proyecto aislado. Requiere `strategy: "e2"` para RabbitMQ o `"e3"` para Kafka y registra los tiempos efectivos de Docker. Programar la pausa fuera de la ventana de entrada si se quiere estudiar exclusivamente recuperación posterior a la activación. |

El desorden HTTP conserva las garantías de orden del broker. Una pausa de broker estudia su indisponibilidad dentro de la arquitectura que lo usa. La cantidad de solicitudes alcanzadas por ventanas temporales puede variar según el tráfico de cada estrategia. `faults.csv` distingue coincidencias de aplicaciones efectivas.

Para observar una aplicación parcial en B, usá el [workload de calendario](../../experiments/workloads/calendar-faults.json) y ajustá estos campos en una copia del escenario. La fase de los 60 segundos muta precio y disponibilidad; la regla permite aplicar el precio mientras rechaza las primeras dos escrituras de disponibilidad en B durante la ventana indicada. A conserva su escritura combinada.

```json
{
  "pace": "fixed",
  "workload": "experiments/workloads/calendar-faults.json",
  "faults": [
    {
      "id": "disponibilidad-b",
      "kind": "http5xx",
      "fromSeconds": 55,
      "untilSeconds": 85,
      "destination": "ota-b",
      "method": "PUT",
      "pathSuffix": "/availability",
      "maxHits": 2
    }
  ]
}
```

## Resultados

El Runner captura el estado esperado del PMS y consulta directamente las dos APIs con las reglas de `integrations-core`. Observa identidades, ficha, estado publicado o cerrado, precio, disponibilidad y retiro. En A identifica la jerarquía por los códigos correlacionados del PMS. En B relaciona el UUID del comando de alta con la clave de idempotencia. Comprueba ausencia en los retiros y distingue las generaciones conocidas de una republicación. `completed` requiere dos observaciones externas completas y estables después de las ventanas de fallo, confirmación en el PMS del último comando de ciclo de vida y ausencia de escrituras en curso o intermedias observadas por el proxy. Esta evidencia describe el estado hasta el corte del experimento. Las colas y los offsets pueden conservar trabajo pendiente más allá del corte.

`results/raw/<run-id>/` conserva `run.json`, `phases.csv`, los JSONL de las estrategias, `observations.jsonl` con los resultados por campo y destino, `traffic.jsonl` con la actividad del proxy, los logs de Compose y las configuraciones. `metrics.json`, `metrics.csv`, `operations.csv` y `faults.csv` exportan los indicadores:

| Indicador | Cálculo |
| --- | --- |
| Tiempo de convergencia | Segundos del último cambio confirmado al inicio del tramo final observado estable. |
| Latencia por operación | Segundos de la confirmación fuente a la primera lectura que acredita la operación para ese alojamiento y destino. |
| Tasa y throughput | Alojamientos por fase verificados en ambos destinos sobre unidades confirmadas en ambos destinos, y unidades verificadas por segundo de la ventana medida. La tasa final adicional usa los pares alojamiento-destino que coinciden en el último sondeo de la fase final. |
| Intentos y solicitudes HTTP externas | Llegadas al proxy y envíos del proxy a los simuladores, respectivamente. El contador de envíos incluye copias inyectadas y separa lecturas y escrituras mediante el total y el subtotal de escrituras. Las lecturas del verificador quedan fuera. |
| Intentos y reintentos nativos | Entradas de intento y ordinal mayor a uno en los JSONL de E2 y E3. E2 cuenta por pedido y E3 por evento y consumidor. Los barridos de E1 carecen de un ordinal de reintento equivalente; el indicador queda vacío para E1. Comparar el tráfico HTTP para una medida común. |
| Duplicados externos | Excedentes con identidad correlacionada en el último sondeo. Las filas de catálogo sin correlación se informan por separado. Mientras queden filas sin atribuir o falte un catálogo, el total de duplicados queda vacío. |
| Tiempo de recuperación | Segundos desde la reanudación confirmada del broker o el final posterior entre la ventana HTTP y la última solicitud afectada, hasta la primera lectura estable de recuperación. Se requiere evidencia de un fallo aplicado y de divergencia previa en la misma fase. El resultado temporal por sí solo no establece causalidad. |

Los tiempos de confirmación corresponden a la recepción en el Runner. La latencia y la recuperación tienen la resolución y el coste del sondeo. Los valores sin evidencia suficiente aparecen como `null` en JSON y celdas vacías en CSV.

Un timeout, cancelación o error corta las fases siguientes y conserva el resultado parcial. Una respuesta de escritura o activación perdida puede dejar un resultado desconocido. Los fallos de recolección quedan en `collectionErrors` y preservan el proyecto para inspección. Después de recuperar la evidencia, podés retirar únicamente ese proyecto desde la raíz:

```powershell
$id = 'sync-run-<id indicado por el Runner>'
$run = "./results/raw/$id"
docker compose --project-name $id --env-file "$run/compose.env" -f compose.yaml -f "$run/compose.yaml" --profile console --profile batch --profile worker-orchestration --profile event-driven down --volumes
```
