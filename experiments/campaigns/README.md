# EXP-03 — Actualizaciones sucesivas de precios

**Estado:** cerrado experimentalmente (tres ejecuciones completadas).

**Fecha de las corridas (UTC):** 2026-12-22.

## 1. Objetivo y alcance

Evaluar comparativamente la capacidad de E1 (procesamiento periódico/batch), E2 (orquestación) y E3 (procesamiento dirigido por eventos) para sincronizar tres cambios consecutivos de precio del PMS hacia OTA-A y OTA-B, sin esperar la convergencia de las versiones intermedias.

La publicación inicial establece un estado de partida común. A diferencia de EXP-02, el escenario fija el calendario de las mutaciones: la siguiente puede confirmarse mientras la anterior todavía se propaga.

El criterio principal es la **convergencia del último estado confirmado en el PMS**, incluida la estabilidad observada hasta el cierre. No se exige que cada precio intermedio sea observado en todos los destinos. Se examinan también las operaciones verificadas y reemplazadas, la latencia, el tráfico externo y las duplicaciones.

## 2. Configuración experimental

| Parámetro | Valor |
| --- | --- |
| Escenario | `exp-03-actualizaciones-sucesivas-n500` |
| Workload | `experiments/campaigns/EXP-03/successive-updates.json` |
| Estrategias | E1, E2, E3 (una corrida por estrategia) |
| Alojamientos | 500; misma lista ordenada de IDs, recursos y tarifas en las tres corridas |
| Destinos | OTA-A y OTA-B |
| Semilla | `exp-02-publicacion-2026` |
| Ventana consultada | 2026-07-08 a 2026-07-15 (7 días, extremo final exclusivo) |
| Moneda | ARS |
| Modo de ejecución | `fixed` |
| Duración de medición | 2.400 s (40 min) |
| Límite de preparación | 900 s |
| Intervalo de observación configurado | 2 s |
| Intervalo batch configurado | 10 s |
| Fallos inyectados | Ninguno |
| Base de datos | Snapshots aislados de PMS, OTA-A y OTA-B |

| Fase | Tiempo programado desde t0 | Acción | Precio |
| --- | ---: | --- | ---: |
| 1 | 0 s | Publicación inicial | Precio original del alojamiento |
| 2 | 600 s | Primer cambio | ARS 50.001,25 |
| 3 | 630 s | Segundo cambio | ARS 51.001,25 |
| 4 | 660 s | Tercer cambio | ARS 52.001,25 |

Cada corrida contempla 2.000 unidades lógicas (500 alojamientos × 4 fases) y 4.000 resultados esperados alojamiento-fase-destino. En la publicación se registran 1.000 confirmaciones específicas por destino; las otras tres fases registran 500 mutaciones PMS cada una. Son 2.500 confirmaciones físicas de origen, no 2.500 unidades lógicas. Se comprobó que los tres precios se confirmaron en los 500 alojamientos y que los 1.000 estados finales esperados poseen la tarifa ARS 52.001,25.

## 3. Trazabilidad y reproducibilidad

Los cinco hashes contenidos en `run.json` coinciden en E1, E2 y E3. Los hashes de los tres snapshots coinciden también con los de EXP-02. La semilla y la muestra ordenada coinciden entre las corridas de EXP-03. La semilla y snapshots comunes sostienen la continuidad con EXP-02, sin afirmar una comparación directa de sus listas de IDs en este cierre.


| Entrada | SHA-256 declarado en run.json |
| --- | --- |
| scenario | `EF5239C3EA0BF77B2259E6BE962E9464C1C92E53AABE7011CF2612EA6A13DB6A` |
| workload | `1E6A612F84E8C04BC1636D4641C2883F1A872ED6DB9643561DC818690C761CF3` |
| pms | `7E349F03BE371B275AEA0508DE58C881D13BB8B4B7EAD439C19FE35A76AC9246` |
| otaA | `E0654A775E5ABCE24B7F6C81B00B757B39541947AA7F6752C50879FA281383C9` |
| otaB | `B87094A22F1CC9C32A3003316A5742603A9D070F43ED0A4D37BE8C5511DEEA44` |

