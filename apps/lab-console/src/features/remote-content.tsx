import { Notice, display, timestamp } from '../ui/evidence';

const labels: Record<string, string> = {
  property: 'Propiedad', listing: 'Anuncio', unit: 'Unidad', location: 'Ubicación', contacts: 'Contactos',
  descriptions: 'Descripciones', facilities: 'Instalaciones', stayPolicy: 'Política de estancia', charges: 'Cargos',
  texts: 'Textos', amenities: 'Comodidades', houseRules: 'Reglas de la casa', bookingRules: 'Condiciones de reserva',
  pricing: 'Precio base', fees: 'Cargos', rooms: 'Habitaciones', unitFacilities: 'Instalaciones de la unidad', bathrooms: 'Baños',
  id: 'ID', propertyId: 'ID propiedad', unitId: 'ID unidad', externalCode: 'Código externo', name: 'Nombre', title: 'Título',
  propertyTypeId: 'ID tipo de propiedad', currencyId: 'ID moneda', primaryLanguageId: 'ID idioma principal',
  timezone: 'Zona horaria', status: 'Estado en OTA', statusCode: 'Estado en OTA', createdAt: 'Creado (UTC)', updatedAt: 'Actualizado (UTC)',
  categoryCode: 'Categoría', rentalModeCode: 'Modalidad de alquiler', currencyCode: 'Moneda',
  primaryLanguageCode: 'Idioma principal', secondaryLanguageCode: 'Idioma secundario', maxGuests: 'Personas máximas',
  countryCode: 'País', countryId: 'ID país', region: 'Región', city: 'Ciudad', cityId: 'ID ciudad',
  neighbourhood: 'Barrio', addressLine: 'Dirección', address: 'Dirección', postalCode: 'Código postal', latitude: 'Latitud', longitude: 'Longitud',
  roleCode: 'Rol', contactTypeId: 'ID tipo de contacto', displayName: 'Nombre', email: 'Correo', phone: 'Teléfono',
  languageCode: 'Idioma', languageId: 'ID idioma', summary: 'Resumen', description: 'Descripción', text: 'Texto',
  facilityId: 'ID instalación', quantity: 'Cantidad', code: 'Código', basisCode: 'Base de cálculo',
  amountMinor: 'Importe en unidades menores', baseNightlyAmountMinor: 'Precio base por noche en unidades menores',
  amount: 'Importe', percent: 'Porcentaje', isIncluded: 'Incluido', isActive: 'Activo',
  unitTypeId: 'ID tipo de unidad', totalUnits: 'Unidades totales', maximumOccupancy: 'Ocupación máxima',
  maximumAdults: 'Adultos máximos', maximumChildren: 'Niños máximos', minimumNights: 'Noches mínimas', maximumNights: 'Noches máximas',
  minNights: 'Noches mínimas', maxNights: 'Noches máximas', cancellationPolicy: 'Política de cancelación',
  cancellationTermCode: 'Condición de cancelación', checkInFrom: 'Ingreso desde', checkInUntil: 'Ingreso hasta',
  checkOutFrom: 'Salida desde', checkOutUntil: 'Salida hasta', minimumGuestAge: 'Edad mínima',
  allowsChildren: 'Admite niños', allowsPets: 'Admite mascotas', allowsSmoking: 'Permite fumar',
  allowsParties: 'Permite fiestas', additionalRules: 'Reglas adicionales',
};

// Preserve the API field name alongside its label so catalog codes remain traceable.
function Field({ name, value }: { name: string; value: unknown }) {
  const label = labels[name] ?? name;
  if (Array.isArray(value)) return <details className="remote-section" open>
    <summary>{label} ({value.length})</summary>
    {value.length === 0 ? <Notice title="Sin registros" /> : value.map((item, index) =>
      <div className="remote-item" key={index}><Content value={item} /></div>)}
  </details>;
  return <details className="remote-section" open>
    <summary>{label}</summary><Content value={value} />
  </details>;
}

function Content({ value }: { value: unknown }) {
  if (value === null || typeof value !== 'object') return <p>{display(value)}</p>;
  const entries = Object.entries(value);
  const scalarFields = entries.filter(([, entry]) => entry === null || typeof entry !== 'object');
  return <div className="remote-content">
    {scalarFields.length > 0 && <dl className="details remote-fields">{scalarFields.map(([name, entry]) =>
      <div key={name}>
        <dt><span>{labels[name] ?? name}</span><code>{name}</code></dt>
        <dd>{/At$/.test(name) && typeof entry === 'string' ? timestamp(entry) : display(entry)}</dd>
      </div>)}</dl>}
    {entries.filter(([, entry]) => entry !== null && typeof entry === 'object').map(([name, entry]) =>
      <Field key={name} name={name} value={entry} />)}
  </div>;
}

export function RemoteContent({ data }: { data: Record<string, unknown> }) {
  return <Content value={data} />;
}
