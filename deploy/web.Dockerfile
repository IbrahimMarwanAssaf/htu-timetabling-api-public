# The public web server of the Azure copy (D-75): Caddy with the built frontend.
# Build context: deploy/. The frontend comes from the named context 'frontend' (the partner's repository,
# htu-timetabling/frontend), which is only read: its source is never changed. Only the files the build needs are
# copied, so its .env.local and node_modules stay out.
FROM node:24-alpine AS build
# The pnpm version the partner uses (pnpm --version on the development laptop, 20-12-2026).
ARG PNPM_VERSION=12.21.0
RUN npm install -g pnpm@${PNPM_VERSION}
WORKDIR /web
COPY --from=frontend package.json pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY --from=frontend index.html tsconfig.json vite.config.ts ./
COPY --from=frontend public/ public/
COPY --from=frontend src/ src/
# API mode on the same origin: the browser calls /api on this domain, so the SameSite=Strict cookies work (D-32).
ENV VITE_DATA_SOURCE=api \
    VITE_API_BASE_URL=/api
RUN pnpm build

FROM caddy:2-alpine
COPY Caddyfile /etc/caddy/Caddyfile
COPY --from=build /web/dist /srv
