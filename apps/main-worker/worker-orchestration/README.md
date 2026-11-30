# E2 · Orquestación síncrona HTTP

E2 consta de tres aplicaciones ASP.NET Core sobre .NET 10. El perfil `worker-orchestration` de Compose levanta las tres sin iniciar E1.

| Aplicación | Responsabilidad |
| --- | --- |
| `MainWorker` | Recibe la activación después del commit. Lee una instantánea coherente del PMS para las dos OTA, consulta la intención vigente y coordina llamadas HTTP síncronas a ambos servicios. Registra resultados de publicación en la API del PMS y conserva el progreso y la evidencia en JSONL. |
| `OtaAService` | Usa el adaptador de A para preparar, ejecutar y verificar operaciones contra OTA A Simulator. Recupera altas mediante el código externo de la propiedad, unidad o plan. Escribe precio y disponibilidad juntos. |
| `OtaBService` | Usa el adaptador de B para preparar, ejecutar y verificar operaciones contra OTA B Simulator. Recupera la identidad del anuncio por su clave de idempotencia. Reconcila precio y disponibilidad de forma independiente. |

Solo el orquestador accede al PMS. Los dos servicios reciben la instantánea y las identidades conocidas mediante `POST /reconcile` y devuelven las observaciones y las correspondencias obtenidas. El orquestador guarda el localizador de A o la clave de B antes del alta, y conserva cada resultado de fase por canal. El PMS conserva la referencia principal después de un resultado vigente verificado. Cada aplicación se ejecuta como un proceso independiente. Los servicios especializados pueden reiniciarse sin perder el progreso del orquestador. [Alcance experimental](../../../docs/design/alcance-experimental.md)

## Configuración y ejecución

Iniciá PostgreSQL, Academic PMS y ambos simuladores con los esquemas aplicados, los catálogos cargados y la muestra en el PMS. Para el alta inicial, los catálogos de alojamientos de ambas OTA empiezan vacíos. Los siguientes archivos de configuración se guardan en `tmp/worker-orchestration/` desde la raíz.

| Archivo | Sección y campos |
| --- | --- |
| `main.json` | `Orchestration` con `Sample` (IDs del PMS), `From`, `Until`, `OtaAChannelId`, `OtaBChannelId`, `PmsBaseUrl`, `OtaAServiceUrl`, `OtaBServiceUrl` y `JournalPath`. Opcionales `PmsTimeoutSeconds` (10) y `ServiceTimeoutSeconds` (180). Para ejecución local agregá `ConnectionStrings:PmsDb` o su variable de entorno. |
| `ota-a.json` | `Destination` con `Scenario`, `OtaAProfile`, `SimulatorUrl` y, opcionalmente, `HttpTimeoutSeconds` (10). |
| `ota-b.json` | `Destination` con `Scenario`, `OtaBProfile`, `SimulatorUrl` y, opcionalmente, `HttpTimeoutSeconds` (10). |

Para usar el mismo escenario que E1, copiá la muestra, los canales y las fechas de su configuración a `Orchestration` y los objetos `Scenario` y `OtaAProfile` o `OtaBProfile` a la sección `Destination` correspondiente. Los perfiles tienen la misma estructura y deben coincidir con los catálogos efectivos. La ventana es `[From, Until)`. [Ejemplo de perfiles y muestra](../batch/README.md#configuración)

```powershell
docker compose --profile worker-orchestration up --build worker-orchestration
```

Compose monta los tres archivos, configura las URLs internas y publica el orquestador en `127.0.0.1:5180`. Los servicios de destino quedan en la red de Compose. Las variables `E2_MAIN_SETTINGS_FILE`, `E2_OTA_A_SETTINGS_FILE` y `E2_OTA_B_SETTINGS_FILE` permiten cambiar los archivos. Para ajustar el entorno, usá `E2_PORT`, `E2_PMS_DB`, `E2_PMS_URL`, `E2_OTA_A_URL`, `E2_OTA_B_URL` y `E2_JOURNAL_FILE`. El volumen `orchestration-state` conserva el JSONL.

Para ejecución local, ejecutá cada proyecto desde el directorio que contiene su configuración como `appsettings.json`. Usá `dotnet run --project <ruta-absoluta-al-csproj> -- --urls http://127.0.0.1:<puerto>` con un puerto distinto para cada aplicación. En el orquestador configurá `OtaAServiceUrl` y `OtaBServiceUrl` con los puertos de los servicios especializados. En cada servicio configurá `SimulatorUrl` con el puerto de su simulador.

## Activación y recuperación

`POST /synchronizations` con `{}` sincroniza la muestra completa. El campo opcional `propertyIds` reduce el pedido a un subconjunto de la muestra. El campo opcional `requestId` identifica la activación en el JSONL y permite correlacionarla con la carga experimental.

```powershell
$e2 = 'http://127.0.0.1:5180'
Invoke-RestMethod "$e2/synchronizations" -Method Post -ContentType 'application/json' -Body '{}'
$body = @{ requestId = [guid]::NewGuid(); propertyIds = @('ID_PMS_1') } | ConvertTo-Json
Invoke-RestMethod "$e2/synchronizations" -Method Post -ContentType 'application/json' -Body $body
Invoke-RestMethod "$e2/synchronizations/recover" -Method Post
```

- La primera activación solicita y ejecuta `Publish` en los canales habilitados que todavía carecen de vínculo e intención previa. E2 obtiene los IDs al publicar. Para ficha, calendario y ciclo de vida, activá E2 después del commit de la mutación. Para republicar tras un retiro, solicitá un nuevo `Publish` en el PMS y activá E2.
- Las solicitudes esperan el resultado del trabajo síncrono. `200` indica que los destinos aplicables fueron verificados. `202` devuelve el detalle por alojamiento y destino y señala que hay trabajo pendiente para recuperar. La respuesta refleja la instantánea leída para cada alojamiento.
- `POST /synchronizations/recover` retoma los alojamientos pendientes del JSONL, incluso tras reiniciar. Lee el estado fuente vigente y verifica el estado externo antes de volver a escribir. El orquestador serializa las activaciones y registra cada pedido antes de enviarlo a los servicios. Un disparo nuevo para un alojamiento reemplaza su activación pendiente. Conservá una única instancia por aplicación y un único JSONL por escenario. Usá un registro nuevo cuando restaures en conjunto el PMS y las OTA.
- El JSONL correlaciona intentos, observaciones y resultados por `cycle` (ID de activación), alojamiento, destino, dimensión de calendario e `operationId` del PMS cuando corresponde. La señal de convergencia es la lectura verificada. Si el servicio especializado pierde su respuesta, el orquestador registra un resultado desconocido y conserva el trabajo. En B, la deduplicación por clave dura mientras existe el anuncio. Tras fallos con entregas tardías, volvé a activar la reconciliación una vez que se hayan asentado.
