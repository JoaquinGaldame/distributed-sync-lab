# EXP-01 — Publicación inicial masiva

**Estado:** campaña ejecutada y analizada; cierre operativo descriptivo (9 corridas analizadas).

**Fecha de ejecución:** 13 de diciembre de 2026 (UTC y hora local argentina).

**Alcance:** publicación inicial bajo condiciones controladas, sin inyección de fallos. Los resultados se circunscriben a las implementaciones, muestras y entorno de laboratorio registrados.

## 1. Objetivo y pregunta experimental

Comparar las implementaciones E1 (Batch), E2 (Worker Orchestration con RabbitMQ) y E3 (Event Driven con Kafka) al publicar alojamientos inicialmente no publicados desde Academic PMS hacia OTA A y OTA B. Se estudia la convergencia del estado, el rendimiento observado, el número de solicitudes HTTP externas y la ausencia de duplicados finales, sin fallos inyectados.

¿Qué comportamiento presentan las tres implementaciones al aumentar la muestra de 100 a 500 y 1.000 alojamientos, manteniendo los datos, los perfiles y la configuración efectiva del experimento?

El experimento contribuye a la comparación experimental del Objetivo 2 del trabajo final. No evalúa por sí solo recuperación ante fallos, escalado horizontal, ni el mecanismo propuesto final.

## 2. Configuración y procedimiento

| Variable | Valor |
|---|---|
| Estrategias | E1 Batch, E2 RabbitMQ, E3 Kafka |
| Tamaños N | 100, 500, 1000 |
| Ejecuciones realizadas | 9 consideradas para el análisis: una por estrategia y tamaño de muestra |
| Semilla | `exp-01-publicacion-2026` |
| Ventana | [2026-07-08, 2026-07-15), siete noches |
| Workload | `publish-only.json`: publish a offset 0 |
| Pace | sequential |
| Plazo máximo de medición | 1800 s |
| Presupuesto de preparación | 900 s |
| Polling configurado | 2 s |
| Intervalo Batch | 10 s |
| Fallos programados | Ninguno (`[]`) |
| Destinos | OTA A y OTA B, inicialmente vacías según el protocolo de restauración del Runner |
| Unidad de trabajo | Un alojamiento en la fase publish, verificado en ambos destinos |
| Unidad de operación | Un alojamiento y un destino (2N operaciones por corrida) |

Se usó el Runner del laboratorio, con proyectos Compose aislados, restauración de tres snapshots y selección determinista. Las fases de preparación quedan fuera de la ventana medida. Las marcas temporales de creación y finalización registradas no se solapan. El orden de ejecución de las corridas consideradas no fue aleatorizado. Los perfiles de integración se mantuvieron iguales. Las ejecuciones se realizaron en el laboratorio con simuladores de OTA; no en los servicios comerciales reales.


### Entorno computacional

| Recurso | Valor documentado |
|---|---|
| Host | Equipo personal Windows; ejecución desde PowerShell y Docker Desktop con contenedores Linux |
| Procesador | AMD Ryzen 5 4600G (6 núcleos físicos, 12 procesadores lógicos) |
| RAM física | 17.040.785.408 bytes (15,87 GiB; equipo de 16 GB nominales) |
| CPU disponible para Docker | 12 procesadores lógicos |
| RAM informada por Docker | 8.255.651.840 bytes (7,69 GiB) |
| Espacio libre en D: | 31.521.021.952 bytes (29,36 GiB) |
| Infraestructura experimental | Docker Compose, PostgreSQL 17, simuladores OTA A/B y servicios de cada estrategia; RabbitMQ en E2 y Kafka en E3 |

Fuente de capacidades: diagnóstico técnico del Runner del 12/12/2026 (`01-diagnostico-runner`). Los datos de RAM y disco corresponden a esa inspección previa, no a mediciones de consumo durante cada corrida. En dicha inspección estaba activo el entorno original (Lab Console, PMS, PostgreSQL y simuladores); no consta su estado en cada ejecución posterior. No se comprobó espacio libre del VHD de Docker ni se registró CPU, memoria, I/O o carga de fondo por corrida. No consta una ejecución en VPS o un servidor dedicado. Los resultados no deben extrapolarse a infraestructura productiva, otros hosts o servicios OTA comerciales.

