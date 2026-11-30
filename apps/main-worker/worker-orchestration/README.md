# E2 · Worker Orchestration

RabbitMQ sustituye experimentalmente a Amazon SQS para recibir pedidos posteriores al commit. Solo el Main Worker consume la cola. Lee una instantánea conjunta del PMS, coordina por HTTP síncrono y conserva el progreso, las identidades externas y los resultados en su JSONL. Cada servicio especializado ejecuta y verifica las operaciones contra su simulador mediante los adaptadores de `integrations-core`.

```mermaid
flowchart LR
    I["Instrumento experimental"] -->|Pedido posterior al commit| Q["RabbitMQ · pedidos de E2"]
    I -.->|Publicación de conveniencia| H["Entrada HTTP de publicación"]
    H -->|Publicación confirmada| Q
    Q -->|Entrega y ACK manual| M["Main Worker"]
    Q --> D["DLQ de E2"]
    M <-->|Lectura, comandos y resultados| P["Academic PMS"]
    M <-->|HTTP síncrono| A["OTA A Service"]
    M <-->|HTTP síncrono| B["OTA B Service"]
    A <-->|HTTP| SA["OTA A Simulator"]
    B <-->|HTTP| SB["OTA B Simulator"]
```

## Configuración y ejecución

Iniciá PostgreSQL, Academic PMS y los simuladores con sus esquemas y catálogos. Para el alta inicial, la muestra de alojamientos vive en el PMS y ambas OTA empiezan vacías. Guardá los archivos bajo `tmp/worker-orchestration/`. [Ejemplo de muestra y perfiles](../batch/README.md#configuración)

| Archivo | Configuración |
| --- | --- |
| `main.json` | Sección `Orchestration` con `Sample` (IDs del PMS), `From`, `Until`, `OtaAChannelId` y `OtaBChannelId`. Los tiempos opcionales `PmsTimeoutSeconds` y `ServiceTimeoutSeconds` valen 10 y 180 s. |
| `ota-a.json` | Sección `Destination` con `Scenario`, `OtaAProfile` y el opcional `HttpTimeoutSeconds` (10 s). |
| `ota-b.json` | Sección `Destination` con `Scenario`, `OtaBProfile` y el mismo tiempo de espera opcional. |

```powershell
docker compose --profile worker-orchestration up --build worker-orchestration
```

Compose configura las conexiones internas y publica la entrada HTTP de conveniencia en `127.0.0.1:5180` y RabbitMQ en `127.0.0.1:5672`. Para ajustarlas, usá `E2_PORT`, `E2_PMS_DB`, `E2_PMS_URL`, `E2_OTA_A_URL`, `E2_OTA_B_URL`, `E2_RABBITMQ_URI` y `E2_RABBITMQ_PORT`. Los tres archivos se pueden cambiar con `E2_MAIN_SETTINGS_FILE`, `E2_OTA_A_SETTINGS_FILE` y `E2_OTA_B_SETTINGS_FILE`. El volumen `orchestration-state` conserva el JSONL y `orchestration-rabbitmq-data` conserva las colas.

En local, ejecutá cada proyecto con `dotnet run --project <ruta-absoluta-al-csproj> -- --urls http://127.0.0.1:<puerto>` desde la carpeta que contiene su configuración como `appsettings.json`. Agregá `ConnectionStrings:PmsDb`, `Orchestration:PmsBaseUrl`, `Orchestration:OtaAServiceUrl`, `Orchestration:OtaBServiceUrl`, `Orchestration:JournalPath` y `RabbitMq:Uri` al Main Worker, y `Destination:SimulatorUrl` a cada servicio.

## Pedidos, confirmaciones y recuperación

- Publicá directamente en RabbitMQ mediante el exchange por defecto y la clave de enrutamiento `sync.e2.requests`. El cuerpo JSON contiene `requestId` (UUID) y `propertyIds` (IDs únicos de la muestra). El productor directo debe usar mensajes persistentes, enrutamiento obligatorio y confirmaciones de publicación.
- Como alternativa, `POST /synchronizations` publica con esas garantías y devuelve `202` cuando RabbitMQ confirma la publicación. `{}` usa la muestra completa. Si recibís `503`, reenviá el mismo conjunto con el `requestId` devuelto, porque el resultado de la publicación puede ser desconocido. El Main Worker deduplica por UUID y conjunto de propiedades cuando consume.
- El consumidor guarda el pedido y su presupuesto de intentos antes de procesarlo. Confirma con ACK al resolverlo. Al reintentar o recibir una entrega duplicada, avanza solo sobre los alojamientos pendientes y verifica cada estado externo antes de escribir. Los pedidos inválidos o agotados quedan en `sync.e2.requests.dead`. Por defecto se permiten cinco intentos, incluido el inicial. `E2_MAX_ATTEMPTS` y `E2_RETRY_DELAY_SECONDS` ajustan ese presupuesto y la pausa. Usá un nombre nuevo con `E2_RABBITMQ_QUEUE` al cambiar el presupuesto de una cola ya declarada. `E2_RABBITMQ_CONSUMER_TIMEOUT_MS` ajusta el plazo del ACK para pedidos masivos.
- `POST /synchronizations/recover` publica un pedido nuevo para los alojamientos pendientes del JSONL. Puede recibir un `requestId` nuevo y un subconjunto explícito. Conserva los identificadores y vuelve a leer el estado fuente. La DLQ queda disponible como evidencia. Conservá una instancia de Main Worker y su JSONL por escenario.
- E2 solicita `Publish` cuando falta el vínculo y la intención previa. Para republicar tras un retiro, solicitá un nuevo `Publish` en el PMS y publicá el pedido tras el commit. El JSONL registra los intentos y resultados por `cycle`, alojamiento, destino, dimensión y operación del PMS. La convergencia se comprueba mediante lecturas externas. [Alcance experimental](../../../docs/design/alcance-experimental.md)

```powershell
$e2 = 'http://127.0.0.1:5180'
Invoke-RestMethod "$e2/synchronizations" -Method Post -ContentType 'application/json' -Body '{}'
Invoke-RestMethod "$e2/synchronizations/recover" -Method Post
docker compose exec worker-orchestration-rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged
```
