# Datos iniciales de Academic PMS v1

El esquema y la carga del dataset son procesos separados. `schema.sql` describe tablas; no contiene las 27.890 propiedades ni los 10.179.851 días de calendario del snapshot.

## Fuente y procedimiento versionado

La fuente, fecha del snapshot, hashes, reglas de selección, comandos HTTP y conteos esperados están en [Importar Inside Airbnb en Academic PMS](../../../apps/academic-pms/importacion-inside-airbnb.md). Esa guía es la referencia para descargar y enviar los archivos; este documento resume qué ocurre en la base.

1. `POST /imports/inside-airbnb` lee y valida `listings.csv`, inserta propiedades y crea su primera instantánea en `property_changes` dentro de una transacción. Espera 27.890 propiedades.
2. `POST /imports/inside-airbnb/calendar` valida `calendar.csv` y copia los días en `calendar_days` dentro de una transacción. Espera 10.179.851 filas asociadas a las propiedades importadas.
3. El segundo paso se ejecuta después del primero. Una importación repetida requiere limpiar de manera controlada las tablas indicadas por la guía; ambos endpoints rechazan cargas cuando ya hay datos.

El calendario del snapshot no incluye precios diarios. El precio general de cada propiedad se importa desde `listings.csv` a `properties.price`. No se debe interpretar este estado como el futuro modelo de precios por plan y fecha.

## Datos variables

Los importadores generan `importedAt`, `updatedAt` y un `eventId` nuevo al ejecutarse. Por eso, aunque los hashes y las reglas de selección identifican la fuente, esos metadatos no son idénticos en cada reimportación. Los datos funcionales del snapshot sí quedan condicionados por los archivos y reglas documentados.

La carga no crea publicaciones en los canales. Las filas iniciales de `channels` pertenecen al catálogo de referencia de EF; `publications` permanece sin asociación hasta que se configure una publicación.