El HEAD observado el 12/12/2026 fue `b2d89a487a2543adcf50dd6e5a61ecc43e0bb4fa`, con cambios sin confirmar. No se dispone de evidencia que permita identificar esa revisión como la efectivamente ejecutada el 13/12/2026; tampoco se certificaron las imágenes exactas.

## 3. Reproducción

Desde la raíz del repositorio, con Docker Desktop Linux/Compose y SDK .NET 10 disponibles, obtener los tres snapshots originales en `tmp/experiment-seeds/` y los archivos de escenario de esta carpeta. Ejecutar cada comando por separado o secuencialmente; no en paralelo. No restaurar manualmente el entorno original.

```powershell
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n100.json e1
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n100.json e2
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n100.json e3
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n500.json e1
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n500.json e2
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n500.json e3
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n1000.json e1
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n1000.json e2
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-01/exp-01-n1000.json e3
```

Verificar los archivos locales con `Get-FileHash -Algorithm SHA256` antes de comenzar y contrastarlos con los hashes de entrada documentados.

El Runner conserva evidencia en `results/raw/<run-id>/`. Mantener los RAR originales fuera de Git si su tamaño lo requiere y publicar un medio de acceso estable para reproducibilidad y auditoría. Los hashes permiten verificar integridad, no recuperar datos.


## 4. Identificación de corridas y control de entradas

El alcance de este informe comprende una ejecución por combinación de estrategia y tamaño de muestra (nueve en total). Para N100 se utiliza la ejecución de E1 realizada tras detectar una demora inicial atípica; para N500 se utiliza el conjunto de ejecuciones con igualdad de SHA-256 del escenario. Las demás ejecuciones se conservan como evidencia histórica fuera de este análisis. Esta selección es posterior a la ejecución y se documenta por trazabilidad; no se presupone que las corridas excluidas sean inválidas ni se presenta la selección como un protocolo preespecificado.

| N | Estrategia | Run ID | SHA-256 del escenario |
|---:|---|---|---|
| 100 | E1 | `sync-run-7605cf083680427d8ee2bbca038f234a` | `90E81424EC168ADC955D1ACA0CA4B9E2C96C1E05C24EEE1553EF54A45EA0252F` |
| 100 | E2 | `sync-run-7f478cd03bb9412f8a65782bf865ec21` | `90E81424EC168ADC955D1ACA0CA4B9E2C96C1E05C24EEE1553EF54A45EA0252F` |
| 100 | E3 | `sync-run-7f00b28120a44437870604add56552de` | `90E81424EC168ADC955D1ACA0CA4B9E2C96C1E05C24EEE1553EF54A45EA0252F` |
| 500 | E1 | `sync-run-b3c484d2c6424676937850eecd899b02` | `44E76D5D07DFD97ACBAFB06FDDA417FC690E2DA83CC16F169CBB16178D1AC2A6` |
| 500 | E2 | `sync-run-fb18624889f2486d80bc16e33ceaa0e8` | `44E76D5D07DFD97ACBAFB06FDDA417FC690E2DA83CC16F169CBB16178D1AC2A6` |
| 500 | E3 | `sync-run-69abe190aa17489c901692bf8e09c415` | `44E76D5D07DFD97ACBAFB06FDDA417FC690E2DA83CC16F169CBB16178D1AC2A6` |
| 1000 | E1 | `sync-run-cfde8fb9df2b4f3bb68d0c85fdc836a8` | `0A2E67A9A691C962005FDCF0222ABCA6761EF0F67B8747DD2CF1E0997E47F668` |
| 1000 | E2 | `sync-run-5bd234b4abfd4e9983b11e2f0fab5d76` | `0A2E67A9A691C962005FDCF0222ABCA6761EF0F67B8747DD2CF1E0997E47F668` |
| 1000 | E3 | `sync-run-895581129f684f72b07926621de3a7f9` | `0A2E67A9A691C962005FDCF0222ABCA6761EF0F67B8747DD2CF1E0997E47F668` |

Hashes comunes a las nueve corridas analizadas:

| Entrada | SHA-256 |
|---|---|
| workload | `5AB075E244F1278E8CE21FF76F81DBA9138A6773C0B9E14B18BE88B3139A059D` |
| pms | `7E349F03BE371B275AEA0508DE58C881D13BB8B4B7EAD439C19FE35A76AC9246` |
| otaA | `E0654A775E5ABCE24B7F6C81B00B757B39541947AA7F6752C50879FA281383C9` |
| otaB | `B87094A22F1CC9C32A3003316A5742603A9D070F43ED0A4D37BE8C5511DEEA44` |


Según los registros de `run.json`, los objetos de configuración, los canales y la muestra ordenada (alojamiento, recurso y tarifa) coinciden entre estrategias para cada tamaño. Las muestras son anidadas (N100 es prefijo de N500 y N500 es prefijo de N1000); entre tamaños solo cambian `name` y `sampleSize`. Los hashes del workload y los tres snapshots coinciden en las nueve ejecuciones analizadas, al igual que el hash del escenario dentro de cada tamaño. No se inspeccionaron los archivos locales N500/N1000 actuales del checkout del autor; sus hashes deberán verificarse antes de versionarlos.

El campo `dataset` aún contiene un marcador provisional de Inside Airbnb Buenos Aires. Completar la procedencia (fecha, URL, hashes de los archivos originales y transformación a snapshot) en documentación separada, sin modificar las entradas históricas.

## 5. Resultados experimentales

### 5.1. Resultados por estrategia y carga

Los registros muestran estado `completed`, cero errores de recolección, 100 % de unidades confirmadas y verificadas, coincidencia de todos los pares alojamiento-destino en ciclo de vida, contenido, precio y disponibilidad, cero duplicados finales y cero destinos no atribuidos en las nueve corridas de esta tabla. El conjunto analizado reúne 4.800 unidades alojamiento-corrida y 9.600 operaciones por destino verificadas. Son conteos acumulados de ejecuciones independientes, no alojamientos únicos.

Ninguna de las nueve corridas analizadas superó el plazo medido de 1.800 s. Esto no certifica confiabilidad universal ni ausencia de fallos transitorios.

| N | Estrategia | Confirmados | Verificados | Destinos verificados | Ventana (s) | Hasta estable desde t0 (s) | Convergencia (s) | Throughput (aloj./s) | HTTP externo | Escrituras | Duplicados |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | e1 | 100 | 100 | 200 | 53.385 | 51.440 | 46.881 | 1.873 | 2893 | 1100 | 0 |
| 100 | e2 | 100 | 100 | 200 | 59.347 | 57.343 | 52.418 | 1.685 | 3000 | 1300 | 0 |
| 100 | e3 | 100 | 100 | 200 | 51.360 | 49.309 | 44.246 | 1.947 | 3000 | 1300 | 0 |
| 500 | e1 | 500 | 500 | 1000 | 294.226 | 287.478 | 271.696 | 1.699 | 13890 | 5500 | 0 |
| 500 | e2 | 500 | 500 | 1000 | 320.915 | 314.534 | 301.613 | 1.558 | 15000 | 6500 | 0 |
| 500 | e3 | 500 | 500 | 1000 | 269.509 | 262.824 | 247.755 | 1.855 | 15000 | 6500 | 0 |
| 1000 | e1 | 1000 | 1000 | 2000 | 579.212 | 566.381 | 544.564 | 1.726 | 27583 | 11000 | 0 |
| 1000 | e2 | 1000 | 1000 | 2000 | 684.236 | 668.762 | 647.765 | 1.461 | 30000 | 13000 | 0 |
| 1000 | e3 | 1000 | 1000 | 2000 | 512.920 | 499.938 | 473.898 | 1.950 | 30000 | 13000 | 0 |

### 5.2. Latencias por operación y destino