| Estrategia | Run ID | SHA-256 del archivo RAR recibido |
| --- | --- | --- |
| E1 | `sync-run-29d90e40d72245959c678ae1d050cb5e` | `fe413a268d9b6970af8d81f8379aa72783bba4ccae3675f86a913593fd763e2f` |
| E2 | `sync-run-d1dc43d417ba4163b946f59c725af5a8` | `18fe31690c631387a98a46171033e63d42a2ac40b5d5276dc623be8d7fad83ce` |
| E3 | `sync-run-9b29905e1fc14a4f912ebad5efa07b9c` | `d840e37fdee7c227d0ecaadeb6eca4004f230adeeca6deef287601a7b40de039` |

Las fuentes de análisis fueron `run.json`, `metrics.json`, `metrics.csv`, `phases.csv`, `operations.csv`, `observations.jsonl`, `traffic.jsonl`, `faults.csv/json` y los journals nativos incluidos en las tres evidencias. Los hashes de los RAR fueron calculados sobre los archivos recibidos. Los hashes de entradas se contrastaron entre manifiestos; no se recalcularon sobre los dumps originales, que no se adjuntaron a estas corridas.

El campo dataset del escenario conserva un texto pendiente de completar (fecha, URL y SHA-256 de los CSV fuente de Inside Airbnb). Los snapshots identificados permiten la repetición desde el estado restaurado, pero falta esa información de procedencia para auditar la reconstrucción del dataset original.

## 4. Definiciones y criterio de medición

- **Convergencia final:** proporción de los 1.000 destinos finales que satisfacen las condiciones esperadas (ciclo de vida, contenido, precio y disponibilidad).
- **Unidad verificada:** alojamiento-fase con resultado `verified` en ambas OTAs. La convergencia de operaciones y el throughput nativo usan las unidades lógicas, no los resultados individuales por destino.
- **Resultado superseded:** versión no verificada antes de ser reemplazada por una fase posterior. No equivale a un error ni demuestra que jamás haya sido escrita: el observador realiza muestreos discretos.
- **Tiempo de convergencia:** valor nativo `convergenceSeconds`, desde la última confirmación de la mutación final hasta `finalStableAtUtc`. Incluye el criterio de estabilidad; E2 no coincide exactamente con el primer instante de observación completa de la fase final.
- **Latencia por destino:** tiempo de confirmación de origen hasta primera verificación del resultado individual. Se calculan media y percentiles por interpolación lineal sobre resultados `verified` con latencia disponible. El P95 por unidad usa el máximo de sus dos latencias individuales y solo unidades verificadas en ambas OTAs. No se asignan latencias cero a resultados `superseded`.
- **Observación posterior a la estabilización:** snapshot con `atUtc >= finalStableAtUtc`, hasta la última observación disponible. La estabilidad se comprueba en los snapshots registrados, no de forma continua.
- **HTTP y escrituras:** conteos registrados por el proxy/runner. El tráfico desde t=600 s se recalcula por eventos `ingress` dentro de la ventana de medición; las escrituras excluyen GET/HEAD y el POST de consulta `/availability/list`. No se contabilizan los journals nativos como si fueran solicitudes HTTP.

## 5. Resultados globales


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| Estado | completed | completed | completed |
| Duración de medición (s) | 2400 | 2400 | 2400 |
| Unidades confirmadas | 2000 | 2000 | 2000 |
| Unidades verificadas | 1170 | 1155 | 1097 |
| Resultados individuales verificados | 2342 | 2311 | 2222 |
| Resultados superseded | 1658 | 1689 | 1778 |
| Otros resultados | 0 | 0 | 0 |
| Convergencia de operaciones | 58.50 % | 57.75 % | 54.85 % |
| Convergencia final | 100.00 % | 100.00 % | 100.00 % |
| Convergencia final desde última confirmación (s) | 149.19 | 184.49 | 301.03 |
| Estabilización desde t0 (s) | 811.34 | 846.56 | 963.28 |
| Throughput verificado (unidades/s) | 0.48750 | 0.48125 | 0.45708 |
| P95 global por destino verificado (s) | 302.81 | 283.72 | 268.64 |
| P95 global por unidad verificada (s) | 302.82 | 283.73 | 281.75 |
| Duplicados externos | 0 | 0 | 0 |
| Errores de recolección | 0 | 0 | 0 |
| Fallos inyectados | 0 | 0 | 0 |

