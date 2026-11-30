# Diseño técnico de integrations-core y ciclo de publicación

## Propósito experimental

El [alcance experimental de la primera campaña](alcance-experimental.md) fija el calendario, las publicaciones iniciales y el criterio de convergencia. Este documento conserva las matrices técnicas de proyección y el diseño del ciclo de publicación.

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

Para la campaña de calendario, el PMS conserva el ID principal y el fixture aporta los IDs de unidad y plan de OTA A. Las correspondencias se verifican antes de comenzar. La persistencia de referencias secundarias para el ciclo dinámico queda fuera de la campaña.

En el ciclo dinámico, una respuesta tardía puede asignar `ExternalPropertyId` antes de que el servicio compruebe la secuencia vigente. Integrar ese ciclo requeriría proteger la identidad vigente, conservar los resultados anteriores en el historial e invalidar las correspondencias activas tras verificar un retiro físico.

El diseño relacional de esa ampliación debe conservar la relación por propiedad y canal. Cada identidad activa debe ser única en el ámbito que defina el destino, considerando el tipo de recurso y el padre si el identificador está limitado a una jerarquía. Cuando una republicación genera otro ID, la identidad anterior queda en el historial y la nueva pasa a ser la vigente. La intención del PMS, la última observación confirmada y el progreso de la estrategia se mantienen como conceptos distintos. Una entrega que agote el tiempo de espera puede haber surtido efecto y se registra como resultado desconocido hasta reconciliarla.

## Responsabilidad de las estrategias

La biblioteca entrega solicitudes HTTP declarativas, IDs pendientes, errores de preparación, requisitos de verificación y estado esperado. La estrategia lee o recibe su trabajo, consulta la fuente, ejecuta la entrega y registra intentos, tiempos, reintentos y resultados por dimensión. En la campaña, su acceso al PMS es de solo lectura y la interacción con las OTA se realiza por HTTP. Los cursores y la recuperación pertenecen a cada estrategia.

El [README de la biblioteca](../../apps/main-worker/integrations-core/README.md) define el uso, el manejo de IDs por etapas y los casos de validación para conectar las estrategias.
