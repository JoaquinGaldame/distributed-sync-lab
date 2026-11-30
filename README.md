# Distributed Sync Lab

Laboratorio experimental distribuido desarrollado como parte del Trabajo Final de Investigación de la carrera **Licenciatura en Ciencias de la Computación** de la Facultad de Ciencias Exactas, Físicas y Naturales de la Universidad Nacional de San Juan.

**Autor:** Joaquín Antonio Galdame

## Investigación

El laboratorio forma parte del trabajo:

**“Mecanismo de sincronización confiable de datos con servicios externos para una PyME de desarrollo de software de la provincia de San Juan”.**

El problema, la pregunta y los objetivos de la investigación ya están aprobados. El laboratorio constituye el entorno experimental para comparar estrategias arquitectónicas y fundamentar el diseño y la evaluación del mecanismo propuesto.

La investigación estudia la sincronización entre sistemas internos y múltiples servicios externos independientes, considerando:

* fallos parciales;
* reintentos y operaciones duplicadas;
* procesamiento de actualizaciones fuera de orden;
* restricciones de consumo y rate limiting;
* diferencias temporales entre el estado interno y el estado externo;
* escalabilidad, extensibilidad y facilidad de adopción en una PyME.

## Antecedente laboral

La investigación surge de la evolución del sistema RBS (Rental Booking System):

* **Legacy:** una Console App se ejecutaba cada medianoche y sincronizaba los alojamientos mediante procesamiento batch completo para todas las OTAs.
* **Migración actual:** el sistema fuente emite un pedido mediante SQS. Un Worker coordina la sincronización; para OTAs complejas se comunica por HTTP con servicios especializados y para OTAs simples realiza la integración dentro del propio Worker.
* **Alternativa a investigar:** una arquitectura orientada a eventos con comunicación asíncrona, cuya conveniencia debe establecerse mediante evidencia experimental.

Este antecedente orienta el diseño del laboratorio. No se presupone que la alternativa por eventos sea superior ni que toda OTA requiera un servicio especializado.

## Estrategias estudiadas

Se compararán tres implementaciones con coordinación y estado de sincronización propios, que compartirán únicamente la lógica de integración definida en `integrations-core`:

| Estrategia | Organización experimental |
| --- | --- |
| [E1 · Batch centralizado](./apps/main-worker/batch/README.md) | Un proceso programado consulta PostgreSQL y sincroniza los alojamientos por lotes directamente con las OTA. |
| [E2 · Worker Orchestration](./apps/main-worker/worker-orchestration/README.md) | RabbitMQ recibe pedidos posteriores al commit. El Main Worker los consume, lee el PMS y coordina por HTTP síncrono dos servicios especializados. |
| [E3 · Event Driven](./apps/main-worker/event-driven/README.md) | El Main Worker lee el PMS y publica en Apache Kafka un evento por alojamiento. Cada servicio OTA consume y confirma su progreso en un grupo propio. |

`apps/main-worker/` agrupará las tres arquitecturas y el proyecto dependencia `integrations-core`. Esta organización no implica un ejecutable único ni un proceso común: cada arquitectura mantiene sus propios límites de ejecución.

Cada implementación tendrá sus propios proyectos ejecutables, configuración, coordinación, procedimientos de recuperación y estado de procesamiento. Las tres podrán referenciar `integrations-core` para reutilizar consultas a la fuente SQL, tipos de contratos, objetos de integración y builders de payloads. Los reintentos, la mensajería, el ordenamiento del trabajo, la programación del batch y el seguimiento de resultados pertenecerán a cada arquitectura.

Los servicios especializados y consumidores que una arquitectura requiera se ubicarán dentro de su carpeta. Podrán ejecutarse como procesos separados: su ubicación en el repositorio no determina su límite de ejecución. La arquitectura batch no incorporará un servicio intermedio por obligación de las otras variantes.

Se ejecutará una estrategia por experimento, con cargas equivalentes y condiciones controladas. La comparación comprende arquitecturas completas; las diferencias de rendimiento no se atribuirán automáticamente a un único protocolo o componente.

