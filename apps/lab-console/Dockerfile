FROM node:24.15.0-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY index.html tsconfig.json vite.config.ts ./
COPY src/ ./src/
RUN npm run build

FROM nginx:1-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --chmod=755 40-deployment.sh /docker-entrypoint.d/40-deployment.sh
COPY --from=build /app/dist/ /usr/share/nginx/html/
