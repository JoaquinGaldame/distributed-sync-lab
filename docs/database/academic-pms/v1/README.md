# Academic PMS — v1, antes de integrations-core

## Identificación

Esta versión representa la línea base del modelo relacional de Academic PMS anterior a la integración externa con OTA A y OTA B. Es una especificación del esquema; no constituye por sí misma una migración ni una instrucción para modificar una base existente.

La guía de instalación identifica la secuencia histórica de esta línea base como `20260927060537_InitialPms`, seguida de `20260928200414_ExpandPropertyForInsideAirbnb`.

La especificación corresponde a `apps/academic-pms/Infrastructure/Persistence/PmsDbContext.cs` y a las entidades `Property`, `PropertyChange`, `CalendarDays`, `Channel` y `Publication`.

## Archivos

- [`schema.sql`](./schema.sql): DDL de referencia de las cinco tablas de negocio y sus índices/relaciones.
- [`reference-data.sql`](./reference-data.sql): canales iniciales incluidos por EF mediante `HasData`.
- [Carga del dataset](./carga-dataset.md): diferencia el esquema de la importación de datos experimentales.

## Tablas de esta versión

| Tabla | Propósito |
| --- | --- |
| `properties` | Estado actual simplificado del alojamiento importado o creado en el PMS. |
| `property_changes` | Historial versionado del estado descriptivo de la propiedad; incluye una instantánea por propiedad al importarla. |
| `calendar_days` | Disponibilidad y restricciones de estancia por propiedad y fecha. En esta versión el CSV de calendario no contiene precio diario. |
| `channels` | Catálogo de destinos habilitados, con tres valores iniciales. |
| `publications` | Asociación actual de una propiedad con un canal, un ID externo opcional y el booleano `published`. |

EF agrega además `__EFMigrationsHistory` cuando se aplican migraciones. Esa tabla es de control de EF y no forma parte del DDL manual de referencia.

## Relaciones y límites

- `calendar_days.property_id` referencia `properties.id` y se elimina en cascada.
- `publications.property_id` referencia `properties.id` y se elimina en cascada.
- `publications.channel_id` referencia `channels.id` y restringe el borrado del canal.
- `property_changes` no tiene una FK configurada explícitamente a `properties` en el modelo EF actual.
- `properties.price` es un precio general del anuncio; no representa todavía tarifa por plan y fecha.
- `calendar_days` no tiene precio ni relación con unidad o plan tarifario.
- `publications` solo almacena un ID externo de alojamiento por canal y un booleano. La evolución de ese ciclo se describe en [el diseño de integraciones y publicación](../../../design/integrations-core-y-ciclo-de-publicacion.md).

## Cómo leer el SQL de referencia

`schema.sql` presenta el DDL de referencia de esta línea base. La creación y actualización ordinaria de una base se realiza mediante migraciones EF Core versionadas, no ejecutando directamente este archivo sobre una base existente. Las migraciones constituyen el historial de evolución del esquema; el SQL ofrece una representación legible de esta versión.