## Sistema fuente: Academic PMS

`academic-pms` representa el sistema interno que conserva el estado de los alojamientos. No ejecuta estrategias de sincronización, no traduce datos a contratos de OTAs y no controla los reintentos ni los resultados externos.

### Base SQL fuente compartida

El Academic PMS y los componentes del Worker que preparan datos consultarán **la misma base PostgreSQL y las mismas tablas fuente**. El PMS escribe el estado de negocio; batch, orquestación y eventos leen directamente esa fuente de verdad mediante `integrations-core`. No se creará una copia de los alojamientos para cada estrategia ni se exigirá consultar una API del PMS para obtener los datos fuente.

Compartir la base fuente no significa compartir una conexión en memoria, credenciales idénticas ni el estado de sincronización. Cada proceso tendrá su propia conexión y configuración. El acceso del Worker a las tablas de negocio será de lectura; sus intentos, resultados, posiciones de consumo y otros estados de ejecución se conservarán en persistencia propia de cada arquitectura, sin modificar el estado fuente para registrar resultados externos.

El instrumento experimental aplica las mutaciones sobre una copia restaurable. E1 descubre el estado confirmado mediante barrido periódico. E2 y E3 reciben activaciones después del commit. La frontera de fallos y la semántica de lectura se fijan en el [alcance experimental](./docs/design/alcance-experimental.md).

En E2, RabbitMQ sustituye experimentalmente a Amazon SQS como entrada asíncrona del Worker. E3 usa Apache Kafka en modo KRaft como registro de eventos.

## Dataset experimental

La entrada experimental proviene de **Inside Airbnb**. El importador del Academic PMS conserva **27.890 propiedades** del snapshot seleccionado.

Inside Airbnb aporta registros de alojamientos para construir el estado inicial y las cargas experimentales. No representa el contrato de una API de Airbnb ni constituye un simulador de esa plataforma.

El PMS importa el calendario observado y prepara recursos y tarifas sintéticos con procedencia registrada. Los simuladores comienzan con sus propios catálogos y sin alojamientos importados. Las estrategias publican la muestra, conservan las correspondencias y sincronizan contenido, precio, disponibilidad y ciclo de publicación. Los escenarios de calendario seleccionan alojamientos con cobertura completa en la ventana configurada.

### Procedencia y reproducibilidad

El dataset original no se almacena directamente en este repositorio. Para cada conjunto de datos utilizado se documentarán:

* fuente y snapshot o fecha de publicación;
* archivo y hash criptográfico;
* cantidad de registros y reglas de selección;
* transformaciones y atributos utilizados;
* datos adicionales generados, reglas y semillas;
* estado inicial y secuencia de cambios aplicada.

La generación de IDs, marcas temporales y otros valores variables se controlará o registrará según el diseño experimental. No se asumirá que repetir una importación produce automáticamente valores idénticos para todos los campos.

## Destinos externos simulados

[OTA A](./docs/apps/ota-a-simulator/guide.md) y [OTA B](./docs/apps/ota-b-simulator/README.md) son simuladores independientes con APIs y bases propias. A admite precio e inventario juntos en una escritura de días. B separa precio y disponibilidad en dos escrituras de intervalos. Las tres estrategias usarán los mismos contratos externos y la misma configuración experimental.

No se utilizará documentación privada de Airbnb para construir ni publicar estos destinos. OTA B no se presentará como una reproducción de Airbnb. Los nombres neutrales no sustituyen la documentación de las fuentes utilizadas ni autorizan la divulgación de información privada.

Los simuladores representan sistemas ajenos. Reciben y validan solicitudes en su contrato externo, mantienen su propio estado y emiten respuestas. La conversión desde las tablas fuente a los contratos externos se implementará en los builders y tipos de `integrations-core`, utilizados por las arquitecturas según sus responsabilidades. Los servicios especializados, cuando existan, ejecutarán la integración que les corresponda. Los simuladores no consultarán la base fuente ni incorporarán esa conversión.

Los IDs internos y externos son distintos. Su correspondencia se definirá y mantendrá explícitamente; un ID del dataset no se considerará automáticamente un ID válido de una OTA.

