FROM node:24.21.0-bookworm-slim AS build
WORKDIR /src
RUN npm install --global npm@11.19.0
COPY frontend/package*.json frontend/.npmrc ./
RUN npm ci
COPY frontend/ ./
# Same-origin URLs; no credentials or deployment secrets in the browser bundle.
ENV VITE_API_BASE_URL=""
RUN npm run build

FROM nginx:1.28.0-alpine AS runtime
COPY frontend/nginx.conf /etc/nginx/nginx.conf
COPY --from=build /src/dist /usr/share/nginx/html
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=5s --retries=6 CMD wget -q -O /dev/null http://127.0.0.1:8080/health/web || exit 1
