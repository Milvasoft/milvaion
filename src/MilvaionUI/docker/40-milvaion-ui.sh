#!/bin/sh
# Prepares the dashboard and the nginx site at container start, from these environment variables:
#
#   MILVAION_BASE_PATH       Prefix the dashboard is served under, e.g. /milvaion. Empty (default) for the root.
#   MILVAION_API_UPSTREAM    Address nginx forwards the API's routes to, e.g. http://milvaion-api:5000 (scheme, host and
#                            port only). The browser then talks to this container alone and the API need not be public.
#   MILVAION_API_URL         Public address of the API, for when the browser calls it directly (another host or port),
#                            e.g. https://api.example.com. Needs CORS on the API. Leave empty with MILVAION_API_UPSTREAM.
#   MILVAION_PROXY_HOOKS     true (default) to forward workflow webhooks (/hooks/...) to the API.
#   MILVAION_PROXY_MCP       true (default) to forward the MCP endpoint (/mcp) to the API.
#   MILVAION_PROXY_METRICS   false (default): /api/metrics is not forwarded. Prometheus should scrape the API directly.
#   MILVAION_MAX_BODY_SIZE   Largest request body nginx passes on (nginx size, default 0 = no limit, the API decides).
#   MILVAION_SECURITY_HEADERS true (default) to send X-Frame-Options, frame-ancestors, nosniff and Referrer-Policy.
#
# The built files stay untouched in /opt/milvaion-ui; each start writes a fresh copy, so the same container can be
# restarted with another base path.
set -eu

fail() {
    echo "milvaion-ui: $*" >&2
    exit 1
}

is_true() {
    case "$(printf '%s' "${1:-}" | tr '[:upper:]' '[:lower:]')" in
        true|1|yes|on) return 0 ;;
        *) return 1 ;;
    esac
}

SOURCE=/opt/milvaion-ui
HTML=/usr/share/nginx/html
SITE=/etc/nginx/conf.d/milvaion-ui.conf
HEADERS=/etc/nginx/conf.d/milvaion-headers.inc
PLACEHOLDER=/__MILVAION_BASE__

