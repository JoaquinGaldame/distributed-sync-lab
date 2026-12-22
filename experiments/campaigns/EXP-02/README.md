# EXP-02 — Actualización masiva de alojamientos publicados (N500)

**Estado experimental:** finalizado; las tres corridas terminaron con estado `completed`. Se presenta un análisis descriptivo de una corrida por estrategia y se preservan sus evidencias originales.

## 1. Objetivo

Evaluar comparativamente el comportamiento de las estrategias E1 (Batch), E2 (Worker Orchestration) y E3 (Event Driven) al sincronizar modificaciones masivas de contenido, precio y disponibilidad de alojamientos previamente publicados en dos OTA simuladas. La publicación inicial establece el estado de partida de las actualizaciones; se mide y se informa separadamente, aunque integra la ventana global del Runner.

## 2. Diseño y parámetros efectivos

| Parámetro | Valor observado en `run.json` |
|---|---|
| Escenario | `exp-02-publicacion-n500` |
| Archivo del escenario | `exp-02-n500.json` |
| Workload | `experiments/campaigns/EXP-02/publish-and-update.json` |
| Muestra | 500 alojamientos distintos |
| Canales | `ota-a`, `ota-b` |
| Semilla | `exp-02-publicacion-2026` |
| Ventana de datos | 2026-07-08 a 2026-07-15 (fin exclusivo; 7 noches) |
| Perfil | AR, Buenos Aires, máximo 2 huéspedes adultos; ARS |
| Modo | `sequential` |
| Límite de observación | 3600 s |
| Límite de preparación | 900 s |
| Intervalo de observación configurado | 2 s |
| Intervalo Batch configurado | 10 s |
| Fallos inyectados | Ninguno (`faults: []`) |
| Corridas | Una por estrategia; secuencia E1, E2, E3 |

La semilla y el nombre de escenario efectivos difieren del diseño propuesto inicialmente. No se modifican retrospectivamente los archivos del experimento. Se verificó la igualdad exacta de la configuración registrada, la lista ordenada de los 500 alojamientos (identificadores de alojamiento, recurso y tarifa) y los cinco hashes SHA-256 entre E1, E2 y E3. No se presupone que esta muestra sea idéntica a la de EXP-01.

El campo `dataset` sigue indicando Inside Airbnb Buenos Aires con fecha, URL y SHA-256 de `listings.csv` y `calendar.csv` pendientes de documentar. Los hashes de los snapshots son conocidos, pero no sustituyen la identificación completa del dataset fuente.

### Fases

| Fase | Operación | Mutación | Unidades alojamiento-fase | Resultados por destino |
|---:|---|---|---:|---:|
| 1 | `publish` | Publicar en OTA A y OTA B | 500 | 1.000 |
| 2 | `content` | Cambiar el nombre a `Ficha experimental EXP-02 <propertyId>` | 500 | 1.000 |
| 3 | `price` | Fijar tarifa seleccionada en ARS 50.001,25 | 500 | 1.000 |
| 4 | `availability` | Invertir disponibilidad del 2026-07-08 (`dayOffset: 0`) | 500 | 1.000 |
| Total | | | 2.000 | 4.000 |

Todos los offsets son 0; en modo secuencial cada fase empieza después de la verificación de la anterior. Se comprobó que las 500 mutaciones de cada actualización tienen los mismos valores antes/después en las tres estrategias. En disponibilidad, 314 alojamientos pasaron de disponible a no disponible y 186 en sentido inverso. Hay 1.000 confirmaciones de origen en `publish` (una por destino) y 500 en cada actualización (una por alojamiento); las 2.500 confirmaciones de mutación no son las 2.000 unidades lógicas de carga.

## 3. Ejecución y trazabilidad

Desde la raíz del repositorio, con Docker y los snapshots disponibles:

```powershell
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-02/exp-02-n500.json e1
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-02/exp-02-n500.json e2
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-02/exp-02-n500.json e3
```

Ejecutar consecutivamente; no restaurar snapshots manualmente entre corridas. Las evidencias analizadas son las tres carpetas `sync-run-*` de los archivos RAR correspondientes, conservadas sin modificar.

| Estrategia | ID de corrida | Inicio de carga (UTC) | Fin de medición (UTC) |
|---|---|---|---|
| E1 | `sync-run-9fe61881a76c4712b16886b32e45ad31` | 2026-12-21T22:04:23.699313+00:00 | 2026-12-21T22:29:23.6166167+00:00 |
| E2 | `sync-run-45901702afb94d67bc544110ce479129` | 2026-12-21T23:52:51.5057349+00:00 | 2026-12-22T00:09:42.6993816+00:00 |
| E3 | `sync-run-f1bc07293b04496aaca316a638e5cf16` | 2026-12-22T00:15:39.0340932+00:00 | 2026-12-22T00:39:11.7182197+00:00 |