| N | Estrategia | Media (s) | P50 (s) | P95 (s) | P99 (s) | Máxima (s) |
| --- | --- | --- | --- | --- | --- | --- |
| 100 | e1 | 27.200 | 27.393 | 43.114 | 44.895 | 46.879 |
| 100 | e2 | 31.241 | 31.181 | 50.539 | 52.451 | 52.465 |
| 100 | e3 | 25.291 | 25.496 | 40.692 | 42.526 | 44.251 |
| 500 | e1 | 136.651 | 134.737 | 258.606 | 265.187 | 271.725 |
| 500 | e2 | 151.908 | 148.651 | 288.928 | 301.644 | 301.686 |
| 500 | e3 | 119.429 | 117.047 | 226.549 | 241.411 | 247.784 |
| 1000 | e1 | 280.898 | 282.843 | 519.476 | 544.578 | 544.597 |
| 1000 | e2 | 320.646 | 316.337 | 605.259 | 634.413 | 647.784 |
| 1000 | e3 | 228.426 | 221.362 | 435.133 | 473.923 | 473.982 |

### 5.3. Descomposición temporal y entregas nativas

| N | Estrategia | t0 a primera confirmación (s) | Primera a última confirmación (s) | Intentos nativos | Reintentos nativos | Sondeos completos registrados |
| --- | --- | --- | --- | --- | --- | --- |
| 100 | e1 | 1.807 | 2.752 | N/A | N/A | 24 |
| 100 | e2 | 1.896 | 3.028 | 1 | 0 | 26 |
| 100 | e3 | 1.959 | 3.104 | 200 | 0 | 22 |
| 500 | e1 | 3.694 | 12.089 | N/A | N/A | 83 |
| 500 | e2 | 1.647 | 11.273 | 1 | 0 | 91 |
| 500 | e3 | 1.849 | 13.220 | 1000 | 0 | 66 |
| 1000 | e1 | 2.168 | 19.649 | N/A | N/A | 111 |
| 1000 | e2 | 1.601 | 19.396 | 1 | 0 | 120 |
| 1000 | e3 | 1.933 | 24.107 | 2000 | 0 | 81 |

## 6. Definiciones y procesamiento

- Ventana medida: `metrics.observationSeconds`. Tiempo total hasta estado estable: `finalStableAtUtc - workloadStartedAtUtc` (t0).
- Convergencia: `metrics.convergenceSeconds`, desde la última confirmación fuente hasta el inicio del tramo estable final. Este tramo se confirma mediante una observación posterior. No acredita ausencia de actividad futura ni lag cero.
- Cobertura: unidades verificadas / N; en publish una unidad exige los dos destinos. Se contrastó con `finalObservation.targets`.
- Throughput: unidades verificadas / ventana medida. No representa una tasa sostenida de ingreso.
- Latencia por operación: `operations.csv`, columna `latency_seconds`, desde confirmación en PMS hasta primera detección de coincidencia en destino. Media aritmética y percentiles con interpolación lineal sobre las 2N filas por corrida.
- HTTP externo: `externalHttpRequests`; escrituras: `externalWriteRequests`; el resto se deriva por diferencia. Son solicitudes observadas por el proxy de estrategias, no tráfico interno ni del observador. Los intervalos medidos tienen distinta duración. No equivale a volumen en bytes.
- Intentos/reintentos nativos: valores del Runner; E2 activa una entrega por pedido con N alojamientos, E3 registra entregas por alojamiento/destino; sus denominadores son diferentes. E1 no tiene métrica equivalente.
- Duplicados: estado final observado, no todos los duplicados transitorios.

Para el análisis se utilizaron de los nueve RAR los archivos `run.json`, `metrics.json`, `metrics.csv`, `phases.csv`, `operations.csv` y `observations.jsonl`. El CSV consolidado `EXP-01-resultados.csv` contiene indicadores originales y derivados; no modifica los datos fuente. Incluye el identificador de corrida, fecha UTC de inicio y los cinco hashes de entrada por ejecución. Las celdas vacías de intentos/reintentos E1 representan no aplicable. `pair_p95_s` expresa el percentil 95 de la diferencia entre la última detección de coincidencia y la última confirmación fuente de cada alojamiento (considerando los dos destinos). Los tiempos se expresan en segundos, tasas de convergencia como proporciones 0–1.


## 7. Interpretación descriptiva y alcance de la evidencia

Según los registros disponibles, bajo la carga, los perfiles y el entorno descritos:

