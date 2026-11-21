# Diseño técnico: integraciones y ciclo de publicación

## Propósito

Este documento fija el diseño previo a implementar `integrations-core` y las estrategias de sincronización. Define cómo transformar el modelo fuente del Academic PMS a los contratos de OTA A y OTA B, cómo decidir si una operación es representable en cada destino y cómo conservar la relación y el ciclo de vida de cada publicación.

El alcance se organiza en dos versiones del modelo fuente: Academic PMS v1 es la línea base previa a la integración; Academic PMS v2 es el modelo objetivo que habilita las operaciones externas. Las tablas de v2 se describen como diseño requerido y no como componentes ya implementados.

Los simuladores OTA son destinos externos independientes. El PMS es la fuente de verdad interna; no se debe inferir que un cambio en el PMS ya fue aplicado en una OTA.

## Academic PMS v1 como línea base

La línea base v1 de Academic PMS está especificada en [la documentación de su esquema](../database/academic-pms/v1/README.md). Su modelo relacional contiene `properties`, `property_changes`, `calendar_days`, `channels` y `publications`.

En esta versión:

- `channels`: catálogo de destinos, con código estable y habilitación global.
- `publications`: una fila por propiedad y canal, con `external_property_id` nullable y `published` booleano.
- `property_changes`: instantáneas versionadas de cambios de propiedades.

La clave de `publications` es `(property_id, channel_id)` y el ID externo es único dentro de cada canal. Esto permite una asociación básica entre propiedad y OTA, pero `published` mezcla conceptos diferentes: intención de publicar, existencia remota y estado operativo. Tampoco expresa si un recurso remoto fue cerrado o eliminado, ni el ciclo de operaciones pendientes.

Además, OTA A modela `Property -> Unit -> RatePlan`; por lo tanto, una sola propiedad interna puede requerir varios identificadores externos. OTA B representa un anuncio (`Listing`) individual y genera un UUID. La relación PMS-OTA debe poder representar ambos modelos sin asumir que todos los destinos tienen la misma cardinalidad.

## Modelo relacional objetivo: Academic PMS v2

El modelo v1 representa la propiedad con una estructura plana (`name`, `price`, `room_type`, ubicación y estancia mínima) y un calendario de disponibilidad. No contiene entidades propias para unidades, planes tarifarios, habitaciones, camas, políticas comerciales, amenidades ni precios por plan y fecha. Por lo tanto, v1 no permite construir una integración completa y comparable con los contratos de A y B.

Academic PMS v2 es el modelo fuente requerido por el laboratorio para la integración externa. Su implementación debe preceder a `integrations-core`; no se considera una mejora fuera del alcance experimental. La biblioteca no inventará información ni ocultará su ausencia con valores por defecto. El PMS representa el significado de negocio de forma canónica y cada adaptador proyecta esos datos al contrato particular de la OTA.

### Entidades fuente propuestas

Las entidades siguientes son una propuesta normalizada. Los nombres físicos podrán ajustarse durante el diseño EF/SQL, manteniendo sus relaciones y significados:

| Entidad PMS | Datos que conserva | Correspondencia principal |
| --- | --- | --- |
| `properties` | identidad, nombre, categoría/tipo, ubicación, zona horaria, moneda, idioma, capacidad y estado interno | OTA A Property; OTA B Listing |
| `property_texts` | título/resumen/descripción por idioma | textos/descripciones de A y B |
| `property_contacts` | contactos por rol e idioma | contactos de A y B |
| `property_amenities` | amenidades del alojamiento | facilities de Property en A; amenities de Listing en B |
| `property_house_rules` | horarios y reglas generales del alojamiento | reglas de estancia/casa en A y B |
| `property_charges` | cargos, base de cálculo, importe/porcentaje e inclusión | cargos de A y fees de B |
| `units` | unidad alquilable, tipo, inventario total y capacidad | Unit en A; unidad física representada por Listing en B |
| `unit_rooms` | habitaciones/espacios de cada unidad, tipo, descripción, superficie y orden | distribución de Unit en A; Rooms del Listing en B |
| `room_beds` | tipo y cantidad de camas por espacio | información de camas de A/B |
| `unit_amenities` | facilities específicas de una unidad | facilities de Unit en A; amenidades proyectadas a B cuando correspondan |
| `rate_plans` | moneda heredada o explícita, política de cancelación, estadía mínima/máxima y estado | RatePlan en A; configuración comercial del Listing en B |
| `unit_inventory` | unidades disponibles y estado por fecha | inventario/cierre de Unit en A; disponibilidad del Listing en B |
| `rate_calendar` | precio por fecha y plan tarifario, más restricciones diarias que el modelo soporte | calendario del RatePlan en A; precios por fecha de B |
| `calendar_changes` | cambios versionados de disponibilidad e importes por unidad, plan y fechas afectadas | flujo ordenado para que batch/eventos detecten qué calendario sincronizar |

