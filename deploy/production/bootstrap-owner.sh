#!/bin/sh
set -eu
set +x
umask 077

work=$(mktemp -d)
trap 'rm -f "$work/cookies" "$work/headers"; rmdir "$work"' EXIT
base=http://localhost:8080/api/v1/auth
csrf=$(curl --disable --fail --silent --show-error --noproxy '*' --max-time 10 --cookie-jar "$work/cookies" "$base/csrf")
token=$(printf '%s' "$csrf" | sed -n 's/.*"token":"\([A-Za-z0-9_-][A-Za-z0-9_-]*\)".*/\1/p')
if [ -z "$token" ]; then
    printf '%s\n' 'Owner setup could not retrieve a CSRF token.' >&2
    exit 1
fi

printf 'X-CSRF-TOKEN: %s\n' "$token" > "$work/headers"
status=$(curl --disable --silent --show-error --noproxy '*' --max-time 30 --cookie "$work/cookies" \
    --header "@$work/headers" --header 'Content-Type: application/json' \
    --data-binary @- --output /dev/null --write-out '%{http_code}' "$base/bootstrap")
printf 'Owner setup HTTP status: %s\n' "$status"
test "$status" = 201
