#!/usr/bin/env bash
set -euo pipefail

[[ "$GITHUB_EVENT_NAME" == workflow_dispatch && "$SOURCE_SHA" =~ ^[0-9a-f]{40}$ ]]
[[ "$(git rev-parse HEAD)" == "$SOURCE_SHA" ]]
writer=${GHCR_CANDIDATE_TOKEN:?Configure the owner package credential in the protected environment}
unset GHCR_CANDIDATE_TOKEN
[[ "$writer" =~ ^ghp_[A-Za-z0-9]+$ ]]
owner=${GITHUB_REPOSITORY_OWNER,,}
tag="candidate-${SOURCE_SHA:0:12}-${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}"
work=$(mktemp -d)
trap 'docker logout ghcr.io >/dev/null 2>&1 || true; rm -rf -- "$work"' EXIT

github_status() {
    printf 'header = "Authorization: Bearer %s"\n' "$writer" | \
        curl --disable --config - --silent --show-error --max-time 30 \
        -H 'Accept: application/vnd.github+json' -D "$work/github.headers" \
        -o "$work/github.json" -w '%{http_code}' "https://api.github.com/$1"
}

check_package() {
    local name=$1 missing_allowed=$2 status
    status=$(github_status "user/packages/container/$name")
    if [[ "$status" == 404 && "$missing_allowed" == true ]]; then
        printf '%s is new. Using the private default for first publication to a personal namespace.\n' "$name"
        return
    fi
    if [[ "$status" != 200 ]] || ! jq -e --arg owner "$owner" --arg name "$name" \
        '.owner.login == $owner and .name == $name and .visibility == "private" and .repository == null' \
        "$work/github.json" >/dev/null; then
        printf '%s failed the private, unlinked package check.\n' "$name" >&2
        return 1
    fi
}

verify_platforms() {
    docker buildx imagetools inspect --raw "$1" | jq -ce '
        [.manifests[] | select(.platform.os == "linux" and (.platform.architecture == "amd64" or .platform.architecture == "arm64"))
         | {key: .platform.architecture, value: .digest}]
        | if (map(.key) | sort) == ["amd64", "arm64"] then from_entries else error("Expected both platforms") end
        | if all(.[]; test("^sha256:[0-9a-f]{64}$")) then . else error("Invalid platform digest") end'
}

deny_anonymous_pull() {
    local name=$1 digest=$2 status bearer
    status=$(curl --disable --silent --show-error --max-time 30 -o "$work/anonymous.json" -w '%{http_code}' \
        --get --data-urlencode 'service=ghcr.io' --data-urlencode "scope=repository:$owner/$name:pull" https://ghcr.io/token)
    case "$status" in
        401|403) return ;;
        200) bearer=$(jq -er '.token // .access_token | select(type == "string" and length > 0)' "$work/anonymous.json") ;;
        *) printf '%s anonymous token check was inconclusive.\n' "$name" >&2; return 1 ;;
    esac
    status=$(printf 'header = "Authorization: Bearer %s"\n' "$bearer" | \
        curl --disable --config - --silent --show-error --max-time 30 -o /dev/null -w '%{http_code}' \
        -H 'Accept: application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json' \
        "https://ghcr.io/v2/$owner/$name/manifests/$digest")
    case "$status" in
        401|403|404) return ;;
        *) printf '%s anonymous manifest check was rejected as unsafe or inconclusive.\n' "$name" >&2; return 1 ;;
    esac
}

[[ "$(github_status user)" == 200 ]]
jq -e --arg owner "$owner" '.login == $owner and .type == "User"' "$work/github.json" >/dev/null
scopes=$(sed -n 's/^[Xx]-[Oo][Aa]uth-[Ss]copes:[[:space:]]*//p' "$work/github.headers" | tr -d '\r ')
case "$scopes" in
    write:packages|read:packages,write:packages|write:packages,read:packages) ;;
    *) printf '%s\n' 'Use an owner classic token restricted to package writes and reads.' >&2; exit 1 ;;
esac
[[ "$(github_status 'user/packages?package_type=container&per_page=1')" == 200 ]]
for name in dictatia-api dictatia-web; do check_package "$name" true; done

postgres_digest=$(docker buildx imagetools inspect postgres:17-alpine --format '{{.Manifest.Digest}}')
[[ "$postgres_digest" =~ ^sha256:[0-9a-f]{64}$ ]]
postgres="postgres@$postgres_digest"
postgres_platforms=$(verify_platforms "$postgres")

printf '%s' "$writer" | docker login ghcr.io -u "$owner" --password-stdin
for image in api web; do
    name="dictatia-$image"
    tagged="ghcr.io/$owner/$name:$tag"
    if [[ "$image" == api ]]; then
        build_args=(--target production --file src/backend/Dictatia.Api/Dockerfile)
    else
        build_args=(--file src/frontend/Dockerfile.production)
    fi
    # Clear any source label inherited from a base image to prevent automatic linking.
    docker buildx build --platform linux/amd64,linux/arm64 --provenance=mode=min --metadata-file "$work/build.json" \
        --label org.opencontainers.image.source= \
        --label "org.opencontainers.image.revision=$SOURCE_SHA" \
        --tag "$tagged" --push "${build_args[@]}" .
    digest=$(jq -er '."containerimage.digest"' "$work/build.json")
    [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]]
    [[ "$(docker buildx imagetools inspect "$tagged" --format '{{.Manifest.Digest}}')" == "$digest" ]]
    reference="ghcr.io/$owner/$name@$digest"
    platforms=$(verify_platforms "$reference")
    check_package "$name" false
    deny_anonymous_pull "$name" "$digest"
    jq -n --arg ref "$reference" --argjson platforms "$platforms" \
        '{reference:$ref, platforms:$platforms, visibility:"private", linked_repository:false, anonymous_pull:false}' \
        > "$work/$image.json"
    printf '%s=%s\n' "$image" "$reference" >> "$GITHUB_OUTPUT"
done

mkdir -p "$RUNNER_TEMP/candidate"
jq -n --arg source "$SOURCE_SHA" --arg tag "$tag" --arg pg "$postgres" --argjson pg_platforms "$postgres_platforms" \
    --arg run "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID" \
    --slurpfile api "$work/api.json" --slurpfile web "$work/web.json" \
    '{source_sha:$source, candidate_tag:$tag, workflow_run:$run, images:{api:$api[0], web:$web[0],
      postgres:{reference:$pg, platforms:$pg_platforms}}}' > "$RUNNER_TEMP/candidate/images.json"
printf 'postgres=%s\ntag=%s\n' "$postgres" "$tag" >> "$GITHUB_OUTPUT"