### SHA-256 de las entradas (coincidentes en las tres corridas)

| Entrada | SHA-256 |
|---|---|
| `scenario` | `720FBA15701B9EA78024F0F919938ADF89606BC131B905E9916B19ABD1DA45AF` |
| `workload` | `A2634E180C96B5F5DD2B0D7EF869514F2114A273E85D180AB1F868AFF2AA8D4E` |
| `pms` | `7E349F03BE371B275AEA0508DE58C881D13BB8B4B7EAD439C19FE35A76AC9246` |
| `otaA` | `E0654A775E5ABCE24B7F6C81B00B757B39541947AA7F6752C50879FA281383C9` |
| `otaB` | `B87094A22F1CC9C32A3003316A5742603A9D070F43ED0A4D37BE8C5511DEEA44` |

### SHA-256 de los archivos RAR analizados

| Estrategia | Archivo | SHA-256 |
|---|---|---|
| E1 | `sync-run-9fe61881a76c4712b16886b32e45ad31.rar` | `335d83048af9e64b50fa9414aedae01eb68cc5ab27a4480ecc596137358a03dc` |
| E2 | `sync-run-45901702afb94d67bc544110ce479129.rar` | `393342e11cb157a8e1935f86089d794a0c59da50b9959ea9a63e5355e54a4eb5` |
| E3 | `sync-run-f1bc07293b04496aaca316a638e5cf16.rar` | `f81ca1d9d0b3feefd34c722e91aa1fd1fb0549995ecbd65e7930f75539bfaa45` |


Fuentes: `metrics.json` y `metrics.csv` (métricas globales), `run.json` y `phases.csv` (configuración, marcas temporales, mutaciones y estado final), `operations.csv` (resultados y latencias por destino), `observations.jsonl` (observaciones del Runner), `traffic.jsonl` (tráfico HTTP), `faults.csv` y `faults.json` (fallos inyectados). Los registros `batch.jsonl`, `orchestration.jsonl`, `main.jsonl`, `ota-a.jsonl` y `ota-b.jsonl` complementan la evidencia según la estrategia. No publicar archivos RAR, snapshots, logs completos ni configuraciones sensibles indiscriminadamente en el repositorio público.

## 4. Resultados globales

| Indicador | E1 — Batch | E2 — Worker Orchestration | E3 — Event Driven |
|---|---:|---:|---:|
| Estado | completed | completed | completed |
| Unidades confirmadas | 2.000 | 2.000 | 2.000 |
| Unidades verificadas | 2.000 | 2.000 | 2.000 |
| Resultados de operación-destino verificados | 4.000 | 4.000 | 4.000 |
| Tasa de convergencia de operaciones (%) | 100 % | 100 % | 100 % |
| Tasa de convergencia final (%) | 100 % | 100 % | 100 % |
| Ventana observada (s) | 1.499,92 | 1.011,19 | 1.412,68 |
| Estado estable desde t0 (s) | 1.493,52 | 1.003,89 | 1.405,18 |
| Convergencia final tras última confirmación (s) | 141,66 | 196,50 | 128,52 |
| Throughput (unidades/s) | 1,333 | 1,978 | 1,416 |
| Intentos HTTP | 101.141 | 43.500 | 43.500 |
| Solicitudes HTTP externas | 101.141 | 43.500 | 43.500 |
| Escrituras externas | 11.000 | 12.000 | 12.000 |
| Otras solicitudes externas | 90.141 | 31.500 | 31.500 |
| Intentos nativos de entrega | N/A | 4 | 4.000 |
| Reintentos nativos de entrega | N/A | 0 | 0 |
| Duplicados externos finales | 0 | 0 | 0 |
| Duplicados externos conocidos | 0 | 0 | 0 |
| Externos no atribuidos, OTA A | 0 | 0 | 0 |
| Externos no atribuidos, OTA B | 0 | 0 | 0 |
| Observaciones del Runner | 158 | 182 | 125 |
| Errores de recopilación | 0 | 0 | 0 |