La estructura recomendada es `Property -> Unit -> RatePlan`, con espacios/camas bajo la unidad. La tarifa y la disponibilidad son datos separados: el precio pertenece al plan y fecha; el inventario pertenece a la unidad y fecha. Las claves foráneas y restricciones deben impedir calendarios huérfanos y rangos inválidos.

OTA B no tiene el mismo concepto de inventario agregado ni varios planes por anuncio. La regla de equivalencia para la comparación será seleccionar explícitamente propiedades con **una unidad alquilable (inventario total igual a uno) y un plan tarifario aplicable**. El `Listing` de B corresponderá a esa unidad; A recibirá la propiedad, la unidad y el plan. Si una propiedad no cumple el criterio, se marca como fuera del conjunto comparable con una razón registrada, no se transforma de forma arbitraria. El PMS completo podrá seguir representando varias unidades y planes, aunque ese subconjunto no se use en esta comparación.

### Origen de los datos y propiedades importadas

Los datos disponibles en Inside Airbnb no necesariamente incluyen todos los campos requeridos por los contratos de A y B. El esquema del PMS debe poder almacenarlos, pero cada valor usado en experimentos debe tener procedencia. Para los campos que el dataset no aporta, se usarán datos experimentales adicionales explícitos, generados con reglas y semillas registradas o ingresados como fixtures controlados. No se presentarán esos campos como datos observados en Inside Airbnb.

Cada propiedad/campo experimental debe permitir distinguir, al menos en el proceso de preparación documentado, si proviene del dataset, fue transformado o fue generado para el experimento. Los valores generados deben ser consistentes entre estrategias y reiniciables al mismo estado inicial.

### IDs externos con recursos fuente reales

Al incorporar `units` y `rate_plans`, el `source_resource_key` deja de ser una etiqueta sintética como `default-unit`: referencia la entidad fuente concreta. La tabla de mapeos guarda por publicación/canal y tipo de recurso el ID PMS y el ID que asignó la OTA.

Ejemplo conceptual:

| Canal | Tipo | ID PMS | ID externo |
| --- | --- | --- | --- |
| OTA A | Property | `property_id` | `ota_a_property_id` |
| OTA A | Unit | `unit_id` | `ota_a_unit_id` |
| OTA A | RatePlan | `rate_plan_id` | `ota_a_rate_plan_id` |
| OTA B | Listing | `unit_id` | UUID devuelto por OTA B |

Las claves fuente de cada tipo tienen ámbito y restricciones: un ID externo no puede apuntar a dos recursos fuente activos del mismo canal; un plan tarifario pertenece a una unidad; y los recursos hijos conservan su relación padre. La biblioteca resuelve desde entidades PMS reales al recurso externo apropiado usando el adaptador del canal.

La transición de PMS v1 a v2 requiere migraciones EF Core versionadas, evolución de las APIs de escritura/consulta e importación/fixtures. No alcanza con agregar tablas vacías: el baseline experimental debe poblar los campos necesarios de forma reproducible antes de integrar y comparar estrategias. El historial de migraciones y la secuencia para generarlas se documentan en [Academic PMS](../database/academic-pms/README.md).

## Diseño relacional propuesto

La relación principal sigue siendo una publicación de una propiedad fuente en un canal. El booleano `published` se reemplaza conceptualmente por estados explícitos, y los IDs externos se representan en una relación hija que admite varios recursos por publicación.

```mermaid
erDiagram
    PROPERTIES ||--o{ PROPERTY_PUBLICATIONS : publica
    CHANNELS ||--o{ PROPERTY_PUBLICATIONS : destino
    PROPERTY_PUBLICATIONS ||--o{ EXTERNAL_RESOURCE_MAPPINGS : identifica
    EXTERNAL_RESOURCE_MAPPINGS ||--o{ EXTERNAL_RESOURCE_MAPPINGS : parent
    PROPERTY_PUBLICATIONS ||--o{ PUBLICATION_OPERATIONS : registra

    PROPERTIES {
        string id PK
    }
    CHANNELS {
        long id PK
        string code UK
        boolean is_enabled
    }
    PROPERTY_PUBLICATIONS {
        long id PK
        string property_id FK
        long channel_id FK
        string desired_state
        string observed_state
        string sync_status
        long desired_version
        long applied_version
    }
    EXTERNAL_RESOURCE_MAPPINGS {
        long id PK
        long publication_id FK
        string source_resource_type
        string source_resource_id
        string external_resource_type
        string external_resource_id
        long parent_mapping_id FK
        string mapping_state
    }
    PUBLICATION_OPERATIONS {
        long id PK
        long publication_id FK
        string operation_id UK
        long sequence
        string operation
        string status
        datetime requested_at
        datetime completed_at
    }
```

