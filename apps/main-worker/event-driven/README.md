# E3 · Arquitectura orientada a eventos

E3 ejecuta tres procesos .NET 10 y un broker RabbitMQ. El Main Worker acepta activaciones posteriores al commit, lee el PMS mediante `integrations-core` y guarda una instantánea coherente por alojamiento antes de publicar un mensaje por OTA. Cada consumidor aplica y verifica su proyección con el adaptador correspondiente.

```mermaid
flowchart LR
    I["Instrumento experimental"] -->|Activación posterior al commit| M["Main Worker"]
    M -->|Lectura| P["Academic PMS · PostgreSQL"]
    M -->|Publicación confirmada| A["RabbitMQ · cola OTA A"]
    M -->|Publicación confirmada| B["RabbitMQ · cola OTA B"]
    A --> CA["OTA A Service"]
    B --> CB["OTA B Service"]
    A --> DA["DLQ OTA A"]
    B --> DB["DLQ OTA B"]
    CA -->|HTTP| SA["OTA A Simulator"]
    CB -->|HTTP| SB["OTA B Simulator"]
    CA -->|Comandos y resultados| API["Academic PMS · API"]
    CB -->|Comandos y resultados| API
```

## Activación y recuperación

- `POST /synchronizations` acepta `{}` para la muestra completa o `propertyIds` para un subconjunto. `requestId` es opcional y correlaciona el trabajo en los tres JSONL. Repetirlo con el mismo conjunto devuelve el mismo identificador sin crear otra activación. Reutilizarlo con otro conjunto devuelve `409`. El `202` indica que el Main Worker guardó la activación. La convergencia se comprueba en las OTA.
- La primera activación puede solicitar `Publish` mediante la API del PMS y publicar desde OTA vacías. Las activaciones posteriores reconcilian contenido, precio, disponibilidad y la intención vigente de apertura, cierre o retiro. Para republicar tras un retiro, solicitá `Publish` en el PMS y activá E3 después del commit. A escribe precio y disponibilidad juntos. B escribe y verifica cada dimensión de forma independiente.
- Cada mensaje `e3.reconcile.v1` contiene la instantánea del canal, el ID de activación, una secuencia asignada por E3 y el ID del comando del PMS si existe. El Main Worker conserva los despachos sin confirmación y los reanuda al reiniciar. Una activación nueva sustituye el despacho pendiente del mismo alojamiento. Los consumidores descartan mensajes con una secuencia inferior a la ya recibida y comprueban el comando vigente antes de aplicar cambios externos o registrar su resultado.
- Las colas de trabajo y de descarte son durables y de tipo quorum. El productor usa mensajes persistentes, confirmación de publicación y enrutamiento obligatorio. Hay un consumidor activo por cola con prefetch de uno. El consumidor confirma después de guardar el resultado verificado o el descarte por duplicado u obsolescencia. Ante un fallo, reintenta con una pausa configurable. Por defecto hay un intento inicial y hasta cuatro reintentos. RabbitMQ también limita las reentregas ante caídas. Los mensajes inválidos o agotados pasan a la cola `.dead` del destino.
- Para recuperar un mensaje agotado, consultá el JSONL y enviá una nueva activación con otro `requestId` para leer el estado vigente. Cada consumidor conserva los identificadores generados y verifica el estado antes de repetir las escrituras. A recupera sus identidades mediante códigos externos. B usa el identificador de la operación `Publish` como clave de idempotencia al crear.

La secuencia es de E3 y expresa el orden de aceptación y reemplazo. La ficha y el calendario reflejan la lectura confirmada disponible al preparar cada alojamiento. Una escritura HTTP ya enviada puede llegar tarde. Si ocurre, una nueva activación permite reconciliar el estado vigente una vez asentadas las escrituras. La primera campaña empieza después de recibir el disparo posterior al commit del PMS. [Alcance experimental](../../../docs/design/alcance-experimental.md)

## Configuración y ejecución

Iniciá PostgreSQL, el PMS y los simuladores con los esquemas y catálogos del escenario. Para el alta inicial, usá alojamientos del PMS y catálogos de alojamientos vacíos en ambas OTA. Prepará tres archivos bajo `tmp/event-driven/`. Los objetos de perfil tienen la misma estructura que en E1. [Ejemplo de muestra y perfiles](../batch/README.md#configuración)

| Archivo | Configuración |
| --- | --- |
| `main.json` | Sección `Events` con `Sample`, `From`, `Until`, `OtaAChannelId` y `OtaBChannelId`. La ventana usa `[From, Until)`. |
| `ota-a.json` | Sección `Destination` con `Scenario`, `OtaAProfile` y los opcionales `HttpTimeoutSeconds` y `PmsTimeoutSeconds` (10 s por defecto). |
| `ota-b.json` | Sección `Destination` con `Scenario`, `OtaBProfile` y los mismos tiempos de espera opcionales. |

Desde la raíz, iniciá el perfil completo. Compose levanta los dos consumidores, el Main Worker y RabbitMQ de forma independiente de E1 y E2.

```powershell
docker compose --profile event-driven up --build
Invoke-RestMethod 'http://127.0.0.1:5190/synchronizations' -Method Post -ContentType 'application/json' -Body '{}'
docker compose exec event-driven-rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged
```

Compose configura la conexión al PMS, los orígenes HTTP y el AMQP interno. Usá `E3_PMS_DB`, `E3_PMS_URL`, `E3_OTA_A_URL`, `E3_OTA_B_URL`, `E3_PORT` y `E3_RABBITMQ_URI` para ajustarlos. Los archivos de configuración se pueden cambiar con `E3_MAIN_SETTINGS_FILE`, `E3_OTA_A_SETTINGS_FILE` y `E3_OTA_B_SETTINGS_FILE`. El prefijo de colas por defecto es `sync.e3`. Se configura con `E3_QUEUE_PREFIX`, junto con `E3_DELIVERY_LIMIT` y `E3_RETRY_DELAY_SECONDS`. Si cambiás el límite, usá un prefijo nuevo para que RabbitMQ pueda declarar las colas con la nueva configuración.

Para ejecución local, configurá `RabbitMq:Uri` en los tres procesos y mantené el mismo `RabbitMq:QueuePrefix` y `RabbitMq:DeliveryLimit`. Agregá `ConnectionStrings:PmsDb` y `Events:JournalPath` al Main Worker, y `Destination:PmsBaseUrl`, `Destination:SimulatorUrl` y `Destination:JournalPath` a cada consumidor. Ejecutá cada proyecto con `dotnet run --project <ruta-al-csproj>` desde el directorio que contiene su configuración como `appsettings.json`. Solo el Main Worker escucha HTTP.

## Evidencia experimental

Los JSONL conservan `cycle`, alojamiento, destino, fase, dimensión, `operationId` cuando está disponible, secuencia, intento y resultado. Los checkpoints permiten recuperar el despacho o consumo y las correspondencias externas. Con Compose quedan en `/app/state/{main,ota-a,ota-b}.jsonl` de los procesos respectivos. Conservá una instancia y un JSONL por proceso. Para restaurar un escenario, restablecé conjuntamente el PMS, las OTA, los tres JSONL y las colas del escenario.
