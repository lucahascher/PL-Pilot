FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json .npmrc ./
RUN npm ci --no-fund --no-audit
COPY . .
# Public address of the site, for the canonical URL and Open Graph tags (optional)
ARG VITE_SITE_URL=""
ENV VITE_SITE_URL=$VITE_SITE_URL
# changes with every workflow run: the build reads the newest release (version and SHA-256 of the zip) from GitHub,
# so this step must run again even when the site's files are unchanged
ARG BUILD_ID=""
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.30-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/build /usr/share/nginx/html
