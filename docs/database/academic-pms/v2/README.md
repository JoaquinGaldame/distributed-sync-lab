# Academic PMS v2: modelo de negocio independiente

## Estado de esta especificación

Este documento describe la expansión del modelo propio de Academic PMS. El PMS administra alojamientos y sus procesos internos, y conserva la administración interna de canales y publicaciones. Esa administración es parte del negocio del PMS: permite decidir en qué destinos se gestiona cada alojamiento y conservar sus identificadores externos. El PMS no copia las reglas particulares de cada destino; la semántica técnica de sus operaciones pertenece al adaptador correspondiente.

El código del `PmsDbContext` y las entidades ya representan esta expansión. La migración EF Core v2 todavía debe generarse, revisarse y ser aplicada por la persona responsable de la base. El snapshot versionado sigue representando v1 hasta que se genere esa migración. Por lo tanto, la documentación no presenta un SQL v2 aplicado ni afirma que la base actual contenga las tablas nuevas.

## Vocabulario y responsabilidad

| Concepto | Significado en Academic PMS |
| --- | --- |
| Alojamiento (`properties`) | Entidad que el negocio administra. Conserva su identidad, nombre y datos importados de referencia. |
| Canal (`channels`) | Destino externo que el PMS administra como parte de sus operaciones. El catálogo y sus endpoints existentes se conservan. |
| Publicación (`publications`) | Relación administrada por el PMS entre alojamiento y canal, incluido el identificador externo conocido y la decisión de publicación. No se elimina ni se reemplaza por una relación oculta en `integrations-core`. |
| Recurso (`property_resources`) | Elemento que el PMS administra dentro de un alojamiento. Puede ser reservable directamente o agrupar recursos hijos. El modelo permite una jerarquía opcional; no se crean recursos automáticamente a partir de los CSV. |
| Reserva (`reservations`) | Compromiso interno para un intervalo semiabierto `[starts_on, ends_on)`, opcionalmente asignado a un recurso. Conserva cantidad de huéspedes y el importe/moneda acordados, si se conocen. |
| Orden de mantenimiento (`maintenance_orders`) | Trabajo interno sobre el alojamiento o uno de sus recursos, con intervalo y estado propios. |
| Tarifa (`pms_rates`) | Importe por noche y moneda que define Academic PMS para un intervalo. No se deriva de `properties.price`. |
| Calendario observado (`calendar_days`) | Disponibilidad y restricciones que reportó el snapshot de origen, a nivel de alojamiento. Es una observación externa histórica, no una reserva ni una orden de mantenimiento. |
| Cambio operativo (`operational_changes`) | Secuencia propia para ordenar snapshots de calendario, tarifas, reservas y mantenimiento. No se mezcla con `property_changes`, que conserva el historial de contenido del alojamiento. |
| Procedencia experimental (`experimental_data_provenance`) | Registra semilla, versión de regla, snapshot, entidad y clave estable de cada fixture generado. |

Los estados permitidos por el esquema son internos al PMS. Para reservas: `Requested`, `Confirmed`, `CheckedIn`, `Completed`, `Cancelled` y `Rejected`. Para mantenimiento: `Scheduled`, `InProgress`, `Completed` y `Cancelled`. Las restricciones SQL limitan los valores permitidos; las transiciones entre estados deberán hacerse mediante comandos de aplicación que validen el ciclo de vida, no mediante una edición directa de las filas.

Las fechas se interpretan como intervalos semiabiertos: la fecha inicial se incluye y la final se excluye. Por ello, una reserva del 10 al 12 ocupa las noches del 10 y 11. Los rangos con final igual o anterior al inicio se rechazan. El recurso asociado, cuando existe, debe pertenecer al mismo alojamiento que la reserva, el mantenimiento o la tarifa.

## Separación de datos observados y operativos

El dataset actual contiene 27.890 alojamientos importados y 10.179.851 filas de calendario aceptadas. El importador conserva sus IDs y valores originales. `calendar_days.is_available = false` permanece como observación del snapshot; no se convierte en una reserva, un bloqueo interno ni una tarea de mantenimiento.