La verificación cruzada de `operations.csv` y `metrics.json` confirmó 4.000 registros únicos por combinación de fase, alojamiento y destino, todos con resultado `verified`, en cada corrida. En la observación final se verificaron los 1.000 destinos esperados (500 por OTA), sin destinos discordantes, escrituras activas ni duplicados, con `writesStable`, `pmsLifecycleConfirmed` y `matchesAll` verdaderos. No hubo errores de recopilación, fallos programados ni interrupciones del broker registradas.

## 5. Resultados desagregados por fase

### 5.1. Duración observada de la fase

Diferencia entre `observed_utc` y `started_utc` en `phases.csv`. Incluye la preparación/confirmación de la mutación en el PMS y la espera hasta la verificación de la fase.

| Fase | E1 (s) | E2 (s) | E3 (s) |
|---|---:|---:|---:|
| Publicación inicial | 309,04 | 321,91 | 295,06 |
| Contenido | 203,77 | 275,07 | 852,14 |
| Precio | 213,47 | 209,12 | 128,26 |
| Disponibilidad | 760,74 | 197,71 | 129,63 |
| **Suma de actualizaciones (fases 2–4)** | 1.177,98 | 681,90 | 1.110,03 |

El tiempo continuo desde inicio de contenido hasta verificación de disponibilidad, incluyendo las pequeñas pausas entre fases, fue de 1.178,00 s (E1), 681,92 s (E2) y 1.110,05 s (E3). No incluye publicación inicial ni la observación final posterior.

### 5.2. Intervalo desde inicio de fase hasta última confirmación de origen

Diferencia entre `last_confirmed_utc` y `started_utc`. No representa exclusivamente ejecución de SQL ni latencia de sincronización externa.

| Fase | E1 (s) | E2 (s) | E3 (s) |
|---|---:|---:|---:|
| Publicación inicial | 15,40 | 13,55 | 15,00 |
| Contenido | 4,62 | 4,20 | 636,82 |
| Precio | 67,99 | 1,21 | 1,20 |
| Disponibilidad | 625,47 | 1,22 | 1,11 |
| **Suma de actualizaciones** | 698,08 | 6,62 | 639,13 |

### 5.3. Intervalo desde última confirmación de origen hasta verificación de fase

Diferencia entre `observed_utc` y `last_confirmed_utc`. No es una latencia pura de red ni excluye procesamiento y observación. Una parte de la sincronización puede comenzar antes de la última confirmación del lote.

| Fase | E1 (s) | E2 (s) | E3 (s) |
|---|---:|---:|---:|
| Publicación inicial | 293,64 | 308,36 | 280,06 |
| Contenido | 199,16 | 270,87 | 215,32 |
| Precio | 145,48 | 207,91 | 127,06 |
| Disponibilidad | 135,27 | 196,50 | 128,52 |
| **Suma de actualizaciones** | 479,90 | 675,28 | 470,90 |

La métrica global `convergenceSeconds` corresponde a la última confirmación de origen de disponibilidad hasta `finalStableAtUtc`. Coincide con el intervalo posterior de la fase en E2 y E3; en E1 el estado estable se registró 6,39 s después de la verificación de fase. No debe sumarse ni interpretarse como duración de toda la campaña.

### 5.4. Latencias observadas de operación-destino

Cada latencia proviene de `latency_seconds` en `operations.csv` (confirmación de origen hasta observación verificada para ese destino). Se calcularon percentiles por interpolación lineal, sin mezclar latencias de establecimiento de fase con latencias de operación. El P95 de pares utiliza el máximo de las dos latencias OTA por alojamiento y fase, antes de calcular el percentil.

| Indicador | E1 — Batch | E2 — Worker Orchestration | E3 — Event Driven |
|---|---:|---:|---:|
| Media global (s) | 96,35 | 118,31 | 85,21 |
| P50 global (s) | 87,41 | 111,16 | 72,87 |
| P95 global (s) | 232,27 | 256,60 | 202,33 |
| P99 global (s) | 287,23 | 302,08 | 264,60 |
| Máxima global (s) | 293,71 | 308,42 | 280,14 |
| P95 global de pares (s) | 232,28 | 256,61 | 218,31 |
| Media de actualizaciones (s) | 78,88 | 105,84 | 71,24 |
| P95 de actualizaciones (s) | 165,91 | 228,87 | 165,02 |
| P95 de pares de actualización (s) | 165,91 | 228,88 | 185,63 |

P95 por fase:

| Fase | E1 (s) | E2 (s) | E3 (s) |
|---|---:|---:|---:|
| Publicación inicial | 280,90 | 295,58 | 255,85 |
| Contenido | 183,69 | 255,71 | 199,45 |
| Precio | 136,34 | 191,32 | 107,75 |
| Disponibilidad | 127,58 | 181,83 | 107,87 |

