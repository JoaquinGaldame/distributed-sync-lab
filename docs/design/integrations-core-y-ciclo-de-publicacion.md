# Diseño técnico de integrations-core y ciclo de publicación

## Propósito experimental

El [alcance experimental](alcance-experimental.md) comprende el alta inicial en OTA vacías, contenido, calendario y ciclo de publicación. Este documento describe las proyecciones y las identidades.

La biblioteca comparte la selección de datos, las reglas de proyección y los criterios de verificación para las estrategias batch, orquestación HTTP y eventos. Cada estrategia usa la misma versión de la biblioteca y la misma configuración del escenario. Así se pueden atribuir las diferencias del experimento a la forma de coordinar el trabajo, observar fallos y recuperar operaciones.

## Modelo fuente de Academic PMS

La [línea base v1](../database/academic-pms/v1/README.md) contiene `properties`, `property_changes`, `calendar_days`, `channels` y `publications`. La [ampliación v2](../database/academic-pms/v2/README.md) agrega recursos reservables, tarifas propias, reservas, mantenimientos, procedencia experimental, cambios operativos y comandos de publicación. La lectura del escenario usa las tablas v2 definidas en el modelo EF del PMS y requiere que existan en la base de trabajo.

- `properties` provee el estado descriptivo actual y su versión. Para una versión solicitada se consulta `property_changes` por propiedad y versión, incluida su secuencia y su identificador de evento. Si esa instantánea falta, se devuelve `content_version_not_found`.
- `property_resources` provee los recursos activos y reservables. La muestra inicial admite exactamente uno por alojamiento. Esta cardinalidad pertenece al experimento.
- `pms_rates` provee los importes, moneda y vigencia de las tarifas operativas del PMS. El criterio de elegibilidad para contenido y escrituras de precio exige una tarifa positiva aplicable por noche y una sola moneda para el intervalo. Una tarifa del alojamiento y otra del recurso que coincidan en una fecha se consideran ambiguas.
- `calendar_days` provee la disponibilidad observada por alojamiento. Dada la muestra de un único recurso, se proyecta al recurso reservable. Las reservas y los mantenimientos pertenecen al PMS. Su efecto en el calendario comparado requiere definir un escenario con reglas de estados y precedencia.
- `channels` y `publications` proveen la configuración del canal, la intención de publicación y la referencia externa principal. `publication_operations` conserva el comando, la secuencia, el resultado y el estado externo observado reportado.

La lectura combinada de calendario usa una transacción PostgreSQL de solo lectura con aislamiento `REPEATABLE READ` para las dos publicaciones y sus datos fuente compartidos. Cuando se pide una versión histórica en una lectura individual, la fecha lógica de esa instantánea aplica al contenido de la propiedad. Recursos, tarifas, calendario y configuración se leen del estado visible al comienzo de la consulta. La secuencia de `operational_changes` identifica cambios del PMS y no alcanza para reconstruir un calendario histórico.

## Matriz de contenido

| Origen y campo | OTA A | OTA B | Regla si falta o es incompatible | Comprobación |
|---|---|---|---|---|
| `properties.name` o nombre de la instantánea | `property.name` | `listing.title` | Nombre no vacío de hasta 200 caracteres; se recortan los espacios de los extremos en ambos destinos | Consultar detalle y comparar nombre o título |
| Nombre y clave del recurso PMS | `unit.name` y código de correlación, inventario total 1 | Un anuncio representa el único recurso | Exigir un recurso activo y reservable; A exige nombre de unidad válido | Consultar unidad en A y anuncio en B |
| `room_type` | El perfil resuelve los tipos de propiedad y unidad para A | `rentalModeCode` mediante correspondencia explícita | B devuelve `unsupported_room_type` si falta la correspondencia | Consultar tipos registrados y modalidad |
| `neighbourhood`, latitud y longitud | `PUT /properties/{id}/location` | `PUT /listings/{id}/location` | Barrio opcional; ambas coordenadas o ninguna. La pareja válida se redondea a seis decimales con redondeo al par | Consultar ubicación de ambos destinos |
| `minimum_nights` | `minimumNights` del plan asociado a la unidad | `minNights` en `booking-rules` | Entero positivo | Consultar plan en A y reglas en B |
| Moneda de `pms_rates` | `currencyId` resuelto contra el catálogo A | `currencyCode` del anuncio | Una moneda con correspondencia en cada catálogo | Confirmar moneda remota con el detalle, también antes de escribir precios sobre un recurso existente |
| País, ciudad, zona horaria, capacidad y máximo de noches | Propiedad, ubicación, unidad y plan | Anuncio, ubicación y reglas | El llamador aporta un perfil explícito del escenario. El máximo de noches y la región son opcionales | Consultar los campos que representa cada destino |
| Idioma, categoría/tipos, política de cancelación y nombre de plan | IDs del catálogo A y nombre del plan | Códigos del catálogo B; el anuncio carece de plan independiente | El llamador resuelve catálogos y fija deliberadamente las políticas equivalentes del escenario | Verificar IDs/códigos y política asociada |

El plan de OTA A es una representación comercial del destino. Su identidad se asocia al recurso PMS durante el experimento y sigue siendo válida cuando cambia el importe o vence una fila de `pms_rates`. El precio importado en `properties.price` conserva su significado de dato de origen. Las tarifas diarias se escriben mediante la operación de calendario. Se dejan fuera de la proyección inicial los contactos, las descripciones, los servicios, los cargos y la distribución interna.

## Matriz de calendario