Se seleccionarán los comportamientos necesarios para las operaciones estudiadas, entre ellos:

* actualizaciones completas o parciales;
* validaciones y rechazos de solicitudes;
* límites de consumo;
* demoras, timeouts y resultados desconocidos;
* fallos parciales;
* solicitudes duplicadas y actualizaciones fuera de orden;
* procesamiento diferido y consistencia eventual, cuando corresponda al modelo elegido.

Se distinguirán las reglas respaldadas por documentación pública de los comportamientos y fallos introducidos como condiciones experimentales. No se afirmará que los simuladores reproducen internamente plataformas comerciales completas.

## Principios experimentales

La coordinación y el estado de ejecución de cada estrategia estarán aislados; la lógica de integración de `integrations-core` será una dependencia controlada común. El entorno de comparación mantendrá:

* misma base SQL fuente compartida con el PMS durante cada ejecución, restablecida al mismo estado inicial para cada estrategia, y misma carga de cambios;
* mismos contratos, correspondencias de IDs y estados iniciales externos;
* operaciones de sincronización semánticamente equivalentes, aunque sus solicitudes puedan agruparse de manera diferente;
* mismos escenarios de fallo y reglas de aplicación documentadas;
* configuración de recursos y versiones registradas;
* persistencia propia del estado de sincronización de cada arquitectura, separada de las tablas fuente, y restablecimiento entre ejecuciones;
* misma versión de `integrations-core` para las estrategias comparadas;
* criterios uniformes de medición e identificación de experimentos y operaciones;
* resultados exportables en JSON y CSV.

El Experiment Runner y los simuladores forman parte del entorno experimental. `integrations-core` es una dependencia ejecutable común del sistema bajo prueba, cuyo alcance y versión se documentarán. Así se mantiene equivalente la preparación de los datos externos y se comparan las decisiones de coordinación, comunicación y recuperación de cada arquitectura.

La consistencia se evaluará según la operación seleccionada: el estado externo esperado puede ser una proyección o transformación del estado interno, no una copia idéntica del registro del PMS.

Antes de comparar resultados se comprobará que cada implementación ejecuta correctamente la operación acordada sin fallos inyectados. Se documentarán diferencias de implementación y limitaciones que puedan afectar la interpretación, incluyendo el acceso compartido a la fuente SQL y su posible papel como cuello de botella. Compartir `integrations-core` no impide la comparación, pero las conclusiones deberán indicar que esa lógica se mantuvo constante.

Los recursos disponibles y el esfuerzo de implementación, operación y mantenimiento se registrarán para analizar la viabilidad de adopción por una PyME. Las conclusiones se limitarán a las operaciones, cargas y condiciones evaluadas.

## Tecnologías principales

La [consola local del laboratorio](./docs/apps/lab-console/README.md) permite inspeccionar el PMS y los simuladores OTA desde el navegador. Puede compilarse y probarse de forma aislada o arrancarse con el perfil `console` de Docker Compose.

* .NET 10 para el PMS académico y las estrategias;
* JSON Schema para especificaciones de comunicación independientes del lenguaje;
* PostgreSQL para persistencia;
* RabbitMQ para los pedidos de E2 y Apache Kafka para los eventos de E3;
* Docker y Docker Compose;
* Kubernetes / Minikube;
* Toxiproxy para condiciones de comunicación controladas;
* Prometheus y Grafana para observabilidad.

Cada proyecto mantiene sus propias dependencias, configuración y comandos de compilación y ejecución.

Minikube permitirá ejecutar componentes separados. Las condiciones de red se configurarán explícitamente; desplegar en Kubernetes no reproduce por sí solo una red de producción.

Durante las ejecuciones experimentales oficiales se congelarán las versiones relevantes del entorno.

## Contratos de comunicación

Las especificaciones de entrada y de comunicación comunes al entorno se documentarán mediante esquemas JSON y ejemplos en [`packages/contracts`](./packages/contracts/README.md), cuando corresponda al formato elegido. Los contratos XML u otros formatos externos tendrán su propia especificación.

