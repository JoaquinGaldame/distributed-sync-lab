# IntegrationsCore

Biblioteca compartida de .NET 10 para leer Academic PMS, proyectar altas, contenido, calendario y ciclo de publicación, y verificar los resultados de ambos simuladores. Las tres estrategias pueden referenciar el mismo proyecto y usar la misma configuración experimental. [Matriz de diseño](../../../docs/design/integrations-core-y-ciclo-de-publicacion.md)

## Propósito en el experimento

Academic PMS administra sus propios alojamientos, recursos y tarifas. Cada OTA representa esos conceptos según su contrato. La biblioteca concentra las reglas que traducen el modelo del PMS a cada destino, determinan si los datos son suficientes y definen qué resultado debe observarse después de sincronizar.

Batch, orquestación HTTP y eventos usan las mismas reglas y la misma configuración experimental. Esto permite comparar cómo cada estrategia organiza el trabajo, responde a fallos y recupera operaciones con un criterio común de éxito. Por ejemplo, OTA A permite enviar precio y disponibilidad juntos, mientras que OTA B requiere dos solicitudes. La biblioteca prepara ambas variantes y permite verificar por fecha cada dimensión por separado.

La biblioteca consulta el PMS en modo de solo lectura y devuelve solicitudes preparadas, errores de validación y resultados esperados. Cada estrategia ejecuta las llamadas y administra los reintentos, el progreso y la telemetría.

## Compilar en Release desde la raíz

Con el SDK de .NET 10 instalado, abrí PowerShell en la raíz del repositorio `distributed-sync-lab` y ejecutá:

```powershell
dotnet build .\apps\main-worker\integrations-core\IntegrationsCore.csproj -c Release
```

El comando compila el proyecto de biblioteca y restaura sus dependencias cuando hace falta. Comprobá que la compilación termine correctamente y que se genere `apps\main-worker\integrations-core\bin\Release\net10.0\IntegrationsCore.dll`. El build verifica la compilación y la generación de la DLL. Las pruebas con PostgreSQL y los simuladores se realizan por separado.

## Referencia

Agregá una referencia al proyecto desde el consumidor, ajustando la ruta relativa. El artefacto compilado es `IntegrationsCore.dll`. La referencia al proyecto también resuelve la dependencia de Npgsql.

```xml
<ItemGroup>
  <ProjectReference Include="../integrations-core/IntegrationsCore.csproj" />
</ItemGroup>
```

## Entradas

- `PmsReader` recibe un `NpgsqlDataSource` administrado por el consumidor. Usá credenciales con permiso de lectura sobre las tablas del PMS. Las consultas del escenario completo requieren el esquema ampliado y propiedades con tarifas y recursos previamente preparados.
- Para el barrido experimental, usá `PmsReader.ReadCalendarAsync(propertyId, otaAChannelId, otaBChannelId, window)` una vez por alojamiento y ventana. Pasá `Value.OtaA` y `Value.OtaB` a sus adaptadores. Las dos publicaciones y los datos compartidos se leen en una transacción de solo lectura con aislamiento `REPEATABLE READ`.
- `PublicationKey` identifica la propiedad y el canal PMS. `ReadAsync` lee una publicación, un intervalo y, opcionalmente, una versión de contenido. `ReadPublicationAsync` y `ReadPublicationCommandAsync` consultan la publicación actual y el comando por ID. `ReadLatestPublicationCommandAsync` consulta el comando más reciente de la pareja.
- `ScenarioProfile`, `OtaAProfile` y `OtaBProfile` documentan los datos explícitos del escenario. Los IDs, códigos y precisiones de moneda deben resolverse desde los catálogos efectivos del entorno. Para una comparación reproducible, conservá la misma configuración en las tres estrategias.
- `ExternalMapping` representa una identidad devuelta por el destino. La clave incluye propiedad, canal y recurso. Para el identificador principal también se acepta el valor de la publicación del PMS.

## Preparar y verificar operaciones

