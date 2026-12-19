# Static console. Build from this folder:  docker build -t edgeai/console .
#   NGINX_CONF=nginx.conf          behind the API gateway (default)
#   NGINX_CONF=nginx.portal.conf   the console is the public entry itself and passes /api on to the backend
FROM node:24-alpine AS build
WORKDIR /src
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npx ng build

# The image runs nginx as user 101 and never as root.
FROM nginxinc/nginx-unprivileged:1.31-alpine
# Security fixes of Alpine packages that came out after the base image was built (the image scan of the pipeline
# refuses a critical vulnerability that has a fix).
USER root
RUN apk upgrade --no-cache
ARG NGINX_CONF=nginx.conf
COPY ${NGINX_CONF} /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/edge-ai-dashboard/browser /usr/share/nginx/html
USER 101
HEALTHCHECK --interval=10s --timeout=5s --retries=6 CMD ["wget", "-qO", "/dev/null", "http://127.0.0.1:8080/"]
