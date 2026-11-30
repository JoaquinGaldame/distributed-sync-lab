# Experiment Runner

CLI .NET 10 para repetir un escenario con E1, E2 o E3 desde la misma línea base. Requiere Docker Compose 2.24.4 o posterior y acceso local a Docker y a los puertos de loopback publicados por Compose.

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

El [workload de ejemplo](../../experiments/workloads/lifecycle.json) solicita el alta masiva, cambia la ficha, asigna un precio absoluto a la tarifa elegida, invierte la disponibilidad de una noche, cierra, abre, retira y vuelve a publicar. Usa la API del PMS para contenido y ciclo de vida, y SQL transaccional en la copia del PMS para calendario. El nuevo precio rige para toda la fila de tarifa y el experimento observa su ventana configurada. Cada fase toca la misma muestra. `atSeconds` es el tiempo mínimo desde el inicio del workload. Una fase espera la evidencia de la anterior antes de comenzar, por lo que la hora efectiva puede variar entre estrategias.

E1 arranca el Batch periódico tras confirmar los comandos iniciales y descubre el resto en sus barridos. E2 usa el puente HTTP existente que confirma el pedido en RabbitMQ. E3 usa la entrada existente que registra el despacho a Kafka. El presupuesto de preparación (`setupSeconds`) cubre restauración y arranque previo. El presupuesto experimental (`durationSeconds`) cubre las mutaciones, activaciones y espera de evidencia. La consulta de los registros sigue `pollSeconds`. En E1, tras un cambio posterior al inicial, se descarta el primer ciclo observado después del commit porque sus lecturas pudieron empezar antes. Para un retiro, se correlaciona el resultado del comando específico.

## Resultados

`results/raw/<run-id>/` contiene `run.json` con muestra, hashes, commits fuente, recibos, fases y estado de la corrida, `phases.csv` con tiempos y cantidades por fase, los JSONL originales, los logs de Compose y las configuraciones generadas. Los tiempos del Runner indican cuándo recibió confirmación del PMS o vio evidencia. La resolución de la observación depende del intervalo de consulta. `completed` significa que se observó en los JSONL la verificación de la estrategia en ambos destinos y se confirmaron los comandos aplicables en el PMS. La verificación externa independiente queda para la etapa de convergencia.

Un timeout, cancelación o error corta las fases siguientes y conserva el resultado parcial. Una respuesta de escritura o activación perdida puede dejar un resultado desconocido. Los fallos de recolección quedan en `collectionErrors` y preservan el proyecto para inspección. Después de recuperar la evidencia, podés retirar únicamente ese proyecto desde la raíz:

```powershell
$id = 'sync-run-<id indicado por el Runner>'
$run = "./results/raw/$id"
docker compose --project-name $id --env-file "$run/compose.env" -f compose.yaml -f "$run/compose.yaml" --profile console --profile batch --profile worker-orchestration --profile event-driven down --volumes
```
