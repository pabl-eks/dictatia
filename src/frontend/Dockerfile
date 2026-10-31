# syntax=docker/dockerfile:1.7

FROM node:24-alpine
WORKDIR /app

# Use the standard public trust store by default. When the corporate overlay
# is active, apk uses the mounted public root only to bootstrap its package
# download; the root is then installed into the normal trust store.
RUN --mount=type=secret,id=corporate_ca,target=/run/secrets/corporate_ca,required=false \
    set -eu; \
    if [ -s /run/secrets/corporate_ca ]; then \
        SSL_CERT_FILE=/run/secrets/corporate_ca apk add --no-cache ca-certificates; \
        cp /run/secrets/corporate_ca /usr/local/share/ca-certificates/dictatia-corporate-root.crt; \
    else \
        apk add --no-cache ca-certificates; \
    fi; \
    update-ca-certificates

COPY src/frontend/package*.json ./
# npm uses the image trust store so both public and optional corporate roots
# are handled without disabling certificate validation.
RUN npm config set cafile /etc/ssl/certs/ca-certificates.crt \
    && npm ci
COPY src/frontend/ ./
EXPOSE 5173
CMD ["npm", "run", "dev", "--", "--host", "0.0.0.0"]
