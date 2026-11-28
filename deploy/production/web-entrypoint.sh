#!/bin/sh
set -eu

# Only this validated origin is inserted into Caddy's configuration.
url=${DICTATIA_MAP_TILE_URL:-}
credit=${DICTATIA_MAP_TILE_ATTRIBUTION:-}
export DICTATIA_PUBLIC_TILE_URL='' DICTATIA_PUBLIC_TILE_ATTRIBUTION=''
export DICTATIA_PUBLIC_TILE_ORIGIN='' DICTATIA_PUBLIC_TILE_INVALID=false

if [ -n "$url$credit" ]; then
    authority=${url#https://}
    authority=${authority%%/*}
    path=${url#https://"$authority"}
    host=${authority%%:*}
    port=${authority#"$host"}
    label='[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?'
    domain="^($label\.)+[A-Za-z]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?$"
    coordinate_free=$(printf '%s' "$path" | sed -e 's/{z}//g' -e 's/{x}//g' -e 's/{y}//g')
    normal_credit=$(printf '%s' "$credit" | LC_ALL=C tr -d '[:cntrl:]<>')
    port_number=${port#:}

    if [ "$url" = "https://$authority$path" ] && [ "${#url}" -le 2048 ] &&
        [ "$(printf '%s' "$url" | LC_ALL=C tr -d '[:cntrl:]')" = "$url" ] &&
        [ "${#host}" -le 253 ] && printf '%s' "$host" | grep -Eq "$domain" &&
        { [ -z "$port" ] || { [ "$port" = ":$port_number" ] &&
            printf '%s' "$port_number" | grep -Eq '^[1-9][0-9]{0,4}$' &&
            [ "$port_number" -le 65535 ]; }; } &&
        printf '%s' "$coordinate_free" | grep -Eq '^/[A-Za-z0-9._~/%-]*$' &&
        [ "$path" != "${path#*'{z}'}" ] && [ "$path" != "${path#*'{x}'}" ] && [ "$path" != "${path#*'{y}'}" ] &&
        [ "$normal_credit" = "$credit" ] &&
        [ "$(printf '%s' "$credit" | wc -c)" -le 200 ] &&
        printf '%s' "$credit" | grep -q '[^[:space:]]'; then
        export DICTATIA_PUBLIC_TILE_URL="$url" DICTATIA_PUBLIC_TILE_ATTRIBUTION="$credit"
        export DICTATIA_PUBLIC_TILE_ORIGIN="https://$authority"
    else
        export DICTATIA_PUBLIC_TILE_INVALID=true
        printf '%s\n' 'Map tiles disabled because public configuration is incomplete or invalid.' >&2
    fi
fi

exec "$@"
