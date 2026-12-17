# Static console behind the API gateway. Build from this folder:  docker build -t edgeai/console .
FROM node:24-alpine AS build
WORKDIR /src
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npx ng build

FROM nginxinc/nginx-unprivileged:1.29-alpine
# Security fixes that are newer than the base image.
USER root
RUN apk upgrade --no-cache
USER 101
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/edge-ai-dashboard/browser /usr/share/nginx/html
