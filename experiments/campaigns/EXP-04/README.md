# EXP-04 — Fallos parciales bajo carga (HTTP 503)

**Cierre parcial: N100.** N20, N30, N50 y N80 pendientes de ejecución y análisis.

## Objetivo y pregunta experimental
Evaluar la recuperación de E1 (Batch), E2 (Worker Orchestration) y E3 (Event Driven) ante el rechazo temporal de escrituras de disponibilidad en OTA B, mientras OTA A permanece sin fallos inyectados. ¿En qué medida se recupera cada implementación al finalizar el fallo?

## Diseño y procedimiento
Una corrida por estrategia, con 100 alojamientos, dos destinos, publicación inicial y actualización conjunta de precio y disponibilidad. Modo sequential; actualización programada en el segundo 120; HTTP 503 en PUT de OTA B con sufijo /availability entre los segundos 115 y 240; sin maxHits. Ventana máxima 900 s, preparación 900 s, sondeo 2 s, Batch 10 s. Semilla exp-01-publicacion-2026; calendario 2026-07-08 a 2026-07-15 (fin exclusivo). Se reutilizan los snapshots del laboratorio.

Entorno de referencia documentado: Windows, Docker Desktop Linux, AMD Ryzen 5 4600G, 16 GB RAM nominales, 7,69 GiB disponibles para Docker, PostgreSQL 17, RabbitMQ y Kafka. No se midió consumo efectivo de recursos en estas corridas.

Ejecutar desde la raíz, consecutivamente:
```powershell
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-04/exp-04-n100.json e1
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-04/exp-04-n100.json e2
dotnet run --project apps/experiment-runner -- run experiments/campaigns/EXP-04/exp-04-n100.json e3
```

## Trazabilidad
La muestra efectiva (100 registros, incluidos identificadores de recurso y tarifa) y los cinco hashes de entrada coinciden entre corridas. No se registraron errores de recopilación.

| Estrategia | ID | Estado |
|---|---|---|
| E1 | sync-run-e3d99e8bf4bf44ee89e7c5dabadd0081 | completed |
| E2 | sync-run-a7009770f9b140c4884f4e63e7773216 | timed_out |
| E3 | sync-run-0ca39b4d0efd4371b0f74db51fd69a4c | timed_out |

| Entrada | SHA-256 |
|---|---|
| scenario | `5CAC91C2C979623BB831B1554B236CB87C7C529BA4CBC810D875CCF2614B0CF9` |
| workload | `3D4A94FBE4865001E9BBBE431647C581602322BFEB925B825B91E998F1CCE051` |
| pms | `7E349F03BE371B275AEA0508DE58C881D13BB8B4B7EAD439C19FE35A76AC9246` |
| otaA | `E0654A775E5ABCE24B7F6C81B00B757B39541947AA7F6752C50879FA281383C9` |
| otaB | `B87094A22F1CC9C32A3003316A5742603A9D070F43ED0A4D37BE8C5511DEEA44` |

## Resultados
| Indicador | E1 | E2 | E3 |
|---|---:|---:|---:|
| Ventana medida (s) | 263.3981 | 900 | 900 |
| Convergencia global (s) | 140.9094 | — | — |
| Recuperación (s) | 21.4360 | — | — |
| Convergencia final (proporción) | 1 | 0.6650 | 0.9400 |
| Unidades confirmadas | 200 | 200 | 200 |
| Unidades verificadas | 200 | 133 | 188 |
| Throughput (unidades/s) | 0.7593 | 0.1478 | 0.2089 |
| HTTP 503 aplicados | 627 | 467 | 66 |
| Intentos HTTP | 16267 | 10700 | 5024 |
| Solicitudes externas | 15640 | 10233 | 4958 |
| Escrituras externas | 1400 | 1533 | 1588 |
| Intentos nativos | — | 6 | 454 |
| Reintentos nativos | — | 4 | 54 |
| Eventos dead_letter | — | 1 | 12 |
| Duplicados finales | 0 | 0 | 0 |
| OTA A actualizaciones verificadas | 100 | 100 | 100 |
| OTA B actualizaciones verificadas | 100 | 33 | 88 |
| OTA A verificadas antes del fin del fallo | 100 | 100 | 100 |
| OTA B verificadas antes del fin del fallo | 0 | 0 | 0 |

## Interpretación
E1 recuperó el estado completo 21,436 s después del fin programado del fallo. E2 y E3 agotaron la ventana de observación sin convergencia completa; quedaron 67 y 12 alojamientos respectivamente con disponibilidad incorrecta en OTA B. Los precios finales fueron correctos en ambos destinos para las tres estrategias. La publicación inicial se verificó completamente en todas las corridas.
Los registros nativos muestran un evento dead_letter en E2 y doce en E3, junto con cuatro y 54 reintentos respectivamente. Esto es compatible con el agotamiento de los mecanismos de entrega configurados; no prueba por sí solo la causa interna exacta ni una limitación universal de RabbitMQ o Kafka. E1 mantuvo barridos de reconciliación y recuperó el estado, con mayor tráfico registrado.

## Definiciones y limitaciones
Una unidad alojamiento-fase requiere ambos destinos; 200 unidades y 400 resultados por destino acumulados. La convergencia global mide desde la última confirmación fuente hasta el inicio del tramo estable; la recuperación se mide desde el reloj de recuperación registrado por el Runner (fin del fallo). Los tiempos ausentes en E2/E3 no equivalen a cero: la recuperación completa no se observó durante los 660 s posteriores al fallo. Los conteos HTTP son los registrados por el proxy; los intentos incluyen los rechazos inyectados, mientras las solicitudes externas los excluyen. Las ventanas medidas son diferentes, por lo que los totales de tráfico y throughput no representan una comparación a duración constante. Los intentos nativos de E2 y E3 tienen granularidades distintas. Las latencias son de detección observada y las medias del CSV incluyen únicamente operaciones verificadas.
Una ejecución por estrategia y condición: evaluación descriptiva, no inferencia estadística. El número de rechazos varía según la actividad de cada estrategia pese a compartir la misma regla. No se puede generalizar a otros tamaños de muestra o configuraciones. La procedencia exacta del dataset Inside Airbnb sigue pendiente en el escenario.