`property_id` y `channel_id` tienen una restricción única conjunta. `id` es una clave sustituta para que el historial y los mapeos puedan referenciar la publicación sin duplicar esa clave compuesta. El diagrama es conceptual; no prescribe todavía nombres físicos ni migración EF. La propuesta requiere estas responsabilidades:

### `property_publications`

Una fila identifica la publicación lógica de una propiedad del PMS en un canal. Conserva la intención del PMS y el último estado remoto conocido, que son dimensiones diferentes.

- `desired_state`: estado que se quiere alcanzar (`Published`, `Closed` o `Removed`).
- `observed_state`: último estado remoto confirmado (`Unknown`, `Absent`, `Published`, `Closed` o `Removed`).
- `sync_status`: progreso operacional (`Pending`, `InProgress`, `Succeeded`, `Failed` o `OutcomeUnknown`).
- `desired_version` y `applied_version`: permiten distinguir qué versión de la propiedad se solicita y cuál se confirmó en el destino.
- timestamps para solicitud y última confirmación; el detalle histórico pertenece a `publication_operations`.

Una asociación puede existir aunque todavía no tenga ID externo: ese es el caso normal antes de publicar por primera vez. Por eso, ausencia de mapeo no significa por sí sola que la OTA no esté configurada ni que haya ocurrido un error.

### `external_resource_mappings`

Conserva IDs externos por recurso y canal, no solamente un ID por alojamiento. Separa el tipo/ID fuente PMS del tipo/ID del destino: por ejemplo, una `Unit` del PMS se transforma en un `Listing` de OTA B. `parent_mapping_id` expresa jerarquías cuando el destino las tenga. Para OTA A puede asociar propiedad, unidades y planes tarifarios; para OTA B, una unidad con su anuncio y recursos hijos que la OTA exponga.

Los códigos de tipo y sus reglas de cardinalidad deben definirse por adaptador/canal. Las restricciones únicas deben impedir que el mismo ID externo activo se asigne a dos recursos PMS del mismo canal, sin imponer que todas las OTAs compartan el mismo formato o jerarquía.

Un mapeo eliminado no se borra necesariamente: se marca como histórico/inactivo para preservar la trazabilidad. Si una OTA crea un ID nuevo al volver a publicar, el mapeo anterior se conserva y se crea una nueva generación vigente.

### `publication_operations`

Registra cada comando lógico de ciclo de vida solicitado por usuario: publicar, cerrar, abrir o retirar. Debe guardar un `operation_id` estable para correlacionar, una secuencia creciente dentro de la publicación, el estado deseado solicitado, timestamps y el resultado final conocido/error normalizado. No almacena credenciales ni payloads sensibles. No registra cada intento HTTP: esos intentos pertenecen al almacenamiento operacional de la estrategia y referencian el `operation_id`.

El historial permite explicar cómo se alcanzó el estado actual; no sustituye el estado resumido de `property_publications`.

## Semántica de publicación y retiro

Se distinguen tres conceptos:

1. **Deseado por el PMS:** publicar, mantener cerrado o retirar la publicación.
2. **Observado en la OTA:** último estado confirmado o resultado desconocido.
3. **Acción que admite el canal:** cada OTA define cómo ejecutar cierre, reapertura y retiro.

`Removed` representa el deseo de que la publicación deje de estar disponible en el destino. No implica que todas las OTAs ejecuten un borrado físico. El adaptador del canal resuelve esa intención de acuerdo con las capacidades declaradas:

- una OTA puede retirar físicamente el recurso;
- otra puede implementar el retiro cerrándolo de forma persistente (soft delete);
- otra puede admitir cierre y borrado como operaciones distintas.

La política se declara en el adaptador tipado de cada canal, no como una regla universal del PMS ni como un conjunto ambiguo de flags. Ese adaptador declara explícitamente las operaciones que soporta (`Publish`, `Close`, `Open`, `Remove`) y cómo implementa `Remove`. `observed_state = Removed` significa que se alcanzó la semántica de retiro definida para ese canal; no afirma necesariamente que el proveedor borró físicamente la fila. La acción concreta y su respuesta se conservan en el historial de operaciones. La documentación de cada adaptador especificará si el mapeo externo se conserva, queda inactivo o se reemplaza tras retirar y volver a publicar.