Los cálculos globales abarcan 4.000 resultados por corrida y los específicos de actualización abarcan 3.000. Por fase se analizaron 1.000 (500 por destino). Los percentiles describen la distribución de observaciones dentro de cada corrida, no intervalos de confianza entre corridas.

## 6. Comunicaciones y entregas

E1 registró 101.141 solicitudes HTTP externas en la ventana medida, frente a 43.500 tanto en E2 como en E3. Esto supone un 56,99 % menos de solicitudes en E2/E3 respecto de E1 (E1 generó 2,33 veces el tráfico). E1 tuvo 90.141 solicitudes no clasificadas como escrituras, frente a 31.500 en cada estrategia restante. El componente mayoritario de la diferencia es el tráfico de consulta/verificación recurrente. El conteo respeta la clasificación de escrituras del Runner, no una clasificación indiscriminada por método HTTP: por ejemplo, `POST /availability/list` es una consulta.

E1 realizó 11.000 escrituras externas; E2 y E3, 12.000 cada una. Los registros de tráfico muestran 500 escrituras adicionales mediante `PUT /properties/{id}` y 500 mediante `PUT /properties/{id}/units/{id}` en OTA A en cada una de E2/E3 respecto de E1. Estos conteos no equivalen a una evaluación del costo en CPU, memoria o infraestructura.

### Respuestas HTTP observadas durante la medición

| Indicador | E1 — Batch | E2 — Worker Orchestration | E3 — Event Driven |
|---|---:|---:|---:|
| HTTP 200 | 98.640 | 40.500 | 40.500 |
| HTTP 201 | 2.000 | 2.000 | 2.000 |
| HTTP 404 | 0 | 500 | 500 |
| HTTP 409 | 500 | 500 | 500 |
| HTTP 429 | 0 | 0 | 0 |
| HTTP 5xx | 0 | 0 | 0 |
| Ingress fuera de ventana | 34 | 0 | 0 |

Los tres archivos de tráfico contienen 500 respuestas HTTP 409 en `POST /availability/list` de OTA A. E2/E3 registran también 500 respuestas HTTP 404 en `GET /listings/{id}` de OTA B. Ninguna de esas respuestas impidió la convergencia final. No hay respuestas 429 ni 5xx durante la ventana ni fallos inyectados. En E1, el archivo completo incluye 34 ingresos posteriores a `measurementEndedAtUtc` y un evento de cancelación posterior al límite; al acotar por las marcas de inicio y fin se reconcilian exactamente las 101.141 solicitudes del Runner. El conteo de respuestas dentro de la ventana es 101.140, no 101.141; una solicitud iniciada dentro de la medición no recibió respuesta registrada dentro del límite. No debe interpretarse este hecho como una mutación de negocio fallida.

E2 y E3 comparten el mismo volumen externo, pero su granularidad de entrega nativa es diferente: cuatro intentos contabilizados para E2 (uno por fase) y 4.000 para E3 (uno por fase, alojamiento y destino), sin reintentos registrados. E1 no dispone de esa métrica nativa (`null`), por lo que se representa como N/A. No es una comparación de cuatro contra cuatro mil solicitudes HTTP ni implica cuatro mil fallos.

## 7. Interpretación comparativa

- **E1 (Batch):** logró consistencia completa y necesitó menos escrituras externas, pero generó el mayor tráfico y el mayor tiempo total observado. Su fase de contenido fue la más breve. La disponibilidad incluyó 625,47 s antes de la confirmación de origen y el precio 67,99 s; estas demoras condicionaron su tiempo de campaña y deben diferenciarse del tiempo posterior.
- **E2 (Worker Orchestration):** menor ventana global (1.011,19 s), equivalente a una reducción observada del 32,58 % frente a E1 y del 28,42 % frente a E3. El mayor throughput global (1,978 unidades/s) está directamente relacionado con esta menor ventana. También obtuvo el menor tiempo total de las tres fases de actualización medidas desde el inicio. Sus intervalos posteriores a la confirmación fueron superiores a los de E1/E3 en las tres actualizaciones.
- **E3 (Event Driven):** menor duración observada en publicación, precio y disponibilidad; menor convergencia final (128,52 s) y menor media y P95 de latencias individuales globales. El P95 de pares de actualización, en cambio, fue mayor que el de E1, reflejando que la latencia individual y la verificación de ambos destinos no son equivalentes. Una demora de 636,82 s antes de la última confirmación de contenido condicionó su tiempo total. En las tres actualizaciones, la suma de los intervalos posteriores a la confirmación fue 470,90 s, frente a 479,90 s en E1 y 675,28 s en E2.