Las tres estrategias satisfacen el criterio principal: 500 alojamientos con el precio final correcto en ambas OTAs. En el universo de 4.000 resultados individuales de cada corrida, todos los resultados se clasificaron exclusivamente como `verified` o `superseded`. La menor cobertura de las versiones intermedias no representa un incumplimiento del objetivo de consistencia final.

## 6. Resultados por fase y superposición efectiva

### 6.1 Confirmaciones reales

Tiempos relativos al inicio de la carga (t0), en segundos.


| Fase | Última confirmación E1 | E2 | E3 | Observación completa E1 | E2 | E3 |
| --- | --- | --- | --- | --- | --- | --- |
| Publicación | 14.13 | 18.48 | 14.41 | 354.66 | 343.30 | 261.98 |
| Precio 1 | 602.12 | 601.33 | 602.04 | — | — | — |
| Precio 2 | 631.59 | 631.58 | 632.14 | — | — | — |
| Precio 3 | 662.15 | 662.07 | 662.24 | 811.34 | 839.44 | 963.28 |

Las publicaciones se verificaron completamente antes de t=600 s. Las confirmaciones efectivas de las actualizaciones quedaron separadas aproximadamente 30 s en cada corrida; ninguna de las dos primeras actualizaciones fue observada completamente antes de su reemplazo. Los campos sin observación completa se representan con «—» y quedan vacíos en el CSV.

### 6.2 Verificación por destino y unidad


| Fase | Estrategia | OTA-A / 500 | OTA-B / 500 | Unidades en ambas / 500 | Resultados superseded / 1.000 |
| --- | --- | --- | --- | --- | --- |
| Publicación | E1 | 500 | 500 | 500 | 0 |
| Publicación | E2 | 500 | 500 | 500 | 0 |
| Publicación | E3 | 500 | 500 | 500 | 0 |
| Precio 1 | E1 | 82 | 81 | 81 | 837 |
| Precio 1 | E2 | 71 | 70 | 70 | 859 |
| Precio 1 | E3 | 125 | 97 | 97 | 778 |
| Precio 2 | E1 | 90 | 89 | 89 | 821 |
| Precio 2 | E2 | 85 | 85 | 85 | 830 |
| Precio 2 | E3 | 0 | 0 | 0 | 1000 |
| Precio 3 | E1 | 500 | 500 | 500 | 0 |
| Precio 3 | E2 | 500 | 500 | 500 | 0 |
| Precio 3 | E3 | 500 | 500 | 500 | 0 |

En el segundo cambio E3 no registró verificaciones del precio intermedio en ninguna OTA. Se registraron 2 snapshots para esa fase; por lo tanto, el resultado prueba ausencia de verificación en la ventana de esa fase, no ausencia absoluta de escrituras intermedias.

### 6.3 Latencia del último cambio

Este cambio tiene cobertura completa de los 1.000 resultados y permite comparar latencias sin la selección por reemplazo que afecta las fases 2 y 3.


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| Media por destino (s) | 71.68 | 89.36 | 205.51 |
| P50 por destino (s) | 73.22 | 86.75 | 201.41 |
| P95 por destino (s) | 137.02 | 167.92 | 281.80 |
| P99 por destino (s) | 144.04 | 174.87 | 294.81 |
| Máxima latencia por destino (s) | 144.11 | 174.95 | 294.98 |
| P95 por unidad en ambas OTAs (s) | 137.02 | 167.93 | 288.48 |
| Tiempo hasta observación completa (s) | 149.19 | 177.37 | 301.03 |
| Tiempo hasta estabilización (s) | 149.19 | 184.49 | 301.03 |

E1 obtuvo la menor latencia de convergencia final (149,19 s), seguida de E2 (184,49 s) y E3 (301,03 s). E3 fue la más rápida en la publicación inicial (observación completa a 261,98 s desde t0), pero esa ventaja no se mantuvo para la secuencia de cambios. No se atribuye causalidad a un mecanismo interno sin un experimento de instrumentación específico.

## 7. Tráfico y costo de sincronización