1. Construí el plan con `PrepareContent`, `PrepareCalendar` o `PrepareLifecycle`. Para contenido, `Publish` prepara el alta o actualización en estado publicado. `Update` requiere la identidad principal y el estado remoto observado para conservarlo. Para cerrar o abrir, obtené el detalle remoto del recurso y pasá el JSON completo a `PrepareLifecycle`. Para retirar, alcanza con la identidad.
2. Si `Issues` tiene elementos, registrá sus códigos, campos y fechas. Si el plan es válido, ejecutá y comprobá sus `Preconditions` antes de procesar los pasos. Entre ellas se verifica la moneda remota antes de modificar precios existentes.
3. Ejecutá `ReadySteps` en el orden entregado. Cada paso contiene el método, ruta relativa y cuerpo JSON listo para enviar. La estrategia controla qué hacer ante una llamada con resultado ambiguo.
4. En un alta encadenada, leé el ID de la respuesta exitosa con `step.GeneratedId.Read(responseJson)` y conservá la correspondencia. Prepará de nuevo con las mismas entradas de contenido y las referencias acumuladas. Aplicá los pasos pendientes y omití los pasos con la misma clave que ya concluyeron para esa operación lógica. En A se obtiene primero el ID de propiedad, luego el de unidad y después el de plan. En B solo se obtiene el del anuncio. `PendingIdentities` indica las referencias que todavía hacen falta para completar la preparación o verificar el resultado. Los mismos nombres de paso se pueden volver a usar en otra operación lógica.
5. Cuando se resuelvan las referencias, usá las solicitudes de `Checks` y `RemoteCheck.Matches` con el estado HTTP y el JSON de respuesta. En calendario, cada escritura indica las dimensiones que toca y deben coincidir todas las comprobaciones de la dimensión que se evalúa. En OTA A la comprobación del precio incluye el detalle de la moneda de la propiedad. En el retiro se verifica un 404 del recurso consultado. `ExpectedDays` conserva la expectativa semántica con valores nulos para dimensiones no solicitadas.

El [escenario de calendario](../../../docs/design/alcance-experimental.md) exige identidades externas resueltas, una tarifa representable en ARS y una observación de disponibilidad para cada noche. `PrepareCalendar` acepta las correspondencias obtenidas durante el alta. También se pueden actualizar calendarios de publicaciones cerradas. En OTA A, `IsUnconfiguredCalendar` distingue un calendario vacío del resto de los conflictos.

El resultado de un comando vigente publica o limpia la referencia principal en el PMS. Cada estrategia administra las referencias secundarias, el envío y la recuperación de altas ambiguas. E1 persiste las referencias en el JSONL y usa el código externo de A o `Idempotency-Key` de B para recuperar. [Diseño del ciclo de publicación](../../../docs/design/integrations-core-y-ciclo-de-publicacion.md#ciclo-de-publicación-e-identidades)

## Casos de validación para la integración con los workers

| Caso | Resultado esperado |
|---|---|
| Alta con un recurso y una tarifa por fecha | A solicita propiedad, unidad y plan por etapas. B solicita el anuncio. Al resolver los IDs quedan disponibles las escrituras de secciones y las consultas de verificación |
| Actualización de contenido de una publicación cerrada | Ambos destinos conservan su estado de cierre |
| Falta un dato obligatorio, una tarifa o una correspondencia de catálogo | Se devuelve un código con el campo o la fecha afectados |
| Falta el ID de una unidad o un plan | A indica qué identidad falta y prepara únicamente las solicitudes con dependencias resueltas |
| Falta una observación de calendario | Se devuelve `missing_availability` para la fecha y el plan queda rechazado |
| Dos tarifas coinciden en una noche | Se devuelve `overlapping_rates` para la fecha |
| OTA B aplicó precios y falló disponibilidad | La comprobación de precio puede ser exitosa. La de disponibilidad se evalúa y recupera por su cuenta |
| Cerrar, abrir y retirar | Cerrar y abrir conservan el ID y cambian el estado general. Tras retirar, la consulta del ID devuelve 404 |
