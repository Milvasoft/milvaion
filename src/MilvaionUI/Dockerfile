# The dashboard on its own, for hosting it apart from the API (see deploy/compose/split.yml and the Helm chart's ui
# section). Build from the repository root:
#   docker build -f src/MilvaionUI/Dockerfile -t milvasoft/milvaion-ui:local .
# The API image keeps serving the dashboard itself; this image is only for a separate dashboard host.

# ============================================
# Stage 1: build the dashboard
# ============================================
FROM node:20-alpine AS build

WORKDIR /app

COPY ["src/MilvaionUI/package.json", "src/MilvaionUI/package-lock.json", "./"]
RUN npm ci --silent

COPY ["src/MilvaionUI/", "./"]

# Built with a placeholder for the base path, put in at container start from MILVAION_BASE_PATH.
# Must stay in step with RuntimeBasePathAssets.Placeholder and docker/40-milvaion-ui.sh.
ENV VITE_BASE_PATH=/__MILVAION_BASE__
RUN rm -rf dist && npm run build

# ============================================
# Stage 2: nginx, unprivileged (UID 101), port 8080
# ============================================
FROM nginxinc/nginx-unprivileged:1.29-alpine AS final

USER root

COPY --from=build /app/dist /opt/milvaion-ui
COPY --chmod=0555 ["src/MilvaionUI/docker/40-milvaion-ui.sh", "/docker-entrypoint.d/40-milvaion-ui.sh"]

# The site and the dashboard copy are written at start: both folders belong to the nginx user. With a read-only root
# filesystem, mount empty volumes on /usr/share/nginx/html, /etc/nginx/conf.d, /tmp and /var/cache/nginx.
RUN rm -f /etc/nginx/conf.d/default.conf \
    && chmod -R a-w /opt/milvaion-ui \
    && chown -R 101:0 /usr/share/nginx/html /etc/nginx/conf.d \
    && chmod -R g+w /usr/share/nginx/html /etc/nginx/conf.d

USER 101

ENV MILVAION_BASE_PATH="" \
    MILVAION_API_UPSTREAM="" \
    MILVAION_API_URL="" \
    MILVAION_PROXY_HOOKS="true" \
    MILVAION_PROXY_MCP="true" \
    MILVAION_PROXY_METRICS="false" \
    MILVAION_MAX_BODY_SIZE="0" \
    MILVAION_SECURITY_HEADERS="true"

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
  CMD wget -q -O /dev/null http://127.0.0.1:8080/healthz || exit 1