### 7.1 Conteos globales registrados


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| HTTP externos registrados | 91586 | 37398 | 39000 |
| Escrituras HTTP registradas | 1470 | 7898 | 9500 |
| Otras solicitudes HTTP registradas | 90116 | 29500 | 29500 |
| Intentos de entrega nativa | — | 4 | 4000 |
| Reintentos de entrega nativa | — | 0 | 0 |
| Primer ID de ingreso en el archivo de tráfico | 22800 | 1 | 1 |
| Primer ingreso registrado desde t0 (s) | 549.65 | 19.56 | 16.23 |
| Marcador final writeRevision | 6970 | 7898 | 9500 |

**Limitación importante de E1:** su archivo `traffic.jsonl` inicia con el request ID 22800 a t=549,65 s; contiene IDs consecutivos hasta 114410. La publicación inicial había convergido a t=354,66 s. El archivo y los agregados HTTP nativos no cubren el segmento inicial (mientras que E2 y E3 empiezan en ID 1). E1 tiene 91.611 ingresos conservados, de los cuales 91.586 caen en la ventana de medición y 25 son posteriores al cierre. Se verifica concordancia entre la traza conservada en la ventana y el agregado nativo, pero no se reconstruye el prefijo ausente ni se atribuye una causa específica a su ausencia. El valor `writeRevision=6970` es un marcador de estabilidad y no se sustituye por un total HTTP inferido. Por eso, las cifras globales E1 son **parciales** y no se interpreta su total de 1.470 escrituras como el costo total de la corrida.

Los 4 intentos nativos de E2 y los 4.000 de E3 se cuentan a granularidad diferente, por lo que no son magnitudes directamente comparables. E1 no dispone de ese indicador y los campos correspondientes se conservan vacíos.

### 7.2 Ventana comparable: t=600 s hasta fin de medición

La traza de E1 sí cubre el intervalo de actualizaciones (desde t=600 s). Los inputs, la duración y el criterio temporal son comunes. Se incluyen solicitudes de seguimiento y de sincronización registradas durante el resto de la ventana, no solamente las asociadas a una mutación específica.


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| HTTP externos (t ≥ 600 s) | 89021 | 22398 | 24000 |
| Escrituras HTTP (t ≥ 600 s) | 1470 | 1398 | 3000 |
| Ruta /availability/sync (OTA-A) | 735 | 699 | 1500 |
| Ruta /listings/{id}/prices (OTA-B) | 735 | 699 | 1500 |
| HTTP desde estabilización hasta fin | 77357 | 10618 | 0 |

En esa ventana E2 registró 22.398 solicitudes y 1.398 escrituras; E3, 24.000 solicitudes y 3.000 escrituras; E1, 89.021 solicitudes y 1.470 escrituras. E2 combina el menor tráfico y el menor número de escrituras observadas de las tres estrategias. E1 registró aproximadamente 3,97 veces el tráfico de E2, aun cuando convergió antes. E3 registró 1.500 escrituras sobre cada una de las rutas de sincronización de precio, compatibles con la propagación de tres versiones por alojamiento; las cantidades no prueban por sí solas el orden efectivo de aplicación en cada destino.

### 7.3 Respuestas HTTP registradas


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| 2xx | 91586 | 36398 | 38000 |
| 404 | 0 | 500 | 500 |
| 409 | 0 | 500 | 500 |
| Otros 4xx | 0 | 0 | 0 |
| 5xx | 0 | 0 | 0 |
| Cancelaciones dentro de ventana | 0 | 0 | 0 |
| Sin respuesta upstream dentro de ventana | 0 | 0 | 0 |

Los 500 HTTP 404 de E2 y E3 pertenecen a GET de listings; los 500 HTTP 409, a POST /availability/list. Todos corresponden a la etapa inicial anterior a t=600 s. No se interpretan como fallos definitivos de sincronización porque los resultados finales fueron verificados; no se puede extrapolar el cero de E1 al prefijo ausente. No se observan 5xx en el tráfico conservado.

## 8. Estabilidad y consistencia final


