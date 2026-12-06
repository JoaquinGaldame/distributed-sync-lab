import { defineConfig, type Plugin, type ProxyOptions, type ViteDevServer } from 'vite';

const pmsReadRoutes = /^\/api\/pms\/(?:health|channels|changes|publications|publication-operations|experimental-scenarios\/pms-v1\/status|properties(?:\/[^/?#]+(?:\/(?:operational-summary|resources|rates|reservations|maintenance-orders|calendar|operational-changes|experimental-provenance|publications(?:\/[0-9]+\/operations)?))?)?)(?:\?.*)?$/;
const offline = process.env.LAB_CONSOLE_OFFLINE === '1';
const origin = offline ? undefined : process.env.LAB_CONSOLE_ORIGIN;

function localApi(): Plugin {
  function install(middlewares: ViteDevServer['middlewares']) {
    middlewares.use((request, response, next) => {
      const url = request.url ?? '';
      if (!url.startsWith('/api/')) return next();
      const pmsRequest = url.startsWith('/api/pms/');
      if (!offline && pmsRequest && request.method === 'GET' && pmsReadRoutes.test(url)) return next();

      const code = offline ? 'offline_preview' : pmsRequest ? 'read_route_not_allowed' : 'local_pms_only';
      response.writeHead(code === 'read_route_not_allowed' ? 405 : 503, {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store',
      });
      response.end(JSON.stringify({ error: { code } }));
    });
  }
  return {
    name: 'lab-console-local-api',
    configureServer: server => install(server.middlewares),
    configurePreviewServer: server => install(server.middlewares),
  };
}

const proxy: Record<string, string | ProxyOptions> | undefined = offline ? undefined : origin ? { '/api/': { target: origin } } : {
  '/api/pms/': {
    target: process.env.LAB_PMS_ORIGIN ?? 'http://localhost:5080',
    rewrite: (path: string) => path.slice('/api/pms'.length),
  },
};

export default defineConfig({
  plugins: origin ? [] : [localApi()],
  server: { host: '127.0.0.1', port: 5174, strictPort: true, proxy },
  preview: { host: '127.0.0.1', port: 4173, strictPort: true, proxy },
});