Las tres implementaciones alcanzaron el mismo estado consistente en las condiciones nominales ensayadas. E2 ofreció la mejor duración global observada; E3 presentó la menor latencia final de convergencia y mejores latencias individuales globales; E1 realizó menos escrituras a cambio de mayor tráfico. No corresponde establecer una superioridad arquitectónica universal a partir de estas tres corridas.

## 8. Alcance y limitaciones

- Una corrida por estrategia, con muestra, configuración y hashes de entrada iguales. No se estima variabilidad entre repeticiones ni significación estadística.
- Se observaron demoras considerables antes de la confirmación en el PMS, particularmente en E1-disponibilidad y E3-contenido. Las marcas temporales no identifican por sí solas su causa; no se atribuyen causalmente al diseño arquitectónico, a Docker, al PMS ni al host.
- La medición del Runner depende del sondeo, procesamiento y costo de observación. El intervalo configurado de 2 s no garantiza observaciones completas cada 2 s.
- La campaña es secuencial, sin fallos inyectados. Los resultados no demuestran tolerancia a fallos, comportamiento ante cargas concurrentes, restricciones de tasa o escalabilidad general.
- Para comparar con EXP-01 se debe tener en cuenta que la semilla registrada es de EXP-02; la igualdad de muestra entre experimentos no quedó comprobada. No combinar sus unidades de trabajo ni tiempos como si fueran cargas idénticas.
- Sigue pendiente completar la referencia original de Inside Airbnb (fecha de extracción, URLs y hashes de CSV fuente); no es un fallo de la ejecución nominal, pero sí una limitación documental de reproducibilidad.

## 9. Archivos de resultados

- [EXP-02-resultados.csv](EXP-02-resultados.csv): una fila por estrategia (tres filas), separador coma y punto decimal, mantiene los campos de resumen utilizados en EXP-01, añade métricas de cada fase y de las tres actualizaciones, y controles de evidencia. Las tasas se expresan como proporciones 0–1, los tiempos como segundos y los campos N/A se mantienen vacíos.

Definiciones principales del CSV:

| Campo | Definición |
|---|---|
| `confirmed`, `verified` | Unidades alojamiento-fase; no multiplicar por las dos OTA. |
| `verified_targets`, `targets` | Resultados operación-destino acumulados en las cuatro fases. |
| `final_targets` | Destinos en la última observación (1.000), no resultados acumulados. |
| `observation_s`, `convergence_s`, `throughput` | Métricas globales exactas del Runner; throughput = unidades verificadas / ventana observada. |
| `stable_from_t0_s` | Estado estable final menos inicio de carga. |
| `before_first_s`, `confirmation_span_s` | Primera confirmación desde t0 y última confirmación menos primera confirmación, respectivamente; el segundo abarca varias fases y sus esperas. |
| `http`, `writes`, `other_http` | Solicitudes externas, escrituras externas y diferencia de ambas en la ventana de medición. |
| `*_duration_s`, `*_pre_confirmation_s`, `*_post_confirmation_s` | Tiempo de fase, desde inicio hasta última confirmación de origen y desde última confirmación hasta verificación de fase. |
| `*_latency_s`, `*_pair_p95_s` | Latencias observadas y P95 de pares según metodología de la sección 5.4. |
| `update_phase_sum_s`, `update_pre_confirmation_sum_s`, `update_post_confirmation_sum_s` | Sumas de las tres fases de actualización, sin publicación. |
| `update_elapsed_s` | Desde inicio de contenido hasta verificación de disponibilidad, incluidas pausas entre fases. |
| `http_200` ... `http_5xx` | Respuestas upstream registradas en la ventana de medición para los códigos indicados. |
| `http_ingress_outside_window` | Solicitudes en el archivo completo fuera de la ventana. |

## 10. Cierre

Se da por finalizada la campaña EXP-02 bajo el criterio de cumplimiento de las cuatro fases, verificación del 100 % de las unidades y resultados por destino, estabilidad final y conservación de la evidencia. Los hallazgos y las limitaciones temporales quedan registrados para su consideración en el análisis de la investigación. El siguiente experimento podrá estudiar actualizaciones sucesivas bajo carga (EXP-03) sin alterar retrospectivamente los resultados de EXP-02.
