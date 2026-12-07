import { defineConfig, type Plugin, type ProxyOptions, type ViteDevServer } from 'vite';

const offline = process.env.LAB_CONSOLE_OFFLINE === '1';
const origin = offline ? undefined : process.env.LAB_CONSOLE_ORIGIN;

function localApi(): Plugin {
  function install(middlewares: ViteDevServer['middlewares']) {
    middlewares.use((request, response, next) => {
      const url = request.url ?? '';
      if (url.split('?')[0] === '/deployment.js') {
        response.writeHead(200, { 'Content-Type': 'text/javascript; charset=utf-8', 'Cache-Control': 'no-store' });
        response.end('window.LAB_DEPLOYMENT = {};');
        return;
      }
      if (!url.startsWith('/api/')) return next();
      const code = offline ? 'offline_preview' : 'deployment_not_configured';
      response.writeHead(503, {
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

// Identity and all three APIs must come from the same deployment gateway.
const proxy: Record<string, string | ProxyOptions> | undefined = origin ? {
  '/api/': { target: origin },
  '/deployment.js': { target: origin },
} : undefined;

export default defineConfig({
  plugins: origin ? [] : [localApi()],
  server: { host: '127.0.0.1', port: 5174, strictPort: true, proxy },
  preview: { host: '127.0.0.1', port: 4173, strictPort: true, proxy },
});
