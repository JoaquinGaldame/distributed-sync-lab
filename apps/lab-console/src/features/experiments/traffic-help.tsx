export function TrafficHelp() {
  return (
    <details className="remote-section traffic-help">
      <summary>Referencia técnica del tráfico HTTP</summary>

      <div className="traffic-help-content">
        <section aria-labelledby="traffic-help-counts">
          <h4 id="traffic-help-counts">Registro y medición del tráfico HTTP</h4>

          <p>
            El archivo <code>traffic.jsonl</code> contiene los eventos
            registrados por el proxy durante la ejecución experimental.
          </p>

          <h5>Unidades de observación</h5>
          <dl>
            <div>
              <dt>Solicitud HTTP</dt>
              <dd>
                Comunicación identificada mediante un Request ID único dentro
                de la ejecución. Puede generar cero, uno o varios envíos al
                simulador.
              </dd>
            </div>
            <div>
              <dt>Evento del proxy</dt>
              <dd>
                Registro individual de una etapa del procesamiento de una
                solicitud HTTP. Cada evento conserva su línea original
                en <code>traffic.jsonl</code>.
              </dd>
            </div>
          </dl>

          <h5>Alcance de los conteos</h5>
          <dl>
            <div>
              <dt>Archivo</dt>
              <dd>Total de elementos recuperados del archivo de tráfico.</dd>
            </div>
            <div>
              <dt>Consulta</dt>
              <dd>Elementos que coinciden con los filtros aplicados.</dd>
            </div>
            <div>
              <dt>Página</dt>
              <dd>Elementos visibles en la página actual.</dd>
            </div>
          </dl>

          <h5>Métricas experimentales</h5>
          <dl>
            <div>
              <dt><code>httpAttempts</code></dt>
              <dd>Total de solicitudes recibidas por el proxy.</dd>
            </div>
            <div>
              <dt><code>externalHttpRequests</code></dt>
              <dd>Total de envíos realizados hacia los simuladores externos.</dd>
            </div>
            <div>
              <dt><code>externalWriteRequests</code></dt>
              <dd>
                Subconjunto de envíos correspondientes a operaciones de escritura.
              </dd>
            </div>
          </dl>

          <p>
            <strong>Alcance temporal.</strong> Las métricas experimentales
            se calculan exclusivamente dentro de la ventana de medición.
            Los conteos del visor pueden incluir registros anteriores o
            posteriores a dicha ventana.
          </p>
        </section>

        <section aria-labelledby="traffic-help-responses">
          <h4 id="traffic-help-responses">
            Respuestas y procesamiento de solicitudes
          </h4>

          <h5>Clasificación de las respuestas</h5>
          <dl>
            <div>
              <dt>Simulador</dt>
              <dd>Respuesta HTTP recibida desde el simulador OTA.</dd>
            </div>
            <div>
              <dt>Proxy</dt>
              <dd>Respuesta HTTP generada directamente por el proxy.</dd>
            </div>
            <div>
              <dt>Descartada</dt>
              <dd>Respuesta descartada por el proxy durante el procesamiento.</dd>
            </div>
          </dl>

          <p>
            El detalle de cada solicitud conserva todas las respuestas
            registradas durante su procesamiento.
          </p>

          <h5>Interpretación de los registros</h5>
          <dl>
            <div>
              <dt>Código de estado HTTP</dt>
              <dd>
                Los códigos <code>4xx</code> y <code>5xx</code> representan
                errores HTTP. La identificación de un fallo inyectado requiere
                verificar los criterios experimentales correspondientes.
              </dd>
            </div>
            <div>
              <dt>No aplica</dt>
              <dd>
                Evento sin respuesta HTTP propia, como la recepción o
                la finalización de una solicitud.
              </dd>
            </div>
            <div>
              <dt>Regla asociada</dt>
              <dd>
                El identificador <code>faultId</code> vincula un evento
                con una regla de inyección de fallos.
              </dd>
            </div>
            <div>
              <dt>Finalización</dt>
              <dd>
                El evento <code>finish</code> registra el final del
                procesamiento de la solicitud en el proxy.
              </dd>
            </div>
            <div>
              <dt>Duración observada</dt>
              <dd>
                Intervalo de tiempo comprendido entre la recepción
                (<code>ingress</code>) y la finalización (<code>finish</code>)
                de la solicitud en el proxy.
              </dd>
            </div>
          </dl>

          <h5>Limitaciones de interpretación</h5>
          <ul>
            <li>
              La presencia de una regla asociada no garantiza su aplicación
              efectiva.
            </li>
            <li>
              La finalización del procesamiento en el proxy no garantiza
              la recepción de la respuesta por parte del cliente.
            </li>
            <li>
              La duración observada en el proxy no representa el tiempo
              de sincronización ni de recuperación.
            </li>
            <li>
              La proximidad temporal entre solicitudes dirigidas al mismo
              endpoint resulta insuficiente para determinar si corresponden
              a reintentos internos de la estrategia.
            </li>
          </ul>
        </section>

        <section aria-labelledby="traffic-help-faults">
          <h4 id="traffic-help-faults">
            Criterios de identificación de fallos inyectados
          </h4>

          <p>
            El Experiment Runner determina la aplicación de cada regla de
            inyección de fallos mediante los eventos registrados por el proxy.
          </p>

          <h5>Criterios de aplicación</h5>
          <dl>
            <div>
              <dt>
                Respuesta HTTP inyectada
                <code>http429 / http5xx</code>
              </dt>
              <dd>
                Registro de un evento <code>proxy_response</code> asociado
                a la regla.
              </dd>
            </div>
            <div>
              <dt>
                Duplicación
                <code>duplicate</code>
              </dt>
              <dd>
                Registro de un envío <code>forward</code> con{" "}
                <code>copy=2</code> asociado a la regla.
              </dd>
            </div>
            <div>
              <dt>
                Descarte de respuesta
                <code>unknown</code>
              </dt>
              <dd>
                Registro de un evento <code>response_discarded</code>{" "}
                asociado a la regla.
              </dd>
            </div>
            <div>
              <dt>
                Reordenamiento
                <code>reorder</code>
              </dt>
              <dd>
                Una solicitud con un Request ID superior, dirigida al mismo
                destino, método HTTP y ruta, registra un envío anterior al
                primer envío de la solicitud retenida.
              </dd>
            </div>
            <div>
              <dt>
                Indisponibilidad
                <code>unavailable</code>
              </dt>
              <dd>
                Registro de un evento <code>ingress</code> asociado a la regla.
              </dd>
            </div>
            <div>
              <dt>
                Tiempo de espera
                <code>timeout</code>
              </dt>
              <dd>
                Registro de un evento <code>ingress</code> asociado a la regla.
              </dd>
            </div>
            <div>
              <dt>
                Latencia
                <code>latency</code>
              </dt>
              <dd>
                Registro de un evento <code>ingress</code> asociado a la regla.
              </dd>
            </div>
          </dl>

          <h5>Consideraciones metodológicas</h5>
          <ul>
            <li>
              La aplicación queda indeterminada cuando la configuración
              disponible es insuficiente o el tipo de fallo es desconocido.
            </li>
            <li>
              Para los fallos temporales, el criterio de aplicación se basa
              en la recepción de la solicitud. La magnitud de la demora
              requiere una verificación adicional.
            </li>
            <li>
              Una misma aplicación de fallo puede generar múltiples eventos
              en el registro de tráfico.
            </li>
          </ul>

          <h5>Fuentes de datos</h5>
          <dl>
            <div>
              <dt><code>traffic.jsonl</code></dt>
              <dd>Registro individual de eventos del proxy.</dd>
            </div>
            <div>
              <dt><code>metrics.json.faults</code></dt>
              <dd>Resultados agregados de la inyección de fallos.</dd>
            </div>
            <div>
              <dt><code>faults.csv</code></dt>
              <dd>Resultados agregados de fallos en formato tabular.</dd>
            </div>
          </dl>
        </section>
      </div>
    </details>
  );
}