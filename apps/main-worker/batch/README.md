# E1 · Batch centralizado

Worker .NET 10 que recorre una muestra configurable del PMS. Inicia al arrancar y puede ejecutar un solo barrido o barridos periódicos sin superposición. Usa PostgreSQL en modo de solo lectura, la API de operaciones del PMS y los contratos HTTP de las OTA. Comparte las proyecciones y verificaciones de contenido, calendario y ciclo de vida con `integrations-core`. [Alcance experimental](../../../docs/design/alcance-experimental.md)

## Configuración

Arrancá con alojamientos elegibles en el PMS y con los catálogos de las OTA cargados. Para el alta inicial, dejá vacías las OTA. Guardá la configuración en `tmp/batch/appsettings.json` desde la raíz. Elegí las fechas e IDs de la muestra y verificá los perfiles contra los catálogos efectivos. `Sample` contiene IDs del PMS. E1 obtiene las identidades de las OTA al publicar.

```json
{
  "Batch": {
    "RunOnce": false,
    "IntervalSeconds": 30,
    "HttpTimeoutSeconds": 10,
    "From": "2025-03-20",
    "Until": "2025-03-27",
    "OtaAChannelId": 1,
    "OtaBChannelId": 2,
    "PmsBaseUrl": "http://localhost:5080",
    "OtaABaseUrl": "http://localhost:5160",
    "OtaBBaseUrl": "http://localhost:5161",
    "JournalPath": "state/batch.jsonl",
    "Sample": ["ID_PMS_1", "ID_PMS_2"],
    "Scenario": {
      "CountryCode": "AR",
      "City": "Buenos Aires",
      "Timezone": "America/Argentina/Buenos_Aires",
      "MaxGuests": 2,
      "MaxAdults": 2,
      "MaxChildren": 0
    },
    "OtaAProfile": {
      "PropertyTypeId": 1,
      "UnitTypeId": 1,
      "LanguageId": 14,
      "CancellationPolicyId": 1,
      "CurrencyIds": { "ARS": 3 },
      "RatePlanName": "Plan experimental"
    },
    "OtaBProfile": {
      "CategoryCode": "APARTMENT",
      "RentalModeByRoomType": {
        "Entire home/apt": "ENTIRE_PLACE",
        "Private room": "PRIVATE_SPACE",
        "Shared room": "SHARED_SPACE",
        "Hotel room": "PRIVATE_SPACE"
      },
      "LanguageCode": "es-AR",
      "CancellationTermCode": "NO_REFUND",
      "CurrencyDecimals": { "ARS": 2 }
    }
  }
}
```

`From` es inclusivo y `Until` es exclusivo. Configurá `ConnectionStrings:PmsDb` para la copia experimental con credenciales de lectura. Las URLs son orígenes HTTP(S) sin rutas. Los valores de catálogos y la modalidad del ejemplo son decisiones del escenario y deben coincidir en las tres estrategias.

## Publicación, cambios y recuperación

- Para el alta masiva, incluí los IDs internos en la muestra. E1 solicita `Publish` por canal habilitado cuando el alojamiento todavía carece de vínculo e intención previa. Reutiliza el comando existente si otra solicitud llegó primero.
- Usá la API del PMS para cambiar la ficha o solicitar `Publish`, `Open`, `Close` o `Remove` por canal. E1 toma el último comando. Abrir y cerrar requieren un recurso existente y conservan su ID. Para republicar tras un retiro, solicitá un nuevo `Publish`. [Operaciones del PMS](../../../docs/apps/academic-pms/api-endpoints.md#ciclo-de-operaciones-de-publicación)
- Los calendarios se reconcilian por lectura. A aplica precio y disponibilidad juntos y B los aplica por separado. E1 solo completa un comando en el PMS después de verificar su resultado de publicación. Los fallos recuperables dejan el comando en `Requested` y el siguiente barrido retoma el estado observado.
- Conservá el mismo JSONL para reiniciar una corrida. Ahí quedan los intentos, resultados y las identidades requeridas para recuperar altas y operaciones incompletas. Las referencias principales verificadas también quedan en el PMS. Usá una instancia por escenario y un JSONL nuevo al restaurar todas las bases para otra corrida. En B la deduplicación por clave dura mientras exista el anuncio. La comprobación final debe esperar a que terminen las entregas tardías. [Diseño de identidades](../../../docs/design/integrations-core-y-ciclo-de-publicacion.md#ciclo-de-publicación-e-identidades)

Un ciclo devuelve `0` cuando toda la muestra queda sin trabajo pendiente y `1` cuando quedan diferencias o falla el arranque. El resultado corresponde a los estados fuente leídos durante el barrido.

## Ejecución local

En PowerShell desde la raíz, con PostgreSQL, PMS y ambas OTA disponibles:

```powershell
$batchProject = (Resolve-Path './apps/main-worker/batch/Batch.csproj').Path
$env:ConnectionStrings__PmsDb = 'Host=localhost;Port=5433;Database=BASE_EXPERIMENTAL;Username=LECTOR_PMS;Password=CLAVE'
Push-Location ./tmp/batch
dotnet run --project $batchProject -- --Batch:RunOnce=true
Pop-Location
```

Para ejecutar barridos periódicos, quitá `--Batch:RunOnce=true` y dejá `RunOnce` en `false`.

## Docker Compose

Iniciá antes el PMS y ambos simuladores del escenario. Si usás Compose local, reconstruí los tres servicios con el perfil `console` para cargar los contratos actualizados. Aplicá los esquemas y cargá los catálogos y la muestra fuente.

```powershell
docker compose run --rm --build batch --Batch:RunOnce=true
docker compose --profile batch up --build batch
```

Compose monta `tmp/batch/appsettings.json` en modo de solo lectura y conserva el JSONL en el volumen `batch-state`. Usá `BATCH_SETTINGS_FILE` para elegir otro archivo, `BATCH_JOURNAL_FILE` para nombrar el registro y `BATCH_PMS_DB`, `BATCH_PMS_URL`, `BATCH_OTA_A_URL` y `BATCH_OTA_B_URL` para cambiar las conexiones del contenedor.
