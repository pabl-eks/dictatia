"""Verify local Buildx OCI exports without publishing them."""

import hashlib
import json
import sys
import tarfile
from pathlib import Path

TARGETS = {"linux/amd64", "linux/arm64"}

for name in sys.argv[1:]:
    with tarfile.open(name) as archive:
        def read_bytes(path):
            with archive.extractfile(path) as entry:
                return entry.read()

        def read_blob(digest):
            payload = read_bytes("blobs/" + digest.replace(":", "/"))
            if "sha256:" + hashlib.sha256(payload).hexdigest() != digest:
                raise SystemExit(f"{name}: digest mismatch for {digest}")
            return json.loads(payload)

        root_bytes = read_bytes("index.json")
        root = json.loads(root_bytes)["manifests"]
        if len(root) == 1 and root[0]["mediaType"].endswith((".index.v1+json", ".list.v2+json")):
            index = root[0]["digest"]
            descriptors = read_blob(index)["manifests"]
        else:
            index = "sha256:" + hashlib.sha256(root_bytes).hexdigest()
            descriptors = root
        platforms = {}
        compressed_layer_bytes = {}
        for item in descriptors:
            platform = item.get("platform", {})
            key = f"{platform.get('os')}/{platform.get('architecture')}"
            if key in TARGETS:
                if key in platforms:
                    raise SystemExit(f"{name}: duplicate {key}")
                manifest = read_blob(item["digest"])
                config = read_blob(manifest["config"]["digest"])
                if f"{config.get('os')}/{config.get('architecture')}" != key:
                    raise SystemExit(f"{name}: config does not match {key}")
                labels = config.get("config", {}).get("Labels") or {}
                if labels.get("org.opencontainers.image.source"):
                    raise SystemExit(f"{name}: {key} contains a source repository link")
                platforms[key] = item["digest"]
                compressed_layer_bytes[key] = sum(layer["size"] for layer in manifest["layers"])
        if platforms.keys() != TARGETS:
            raise SystemExit(f"{name}: expected {TARGETS}, found {platforms.keys()}")
        print(f"{Path(name).name}: index={index} platforms={json.dumps(platforms, sort_keys=True)} "
              f"compressed_layer_bytes={json.dumps(compressed_layer_bytes, sort_keys=True)}")