`properties.price` conserva el campo de v1 y su API existente. Su significado como importe del snapshot no se convierte automáticamente en una tarifa operativa. Las tarifas propias del PMS viven separadas en `pms_rates`. La evolución no debe borrar ni reescribir los valores ya importados ni cambiar el contrato existente de propiedades sin una decisión explícita.

El calendario fuente sigue en alcance de alojamiento porque la fuente no identifica habitaciones o recursos internos. Los nuevos `property_resources` se crearán solo mediante datos internos o fixtures explícitos. No se fabricará una habitación para cada fila del dataset.

## Fixture determinista sin otra importación

El endpoint `POST /experimental-scenarios/pms-v1/initialize` ejecuta la regla `academic-pms-scenario-v1` sobre filas ya almacenadas.

1. Enumera la población importada por ID de PMS. La carga de Inside Airbnb usa el mismo valor en `properties.id` y `properties.source_listing_id`; el escenario usa ese criterio para delimitar la población. La posición para asignar reservas y mantenimientos se calcula sobre esa población completa.
2. Selecciona los alojamientos pendientes y, para cada uno que ya tenga calendario, crea un recurso reservable sintético con una clave y un UUID deterministas.
3. Si hay al menos un día observado como disponible, crea una tarifa sintética de 30 días. Usa la semilla `academic-pms-scenario-seed-2026-01`, el `sourceRecordId` (o el ID PMS si falta) y `:rate`. El importe es `50.000 + (primeros cuatro bytes big-endian de SHA-256 de esa cadena módulo 200.001)`, entre ARS 50.000 y 250.000; `ARS` es un valor de fixture, no un dato inferido.
4. Para cada cuarto elemento de la selección (índice divisible por cuatro), intenta crear una reserva confirmada sintética en el primer tramo consecutivo de días observados como disponibles que satisfaga la estancia mínima fuente. Su importe acordado es la tarifa sintética multiplicada por las noches.
5. Para el elemento siguiente (índice con resto uno al dividir por cuatro), intenta crear una orden de mantenimiento sintética de un día sobre una fecha observada como disponible.
6. Agrega el evento `CalendarSnapshotImported` para el calendario almacenado del alojamiento si falta. Las claves estables permiten reutilizar los eventos y datos sintéticos de ejecuciones anteriores.
7. Guarda filas sintéticas, cambios operativos y marcas de evaluación en una sola transacción por lote. Las marcas viven en `experimental_data_provenance` y distinguen los alojamientos sin calendario, sin días disponibles o sin una estancia apta para la reserva.

La selección de fechas solo hace que el escenario sea ejecutable; no afirma que ocurrieran reservas o mantenimientos reales. El calendario importado no se modifica. Los importes, moneda, huésped, estados y tareas creados son datos sintéticos identificados por su procedencia. Si no existe una fecha adecuada, el fixture correspondiente se omite; no se inventa disponibilidad. La respuesta cuenta propiedades sin una fecha observada disponible que permita crear operaciones.

El endpoint requiere que se hayan importado propiedades. Para generar datos dependientes de fechas, el alojamiento debe tener calendario. Si una propiedad se evaluó antes de que llegara su calendario, vuelve a quedar pendiente cuando aparecen sus primeras observaciones. Las marcas se vinculan al snapshot de origen documentado. La importación del laboratorio valida el hash del CSV y admite una sola carga de calendario. Una sustitución del snapshot requerirá declarar su nueva identidad antes de reevaluar la población.

`batchSize` indica cuántos alojamientos pendientes se confirman juntos y vale 5.000 por defecto. `maxProperties` permite limitar el total procesado por solicitud. Dentro de cada lote, el servicio lee el calendario por grupos más pequeños para acotar la memoria. El `POST` responde cuando termina el trabajo de esa solicitud. Si falla un lote, se revierten sus filas y marcas. Los lotes confirmados conservan sus marcas y la próxima llamada toma los pendientes. Un bloqueo en PostgreSQL evita inicializaciones simultáneas.