### Transiciones conceptuales

```text
Unknown/Absent -- publicar --> Published
Published      -- cerrar --> Closed
Closed         -- abrir --> Published
Published      -- retirar --> Removed (borrado o soft delete según canal)
Closed         -- retirar --> Removed (borrado o soft delete según canal)
Removed        -- publicar de nuevo --> Published (puede generar nuevos IDs externos)
```

Una solicitud no cambia `observed_state` por sí sola. El PMS registra el comando, actualiza el estado deseado y asigna su secuencia; solo una respuesta concluyente reportada por la estrategia actualiza el resultado final conocido y el estado observado. Timeout después de enviar una solicitud deja el resultado como `OutcomeUnknown`, hasta reconciliar consultando el destino o reintentando con seguridad. Esto evita afirmar falsamente que el recurso fue publicado, cerrado o eliminado. Si llega una respuesta tardía de una secuencia anterior, no debe reemplazar el estado correspondiente a una orden más reciente.

Cerrar y retirar son intenciones distintas. `Closed` conserva una publicación identificada pero no disponible; `Removed` solicita terminar su ciclo activo, aunque el proveedor materialice esa intención mediante borrado o soft delete.

## Contrato de `integrations-core`

`integrations-core` será una biblioteca .NET común de preparación, validación y mapeo. No es un servicio desplegable y no coordina el proceso.

### Responsabilidades

- consultar en modo lectura propiedades y calendarios del PMS;
- obtener la publicación/correspondencias existentes que el caso de uso necesite;
- evaluar si los datos fuente son representables para un destino y una operación;
- construir los modelos de integración/payloads específicos de OTA A y OTA B;
- convertir tipos y dinero con reglas explícitas, sin valores ficticios ni conversiones monetarias imprecisas;
- devolver errores de incompatibilidad identificables y datos suficientes para diagnóstico;
- exponer el estado final esperado para verificar convergencia.

### Fuera de alcance

- persistir o cambiar estado del PMS;
- crear, cerrar, reabrir o borrar recursos en las OTAs;
- generar ni persistir IDs externos;
- publicar/consumir mensajes, hacer llamadas HTTP o decidir reintentos;
- mantener cursores, leases, backoff, estado de ejecución o resultados de cada estrategia.

Las estrategias son responsables de ejecutar operaciones, persistir sus transiciones y actualizar el PMS mediante sus casos de uso/repositorios. La biblioteca puede leer la relación y preparar la solicitud, pero no es dueña del ciclo de vida persistido.

## Operaciones y comparabilidad

Se documentan dos operaciones iniciales. Se recomienda implementarlas en este orden:

### 1. Publicar o actualizar datos de una casa

Transforma una propiedad PMS a la representación externa de cada destino. La comparación se limita a propiedades que ambos adaptadores declaren representables según reglas documentadas: una unidad alquilable con inventario total igual a uno y un plan tarifario aplicable. Si faltan datos o hay ambigüedad, se informa incompatibilidad; no se eligen entidades silenciosamente ni se inventan valores.

Los campos que integran el estado comparable deben enumerarse por operación y por OTA. Diferencias propias de los contratos se documentan como proyecciones: se compara el significado común y el estado externo esperado, no igualdad de payloads.

### 2. Sincronizar calendario de precios y disponibilidad

La equivalencia se define por el estado esperado de cada fecha y plan/unidad seleccionado. OTA A admite enviar precio, inventario o ambos por fecha en una operación; OTA B recibe precios y disponibilidad mediante llamadas independientes sobre intervalos. La estrategia puede agrupar solicitudes de forma distinta, pero el verificador compara el mismo resultado semántico por fecha.

Una operación que actualice ambas dimensiones puede tener éxito parcial en OTA B. El resultado debe conservar el éxito/fallo de precios y disponibilidad por separado, sin reportar éxito global hasta que se cumpla la condición de finalización acordada.

### Secuencias de cambios

Para que una estrategia sepa qué versión procesó y pueda descartar resultados antiguos, cada flujo tiene orden explícito:

- `property_changes`: versiones de los datos descriptivos de la propiedad;
- `calendar_changes`: versiones/secuencia de cambios de precios y disponibilidad por unidad, plan y fecha; tiene secuencia propia porque el calendario cambia con otra frecuencia y volumen;
- `publication_operations`: órdenes por propiedad y canal de publicar, cerrar, abrir o retirar.

La secuencia de operaciones de publicación es por publicación (propiedad + canal), no un orden global que mezcle todas las OTAs. Los cursores globales existentes de `property_changes` no se reutilizan para ordenar operaciones de ciclo de vida ni calendario.