- **Corrección del estado observado.** Las nueve corridas analizadas registraron cobertura del 100 % y ausencia de duplicados finales. Se trata de evidencia del estado final observado bajo publicación inicial sin fallos programados, no de una garantía de idempotencia, consistencia permanente o recuperación ante fallos.
- **Tiempo de convergencia.** E3 registró 44,246 s (N100), 247,755 s (N500) y 473,898 s (N1000). En las tres condiciones analizadas fueron los tiempos menores observados. En N1000, la diferencia relativa observada de E3 respecto de E1 y E2 fue de aproximadamente 13,0 % y 26,8 %, respectivamente. Estos valores describen mediciones puntuales y no permiten inferir un efecto causal ni una ventaja generalizable.
- **Throughput y latencia.** El throughput observado depende de la ventana de medición completa, incluidos los intervalos previos a la activación de la estrategia. Las diferencias en latencias por destino reflejan primeras detecciones del observador, no exclusivamente procesamiento interno. Con N1000, los P95 registrados fueron 519,476 s (E1), 605,259 s (E2) y 435,133 s (E3). No se realizaron pruebas inferenciales.
- **Solicitudes externas.** E1 registró menos solicitudes externas y escrituras que E2/E3 en los tamaños analizados. En N1000 se registraron 27.583 solicitudes y 11.000 escrituras para E1, frente a 30.000 y 13.000 para E2/E3. Las diferencias observadas fueron 8,1 % y 15,4 % respecto de estos últimos conteos. Este indicador se limita al número de solicitudes registradas por el proxy hasta el corte de cada corrida; no mide costos, bytes, CPU, RAM ni eficiencia global.
- **Incremento de volumen.** Los registros muestran mayores tiempos de convergencia al aumentar N en las condiciones comparadas. No permiten deducir una función de escalabilidad, una capacidad máxima o el rendimiento en otros entornos.
- **Entregas nativas.** No se registraron reintentos nativos en E2/E3 en estas condiciones. Las unidades de entrega son diferentes entre arquitecturas y los resultados no acreditan tolerancia a fallos.

## 8. Incidencias, límites y validez

1. La selección de las nueve ejecuciones se documenta en la sección 4. Las ejecuciones históricas se conservan fuera del análisis; la causa de la demora inicial atípica de E1 N100 no fue determinada.
2. Los hashes de escenario coinciden dentro de cada tamaño analizado. Esto no demuestra por sí solo identidad de revisión de código o recursos del host.
3. Se dispone de una medición por combinación de estrategia y carga en este análisis. No se estima la variabilidad entre ejecuciones ni se realizan inferencias estadísticas. Las 2N operaciones comparten corrida y no constituyen mediciones independientes de la arquitectura.
4. El orden de ejecución no fue aleatorizado ni plenamente contrabalanceado. No se certificaron condiciones idénticas de carga de fondo o calentamiento. E1 comienza su servicio Batch después de las confirmaciones iniciales y su arranque entra parcialmente en la medición; E2/E3 se preparan antes.
5. La carga es masiva por volumen: el Runner registra 2N solicitudes al PMS de forma serial. No representa N usuarios concurrentes, una tasa de ingreso controlada o un benchmark aislado de brokers. La topología y el comportamiento de los adaptadores forman parte de lo evaluado.
6. La resolución temporal efectiva depende del observador y del costo de cada sondeo; los dos segundos configurados no garantizan precisión de dos segundos. Las métricas HTTP se acumulan durante ventanas de distinta duración. El criterio de estado estable no certifica colas vacías o inactividad futura.
7. No se midió consumo de CPU/RAM, I/O, costo real ni escalado horizontal. El host local y los simuladores limitan la validez externa de los resultados; no se ensayó un VPS ni los servicios comerciales reales.
8. Quedan pendientes la identificación de la revisión efectiva, la procedencia completa del dataset y la publicación de un medio estable de acceso a los snapshots y evidencia original. Los hashes no sustituyen los archivos ni certifican por sí solos reproducibilidad completa.

## 9. Cierre operativo

EXP-01 se considera ejecutado y documentado como una campaña descriptiva de publicación inicial masiva sin fallos inyectados. La evidencia obtenida permite continuar con EXP-02 (actualización masiva), sin afirmar que una arquitectura sea universalmente superior ni que la evaluación de confiabilidad haya concluido. Las observaciones se limitan a las nueve corridas identificadas y a las condiciones experimentales documentadas.