El intervalo es inclusivo desde `From` y exclusivo hasta `Until`, con entre 1 y 730 noches. La primera campaña exige cobertura de ambas dimensiones y tarifas en ARS. Sobre una muestra elegible se puede preparar una dimensión individual o ambas.

| Dimensión | Regla fuente | OTA A | OTA B | Verificación |
|---|---|---|---|---|
| Precio | Una tarifa vigente de `pms_rates`; se informa ausencia o superposición por fecha | `POST /availability/sync` con precio decimal de hasta dos decimales | `PUT /listings/{id}/prices`, con importes enteros en unidades menores y conversión exacta | Comparar el precio por fecha; B debe informar `OVERRIDE` |
| Disponible | `calendar_days.is_available = true` | `available_units=1`, `closed=0` | `OPEN` | Comparar fecha, inventario y estado en A, y fecha y estado en B |
| No disponible | `calendar_days.is_available = false` | `available_units=0`, `closed=1` | `BLOCKED` | Comparar ambos estados por fecha. La observación no identifica la causa del bloqueo |
| Sin observación | Falta la fila de la fecha | Rechazar la preparación | Rechazar la preparación | Informar `missing_availability` con la fecha afectada |

OTA A agrupa precio y disponibilidad en una escritura cuando corresponde y consulta con `POST /availability/list`. OTA B separa sus escrituras y consulta con `GET /listings/{id}/calendar`. Cada dimensión tiene su propio criterio de comprobación. Se puede verificar el precio aplicado por OTA B aun cuando la escritura de disponibilidad haya fallado. La estrategia conserva ambos resultados y puede recuperar la dimensión pendiente sin repetir la exitosa.

## Ciclo de publicación e identidades

| Intención | OTA A | OTA B | Resultado esperado |
|---|---|---|---|
| Publicar | Alta o actualización de propiedad activa, ubicación, unidad y plan | Alta o actualización del anuncio `LIVE`, ubicación y reglas | Detalles conformes a las proyecciones de contenido |
| Actualizar contenido | Conserva el estado observado de la propiedad | Conserva el estado observado del anuncio | Detalles actualizados y estado previo preservado |
| Cerrar | `PUT` del detalle general con estado `inactive` | `PUT` del detalle general con estado `HIDDEN` | El ID se conserva; el detalle muestra el estado de cierre |
| Abrir | `PUT` del detalle general con estado `active` | `PUT` del detalle general con estado `LIVE` | El mismo ID vuelve a figurar publicado |
| Retirar | `DELETE /properties/{id}` | `DELETE /listings/{id}` | Borrado físico. Consultar el mismo ID devuelve 404 |

Cerrar y abrir operan sobre el estado general de publicación. Los calendarios mantienen su semántica independiente. Una futura OTA puede usar borrado lógico para el retiro. El contrato de capacidades distingue los dos modos.

Cada clave de correspondencia contiene la propiedad, el canal, el tipo de recurso y su clave estable en el PMS. OTA A genera IDs numéricos para propiedad, unidad y plan. OTA B genera un UUID para el anuncio. La biblioteca utiliza la referencia principal de `publications.external_property_id` y acepta correspondencias adicionales aportadas por quien llama. Las respuestas de creación devuelven `data.id`, que la biblioteca convierte en una correspondencia tipada. Los códigos de correlación que se envían en A son claves controladas por el cliente y tienen un propósito distinto del ID remoto.

El PMS conserva la referencia principal al completar un comando vigente con éxito verificado. Los resultados de comandos superados quedan en el historial y el retiro vigente limpia la referencia principal. La estrategia persiste las referencias secundarias. E1 usa su propio JSONL y conserva los datos del retiro para reconciliar la identidad antes de una republicación.

OTA A permite recuperar un alta ambigua por el código externo único expuesto en las colecciones. En B, `POST /listings` admite `Idempotency-Key` como UUID para recuperar la identidad de un anuncio existente al repetir el alta. E1 guarda la clave antes del envío y consulta por UUID al recuperar.

El retiro físico en B elimina el anuncio y con él la deduplicación por esa clave. La comprobación final de convergencia requiere que hayan terminado las solicitudes tardías.

## Responsabilidad de las estrategias

La biblioteca entrega solicitudes HTTP declarativas, IDs pendientes, errores de preparación, requisitos de verificación y estado esperado. La estrategia consulta la fuente en modo de solo lectura, usa la API del PMS para comandos y resultados y ejecuta las solicitudes de las OTA. La persistencia de identidades secundarias, los cursores y la recuperación pertenecen a las estrategias.

En [E2](../../apps/main-worker/worker-orchestration/README.md), el Main Worker lee una instantánea conjunta, coordina por HTTP y conserva el progreso y el historial en su JSONL. OTA A Service y OTA B Service reciben los datos por canal y usan los adaptadores de la biblioteca para ejecutar y verificar las operaciones contra sus respectivos simuladores. El orquestador conserva los resultados por destino y reanuda las activaciones pendientes a pedido.

En [E3](../../apps/main-worker/event-driven/README.md), el Main Worker conserva la instantánea y el despacho confirmado por destino. Cada consumidor usa su adaptador, verifica la vigencia del comando mediante la API del PMS y conserva en su JSONL las identidades, los intentos y el resultado antes de confirmar el mensaje. Los dos destinos pueden avanzar de forma independiente.

El [README de la biblioteca](../../apps/main-worker/integrations-core/README.md) define el uso, el manejo de IDs por etapas y los casos de validación para conectar las estrategias.
