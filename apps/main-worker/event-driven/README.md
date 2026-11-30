# E3 · Event Driven

El Main Worker acepta activaciones posteriores al commit, lee una instantánea coherente del PMS mediante `integrations-core` y produce un evento por alojamiento en Apache Kafka. El evento contiene las dos proyecciones fuente. OTA A Service y OTA B Service consumen el mismo registro desde grupos distintos, eligen su proyección y mantienen su propio estado. Cada servicio ejecuta y verifica las operaciones mediante HTTP con su simulador.

```mermaid
flowchart LR
    I["Instrumento experimental"] -->|Activación posterior al commit| M["Main Worker"]
    M -->|Lectura| P["Academic PMS · PostgreSQL"]
    M -->|Evento con clave de alojamiento| K["Apache Kafka · topic de eventos"]
    K -->|Grupo OTA A| A["OTA A Service"]
    K -->|Grupo OTA B| B["OTA B Service"]
    A -->|HTTP| SA["OTA A Simulator"]
    B -->|HTTP| SB["OTA B Simulator"]
    A --> DA["Kafka · dead-letter topic OTA A"]
    B --> DB["Kafka · dead-letter topic OTA B"]
    A -->|Comandos y resultados| API["Academic PMS · API"]
    B -->|Comandos y resultados| API
```

## Activación y recuperación

- `POST /synchronizations` acepta `{}` para la muestra completa o `propertyIds` para un subconjunto. `requestId` es opcional. Repetirlo con el mismo conjunto devuelve el mismo identificador. Reutilizarlo con otro conjunto devuelve `409`. El `202` indica que el Main Worker guardó la activación. La convergencia se verifica mediante lecturas de las OTA.
- El Main Worker guarda ambas proyecciones antes de producir. Kafka particiona por ID del alojamiento. El productor usa `acks=all` e idempotencia de producción y conserva el despacho hasta tener confirmación. Reutilizá el mismo número de particiones por escenario para preservar el orden por clave. El intermediario de laboratorio es un broker KRaft de un nodo.
- Cada consumidor guarda la secuencia y los checkpoints por alojamiento y destino. Omite duplicados y secuencias superadas, verifica el comando vigente del PMS antes de escribir y confirma el offset después de persistir el resultado. Los reintentos vuelven al mismo offset antes de avanzar. Cada consumidor procesa un registro a la vez, por lo que un reintento puede demorar otras particiones en ese grupo. El otro grupo mantiene su propio ritmo.
- Tras agotar los intentos, el consumidor publica el evento original con su topic, partición y offset en el dead-letter topic del destino. Confirma el offset original después de que Kafka confirma esa publicación. Una caída entre confirmaciones puede duplicar la evidencia de descarte. Para recuperar, activá el alojamiento con un nuevo `requestId` y E3 leerá el estado vigente.
- El primer evento puede iniciar `Publish` desde OTA vacías. Para republicar tras un retiro, solicitá un nuevo `Publish` en el PMS y activá E3 después del commit. A recupera los identificadores por códigos externos y escribe ambas dimensiones de calendario juntas. B usa la clave de idempotencia derivada del comando de alta y escribe cada dimensión por separado.

Los eventos reflejan el estado confirmado observado al preparar cada alojamiento. Si una escritura HTTP ya enviada llega tarde, una nueva activación permite reconciliar el estado vigente una vez asentadas las escrituras. La primera campaña empieza tras recibir el disparo posterior al commit. [Alcance experimental](../../../docs/design/alcance-experimental.md)

## Configuración y ejecución

Iniciá PostgreSQL, el PMS y los simuladores con los esquemas y catálogos del escenario. Prepará tres archivos bajo `tmp/event-driven/`. [Ejemplo de muestra y perfiles](../batch/README.md#configuración)

| Archivo | Configuración |
| --- | --- |
| `main.json` | Sección `Events` con `Sample`, `From`, `Until`, `OtaAChannelId` y `OtaBChannelId`. La ventana usa `[From, Until)`. |
| `ota-a.json` | Sección `Destination` con `Scenario`, `OtaAProfile` y los opcionales `HttpTimeoutSeconds` y `PmsTimeoutSeconds` (10 s). |
| `ota-b.json` | Sección `Destination` con `Scenario`, `OtaBProfile` y los mismos tiempos de espera opcionales. |

```powershell
docker compose --profile event-driven up --build
Invoke-RestMethod 'http://127.0.0.1:5190/synchronizations' -Method Post -ContentType 'application/json' -Body '{}'
docker compose exec event-driven-kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:9092 --list
docker compose exec event-driven-kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --describe --all-groups
```

Los valores por defecto son topic `sync.e3.properties`, tres particiones, grupos `sync.e3.ota-a` y `sync.e3.ota-b`, y dead-letter topics `sync.e3.properties.ota-a.dead` y `sync.e3.properties.ota-b.dead`. Cambiá el broker, el topic, el prefijo de grupos o el número de particiones con `E3_KAFKA_BOOTSTRAP_SERVERS`, `E3_KAFKA_TOPIC`, `E3_KAFKA_GROUP_PREFIX` y `E3_KAFKA_PARTITIONS`. El presupuesto por defecto incluye cinco intentos, con pausa de 2 s y un plazo de 180 s por intento. Ajustalos con `E3_MAX_ATTEMPTS`, `E3_RETRY_DELAY_SECONDS` y `E3_ATTEMPT_TIMEOUT_SECONDS`.

Compose monta los archivos de escenario mediante `E3_MAIN_SETTINGS_FILE`, `E3_OTA_A_SETTINGS_FILE` y `E3_OTA_B_SETTINGS_FILE`. Configurá los orígenes y el puerto con `E3_PMS_DB`, `E3_PMS_URL`, `E3_OTA_A_URL`, `E3_OTA_B_URL` y `E3_PORT`. El broker del perfil anuncia un listener interno. Para ejecutar los tres proyectos fuera de Compose, usá un broker accesible desde el host y configurá `Kafka:BootstrapServers`, el mismo `Kafka:Topic` y `Kafka:GroupPrefix`. Agregá `ConnectionStrings:PmsDb` y `Events:JournalPath` al Main Worker, y `Destination:PmsBaseUrl`, `Destination:SimulatorUrl` y `Destination:JournalPath` a cada consumidor. Solo el Main Worker escucha HTTP.

## Evidencia experimental

Los JSONL conservan `cycle`, alojamiento, destino, fase, dimensión y `operationId` cuando está disponible. El productor y los consumidores también registran las posiciones en Kafka. Compose conserva los tres JSONL y los datos y offsets del broker en volúmenes. Usá una instancia y un JSONL por proceso. Restaurá en conjunto el PMS, las OTA, los JSONL y los topics y offsets del escenario.