La campaña reutiliza los contratos HTTP actuales y los modelos compatibles de `apps/main-worker/integrations-core/`. Los dos esquemas v1 de `packages/contracts` quedan como referencia histórica. Los mensajes y estados internos se definen en su estrategia.

### Proyecto dependencia: integrations-core

`integrations-core` es una biblioteca del laboratorio. Contiene los siguientes elementos:

* acceso de lectura a las tablas SQL fuente y consultas necesarias para preparar datos;
* tipos de contratos y objetos de integración de OTA A y B;
* builders y reglas de transformación de datos fuente a payloads externos;
* validaciones y conversiones necesarias para esas operaciones.

No será un servicio desplegable ni ejecutará estrategias. Los clientes HTTP, publicaciones y consumos de mensajes, políticas de reintento, deduplicación del procesamiento, temporizadores y registro de resultados se implementarán en los componentes propios de cada arquitectura.

El proyecto será código propio del laboratorio; no incorporará código ni documentación privada de las dependencias empresariales. Podrá reutilizarse en el mecanismo final y se versionará como parte de cada experimento. Su referencia directa presupone consumidores compatibles con el proyecto .NET; la tecnología y el framework concreto de esos consumidores se fijarán al implementarlos.

## Estructura prevista

```text
distributed-sync-lab/
├── apps/
│   ├── academic-pms/
│   ├── main-worker/
│   │   ├── batch/
│   │   ├── worker-orchestration/
│   │   ├── event-driven/
│   │   └── integrations-core/
│   ├── ota-a-simulator/
│   ├── ota-b-simulator/
│   └── experiment-runner/
├── packages/
│   └── contracts/
│       ├── schemas/
│       └── examples/
├── data/
│   ├── raw/
│   └── generated/
├── infrastructure/
│   ├── compose/
│   └── kubernetes/
├── experiments/
│   ├── scenarios/
│   ├── workloads/
│   └── seeds/
├── analysis/
├── results/
└── docs/
```

E1 ejecuta un único proceso. E2 y E3 ejecutan un Main Worker y dos servicios especializados, con responsabilidades y brokers propios.

## Estado y próximos pasos

### Construido

* Academic PMS en .NET 10 con importadores de propiedades y calendario de Inside Airbnb.
* Simuladores OTA A y OTA B, bases independientes y consola del laboratorio.
* Lecturas, proyecciones y verificadores de ambas OTA en `integrations-core`.
* [E1 Batch centralizado](./apps/main-worker/batch/README.md) con alta masiva, reconciliación de contenido y calendario, ciclo de publicación y recuperación mediante JSONL.
* [E2 Worker Orchestration](./apps/main-worker/worker-orchestration/README.md) con recepción de pedidos en RabbitMQ y coordinación por HTTP síncrono.
* [E3 Event Driven](./apps/main-worker/event-driven/README.md) con eventos en Kafka y consumo independiente por OTA.
* [Experiment Runner](./apps/experiment-runner/README.md) para restaurar la línea base, programar la carga y los fallos, verificar el estado externo y exportar métricas por corrida.

La [especificación canónica](./docs/design/alcance-experimental.md) fija las operaciones, los criterios de evaluación y el procedimiento manual desde OTA vacías.

## Uso académico

Este repositorio fue desarrollado con fines académicos y de investigación.

Puede ser consultado, citado, estudiado, modificado y redistribuido para actividades académicas, educativas y de investigación no comerciales, respetando los términos establecidos en el archivo `LICENSE`.

Los datasets y componentes de terceros mantienen sus propias condiciones de utilización y no quedan relicenciados por este proyecto.

## Citación

Si este laboratorio, su código, documentación o diseño experimental son utilizados como parte de un trabajo académico, se solicita citar al autor y al Trabajo Final de Investigación asociado.

La referencia bibliográfica definitiva deberá actualizarse cuando el Trabajo Final de Investigación sea publicado formalmente.

## Licencia

Uso académico y no comercial.

Consulte [`LICENSE`](./LICENSE) para conocer los términos completos.