| Indicador | E1 | E2 | E3 |
| --- | --- | --- | --- |
| Alojamientos-destino finales verificados | 1000 | 1000 | 1000 |
| Sin correspondencia OTA-A | 0 | 0 | 0 |
| Sin correspondencia OTA-B | 0 | 0 | 0 |
| Escrituras activas al cierre | 0 | 0 | 0 |
| Escrituras estables al cierre | Sí | Sí | Sí |
| Ciclo de vida PMS confirmado | Sí | Sí | Sí |
| Observaciones totales | 371 | 396 | 377 |
| Observaciones desde estabilización | 223 | 235 | 219 |
| Observaciones posteriores con discrepancias | 0 | 0 | 0 |
| Destinos discrepantes en esas observaciones | 0 | 0 | 0 |
| Observaciones posteriores con escrituras activas | 0 | 0 | 0 |
| Observaciones posteriores con escrituras no estables | 0 | 0 | 0 |
| Revisiones de escritura distintas desde estabilización | 1 | 1 | 1 |
| Ventana observada tras estabilización (s) | 1586.89 | 1552.59 | 1434.66 |

Las 677 observaciones registradas desde la estabilización (223 E1, 235 E2 y 219 E3) conservaron la correspondencia final, sin escrituras activas ni cambios del marcador de revisión dentro de cada corrida. Los 1.000 destinos finales de cada estrategia presentaron coincidencia de ciclo de vida, contenido, precio y disponibilidad, sin duplicados. La ausencia de regresión se limita a las observaciones y ventana efectivamente registradas; no constituye una garantía formal de ordenamiento o atomicidad distribuida.

## 9. Análisis comparativo y relación con EXP-02

- **E1:** menor tiempo de convergencia final y mayor proporción de unidades lógicas verificadas (58,50 %), a cambio del mayor volumen de HTTP observado durante el intervalo de cambios.
- **E2:** tiempo intermedio de convergencia y menor tráfico y escrituras en el intervalo común; constituye el compromiso más favorable entre ambos indicadores de carga y convergencia en esta corrida.
- **E3:** mayor tiempo de convergencia final y más escrituras durante los cambios. No verificó ninguna unidad en el segundo precio intermedio, pero alcanzó la totalidad de los destinos finales sin regresiones observadas. Su publicación inicial fue la más rápida.

EXP-02 utilizó actualizaciones secuenciales de naturaleza diferente y verificó el 100 % de las unidades de trabajo en las tres estrategias. EXP-03 mantiene el tamaño de muestra, semilla y snapshots, pero utiliza una ventana fija y tres modificaciones consecutivas de precio sin barrera de convergencia. Por ello, los porcentajes de verificación de operaciones y los tiempos globales no representan una degradación directamente atribuible a la arquitectura. El 100 % final se conserva en las dos campañas, aunque el resultado de las fases intermedias cambia previsiblemente con la política de carga.

Las diferencias se reportan descriptivamente: una ejecución por estrategia, sin repeticiones ni estimación de variabilidad entre corridas; intervalo discreto de muestreo, cuyo tiempo real puede superar 2 s; ausencia de fallos inducidos; entorno local con simuladores, no OTAs productivas; y cobertura parcial de la traza HTTP de E1 al inicio. No se generalizan los resultados a otras cargas, configuraciones o ambientes de producción.

## 10. Cierre y archivos

EXP-03 queda cerrado: las tres ejecuciones completaron la ventana de 2.400 s, confirmaron todas las mutaciones previstas, convergieron al último precio ARS 52.001,25 y conservaron el estado final hasta la última observación sin duplicados ni discrepancias. La limitación de tráfico inicial de E1 se registra como restricción de comparación, no como motivo de rechazo del resultado funcional.

- `README.md`: metodología, evidencia, análisis y conclusiones.
- `EXP-03-resultados.csv`: una fila por estrategia/corrida; métricas nativas, resultados agregados de operaciones, latencias y observaciones por fase, trazabilidad y auditoría de tráfico. UTF-8, separador coma, decimal con punto, tasas como proporciones de 0 a 1 y tiempos en segundos salvo timestamps UTC. Campos vacíos indican ausencia/no aplicabilidad (no cero). Los campos `price_1_*`, `price_2_*`, `price_3_*` corresponden a las fases 2, 3 y 4. `traffic_initial_segment_missing=True` identifica la cobertura inicial parcial de E1. `before_600_*` es parcial para E1; `from_600_*` delimita la comparación común.