El resultado informa la población importada, los pendientes iniciales y finales, los lotes confirmados, las filas creadas y los motivos de evaluación incompleta. El refactor reutiliza las tablas de PMS v2. Los ejemplos de solicitud están en la [guía de endpoints](../../../apps/academic-pms/api-endpoints.md).

## Tratamiento de las tablas v1

`channels` y `publications` continúan activas: se conservan sus tablas, filas y operaciones CRUD. La expansión v2 debe ampliar lo necesario para el ciclo de publicación sin retirar esos contratos. Las reglas que describen cómo una OTA ejecuta una operación se mantienen en su adaptador; el PMS registra la intención y el resultado de negocio.

`properties`, `property_changes` y `calendar_days` conservan su estructura física v1 en esta etapa para evitar reconstruir o duplicar millones de filas. Las tablas nuevas se agregan mediante una migración. La revisión de la migración deberá confirmar expresamente que no elimina ni vuelve a crear las tablas base.

## Nuevas tablas representadas por el modelo

| Tabla | Clave y relaciones | Regla principal |
| --- | --- | --- |
| `channels`, `publications` | Tablas v1 y sus claves existentes | Mantienen el catálogo de destinos y la relación de publicación administrada por el PMS. |
| `property_resources` | UUID; FK a alojamiento; padre opcional dentro del mismo alojamiento; clave de recurso única por alojamiento | Permite representar cero o varios recursos explícitos. |
| `reservations` | UUID; FK a alojamiento y recurso opcional del mismo alojamiento | Guarda estado interno, intervalo, huéspedes e importe/moneda acordados. |
| `maintenance_orders` | UUID; FK a alojamiento y recurso opcional del mismo alojamiento | Guarda el trabajo y su período sin convertirlo en reserva. |
| `pms_rates` | UUID; FK a alojamiento y recurso opcional del mismo alojamiento | Guarda importe, moneda e intervalo de vigencia definidos por el PMS. |
| `operational_changes` | secuencia creciente y UUID de evento único; FK a alojamiento y recurso opcional del mismo alojamiento | Ordena por separado snapshots de calendario y cambios de reservas, mantenimiento y tarifas. |
| `experimental_data_provenance` | ID identity y clave de escenario única | Permite auditar la generación determinista sin afirmar que los datos sean observaciones reales. |
| `publication_operations` | ID identity; `operation_id` único; secuencia única por alojamiento/canal; FK compuesta a `publications` | Registra el comando lógico solicitado y su resultado conocido. No guarda los intentos técnicos de entrega. |

El ID externo devuelto por el canal se registra en `publication_operations.external_property_id` y actualiza `publications.external_property_id`. La restricción de unicidad existente por canal impide asignar el mismo ID externo a dos alojamientos.

Las operaciones `Publish`, `Open`, `Close` y `Remove` expresan intención del PMS. Sus efectos particulares en cada destino pertenecen al adaptador. `Close` y `Remove` producen ambos el estado deseado `published = false` en el PMS, pero se conservan como comandos distintos porque un canal puede cerrar una publicación y otro retirarla. El resultado observado diferencia `Closed`, `Removed`, `Published` y `Absent`.

Cada comando tiene como máximo un resultado final (`Succeeded`, `Failed` o `OutcomeUnknown`). La secuencia permite identificar cuál comando es el más reciente si una operación anterior termina después de que ya se solicitó otra. Los reintentos, errores HTTP y demás intentos técnicos se guardan en la estrategia de sincronización y se correlacionan con `operation_id`.

Las operaciones de aplicación aún deben ser la frontera para validar la disponibilidad compuesta, las transiciones de estado y la ausencia de intervalos incompatibles. El modelo relacional valida tipos de estado, rangos de fechas, cantidad positiva de huéspedes, importes no negativos y relaciones de pertenencia. Las tablas v1 y sus APIs validadas se conservan; su evolución debe hacerse de forma aditiva y sin cambiar el flujo de importación existente.