## Reglas iniciales de validación

- No tratar la ausencia de calendario como disponibilidad abierta.
- No inferir IDs de OTA desde IDs del dataset o del PMS.
- No elegir silenciosamente un plan tarifario cuando existen varios candidatos.
- No descartar datos no representables sin informarlo.
- Diferenciar datos opcionales ausentes de datos requeridos ausentes.
- Para importes, usar decimal y las reglas de precisión/moneda del destino; OTA B expresa dinero en unidades menores y rechaza precisión incompatible.
- Producir razones de incompatibilidad estables (código y contexto) para que las ejecuciones puedan contabilizarlas.
- Mantener constantes la versión de `integrations-core`, reglas de mapeo y estado inicial durante una comparación.

## Flujo previsto por estrategia

1. Recibe o descubre una propiedad y su versión deseada.
2. Lee el estado fuente y la publicación/correspondencias desde el PMS.
3. Llama a `integrations-core` para validar elegibilidad y construir la integración externa.
4. Persiste `InProgress` y ejecuta las operaciones remotas mediante el adaptador HTTP correspondiente.
5. Registra cada resultado. Ante timeout, conserva resultado desconocido en vez de asumir fallo o éxito.
6. Actualiza el estado observado y los mapeos externos en el PMS solo con información confirmada.
7. Verifica convergencia contra el estado esperado.

El orden, la forma de recuperar el trabajo y la persistencia operacional de estos pasos varían por estrategia; no se comparten por medio de la biblioteca.

## Decisiones acordadas

- `integrations-core` será biblioteca compartida para consultas de lectura, validación y mapeo.
- La correspondencia de IDs externos debe persistir en el modelo relacional del PMS y admitir múltiples destinos futuros y múltiples tipos de recursos por alojamiento.
- La relación debe admitir varios recursos externos por propiedad publicada, para cubrir jerarquías distintas entre OTAs.
- El modelo distinguirá deseo de negocio, estado remoto observado y progreso de sincronización.
- Publicar, cerrar, reabrir y retirar son operaciones diferentes; cada canal declara cómo materializa el retiro (borrado físico, soft delete u otra semántica documentada).
- Las estrategias ejecutan operaciones remotas y poseen su coordinación y recuperación.
- Se documentan publicación/actualización de propiedad y sincronización de calendario como operaciones iniciales; el calendario tendrá éxito parcial por dimensión cuando el destino opere precios y disponibilidad de forma independiente.
- Incompatibilidades se reportan explícitamente; no hay valores inventados, selección silenciosa ni pérdida inadvertida de datos.
- Cada operación solicitada se registra en el PMS con un identificador; las estrategias registran los intentos técnicos y los relacionan con ese identificador.
- Los cambios de contenido permanecen en `property_changes`; las órdenes de publicación tienen su propio historial/secuencia para ordenar operaciones por propiedad y canal.
- Precios/disponibilidad tienen secuencia de cambios de calendario propia; no se tratan como órdenes de publicar/cerrar/abrir/retirar.
- Academic PMS v1 es la línea base documentada; Academic PMS v2 es el modelo relacional objetivo que debe implementarse mediante migraciones antes de integrar las estrategias con las OTAs.
- Para el conjunto comparable inicial se seleccionan propiedades con una unidad física (inventario uno) y un plan aplicable, pero el modelo PMS soportará cardinalidades más amplias.
- Los datos experimentales faltantes del dataset se generan o cargan de forma controlada, con procedencia y semillas/reglas documentadas.

## Secuencia de implementación técnica

Las decisiones de alcance del modelo objetivo están definidas. La secuencia de implementación es:

1. diseñar tablas, relaciones, restricciones y migraciones del PMS para el modelo descrito;
2. evolucionar los contratos y endpoints del PMS para crear/consultar los nuevos datos y solicitar operaciones de publicación;
3. adaptar importadores y datos de experimento para poblar esos campos con procedencia conocida;
4. fijar las reglas/capacidades tipadas de cada adaptador OTA y el contrato de resultados de `integrations-core`;
5. implementar la biblioteca sobre el modelo fuente ya ampliado y luego conectar las estrategias.

La migración v1→v2 debe preservar los datos existentes con reglas explícitas. `properties.price` puede convertirse en la tarifa base de un plan inicial asociado a una unidad; `calendar_days` puede convertirse en inventario de esa unidad. La selección de propiedades para comparación debe verificar que estas reglas sean válidas para cada registro. Los datos que no puedan derivarse se completarán con fixtures experimentales trazables o quedarán no configurados y serán rechazados por validación; no se asignarán valores no sustentados para satisfacer el contrato de una OTA.
