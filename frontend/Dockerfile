FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

FROM nginx:stable-alpine AS runtime
COPY --from=build /app/dist/tracknet/browser /usr/share/nginx/html
COPY nginx/default.conf.template /etc/nginx/templates/default.conf.template
ENV IDENTITY_URL=""
ENV NGINX_ENVSUBST_FILTER="^(API_URL|IDENTITY_URL)$"
EXPOSE 8080