# --- Base path: "" or "/a/b", no trailing slash --------------------------------------------------------------------
BASE=$(printf '%s' "${MILVAION_BASE_PATH:-}" | sed -e 's#/*$##')
case "$BASE" in
    ""|/*) ;;
    *) BASE="/$BASE" ;;
esac
[ -z "$BASE" ] || printf '%s\n' "$BASE" | grep -Eq '^(/[A-Za-z0-9._~-]+)+$' || fail "MILVAION_BASE_PATH '$BASE' is not a path prefix (letters, digits, . _ ~ - and /)."

# --- API addresses ----------------------------------------------------------------------------------------------------
UPSTREAM=$(printf '%s' "${MILVAION_API_UPSTREAM:-}" | sed -e 's#/*$##')
API_URL=$(printf '%s' "${MILVAION_API_URL:-}" | sed -e 's#/*$##')

if [ -n "$UPSTREAM" ]; then
    printf '%s\n' "$UPSTREAM" | grep -Eq '^https?://[A-Za-z0-9.-]+(:[0-9]{1,5})?$|^https?://\[[0-9A-Fa-f:.]+\](:[0-9]{1,5})?$' \
        || fail "MILVAION_API_UPSTREAM must be scheme, host and port only, e.g. http://milvaion-api:5000. The API keeps the dashboard's base path."
fi

if [ -n "$API_URL" ]; then
    printf '%s\n' "$API_URL" | grep -Eq '^https?://[][A-Za-z0-9.:-]+(/[A-Za-z0-9._~/-]*)?$' \
        || fail "MILVAION_API_URL must be an absolute http(s) address, e.g. https://api.example.com."
fi

if [ -z "$UPSTREAM" ] && [ -z "$API_URL" ]; then
    fail "Set MILVAION_API_UPSTREAM (this container forwards to the API) or MILVAION_API_URL (the browser calls the API directly)."
fi

BODY_SIZE="${MILVAION_MAX_BODY_SIZE:-0}"
printf '%s\n' "$BODY_SIZE" | grep -Eq '^[0-9]+[kKmMgG]?$' || fail "MILVAION_MAX_BODY_SIZE '$BODY_SIZE' is not an nginx size (e.g. 0, 100m)."

# --- Dashboard files -------------------------------------------------------------------------------------------------
[ -f "$SOURCE/index.html" ] || fail "$SOURCE/index.html is missing; the image was built without the dashboard."

find "$HTML" -mindepth 1 -delete 2>/dev/null || true
mkdir -p "$HTML$BASE"
cp -R "$SOURCE/." "$HTML$BASE/"
# The source is read-only and cp keeps its modes: the copy is rewritten below.
chmod -R u+w "$HTML$BASE"

# The bundle is built with a placeholder for the base path; put the real one in. Never a trailing slash: the
# placeholder is always followed by one ("/__MILVAION_BASE__/assets/..."), so the root collapses to "/assets/...".
find "$HTML$BASE" -type f \( -name '*.html' -o -name '*.js' -o -name '*.css' -o -name '*.webmanifest' -o -name '*.json' \) \
    -exec sed -i "s#$PLACEHOLDER#$BASE#g" {} +

# Read by the dashboard before it starts (services/runtimeConfig.js). The values were checked above, so they need no
# escaping inside the quotes.
cat > "$HTML$BASE/config.js" <<EOF
window.__MILVAION_CONFIG__ = { basePath: "$BASE", apiUrl: "$API_URL" };
EOF

# --- nginx site --------------------------------------------------------------------------------------------------------
if is_true "${MILVAION_SECURITY_HEADERS:-true}"; then
    cat > "$HEADERS" <<'EOF'
add_header X-Content-Type-Options "nosniff" always;
add_header X-Frame-Options "DENY" always;
add_header Content-Security-Policy "frame-ancestors 'none'" always;
add_header Referrer-Policy "no-referrer" always;
EOF
else
    : > "$HEADERS"
fi

# Resolved per request, so nginx starts even while the API is not up yet and follows a moved service address.
RESOLVER=$(awk '/^nameserver/ { print $2; exit }' /etc/resolv.conf 2>/dev/null || true)
case "$RESOLVER" in
    *:*) RESOLVER="[$RESOLVER]" ;;
esac
[ -n "$RESOLVER" ] || RESOLVER=127.0.0.11

proxy_location() {
    # $1: location match, $2: extra directives
    cat <<EOF

    location $1 {
        include $HEADERS;
        set \$milvaion_api "$UPSTREAM";
        proxy_pass \$milvaion_api;
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$milvaion_forwarded_proto;
        proxy_set_header X-Forwarded-Host \$host;
        proxy_ssl_server_name on;
        # Streams (the assistant, live logs) pass through as they come.
        proxy_buffering off;
        proxy_request_buffering off;
$2
    }
EOF
}

{
    cat <<EOF
# Written by 40-milvaion-ui.sh at container start. Do not edit: the next start replaces it.
map \$http_x_forwarded_proto \$milvaion_forwarded_proto {
    default \$http_x_forwarded_proto;
    ""      \$scheme;
}

map \$http_upgrade \$milvaion_connection_upgrade {
    default upgrade;
    ""      "";
}

server {
    listen 8080;
    server_name _;
    root $HTML;
    server_tokens off;
    absolute_redirect off;
    client_max_body_size $BODY_SIZE;
    resolver $RESOLVER valid=30s ipv6=off;

    include $HEADERS;

    location = /healthz {
        access_log off;
        default_type text/plain;
        return 200 "ok\n";
    }

    # Decides which release the browser runs: always revalidated.
    location ~ ^$BASE/(config\.js|sw\.js|registerSW\.js|manifest\.webmanifest|index\.html)\$ {
        include $HEADERS;
        add_header Cache-Control "no-cache, max-age=0, must-revalidate" always;
        try_files \$uri =404;
    }

    # Hashed file names: cached for a year.
    location $BASE/assets/ {
        include $HEADERS;
        add_header Cache-Control "public, max-age=31536000, immutable" always;
        try_files \$uri =404;
    }

    # Dashboard routes fall back to the shell.
    location $BASE/ {
        try_files \$uri \$uri/ $BASE/index.html;
    }
EOF

    if [ -n "$BASE" ]; then
        cat <<EOF

    location = $BASE {
        return 301 $BASE/;
    }

    location = / {
        return 302 $BASE/;
    }
EOF
    fi

    if [ -n "$UPSTREAM" ]; then
        if ! is_true "${MILVAION_PROXY_METRICS:-false}"; then
            cat <<EOF

    # The metrics endpoint answers by caller network, and every call through here comes from this container.
    location = $BASE/api/metrics {
        return 404;
    }
EOF
        fi

        proxy_location "^~ $BASE/api/" "        proxy_read_timeout 300s;"
        proxy_location "^~ $BASE/hubs/" "        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection \$milvaion_connection_upgrade;
        proxy_read_timeout 3600s;
        proxy_send_timeout 3600s;"

        if is_true "${MILVAION_PROXY_HOOKS:-true}"; then
            proxy_location "^~ $BASE/hooks/" "        proxy_read_timeout 120s;"
        fi

        if is_true "${MILVAION_PROXY_MCP:-true}"; then
            proxy_location "~ ^$BASE/mcp(/|\$)" "        proxy_read_timeout 3600s;"
        fi
    fi

    echo "}"
} > "$SITE"

echo "milvaion-ui: base path '${BASE:-/}', API $( [ -n "$UPSTREAM" ] && echo "forwarded to $UPSTREAM" || echo "called directly at $API_URL" )."
