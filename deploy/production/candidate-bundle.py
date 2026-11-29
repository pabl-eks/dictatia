"""Assemble the source-free installation bundle from a checked-out revision."""

import argparse
import json
import re
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


IMAGE_KEYS = {
    "api": "DICTATIA_API_IMAGE",
    "web": "DICTATIA_WEB_IMAGE",
    "postgres": "DICTATIA_POSTGRES_IMAGE",
}
INDEX_DIGEST = r"@sha256:[0-9a-f]{64}"


def build(output, report=None):
    source = Path(__file__).resolve().parent
    template = (source / ".env.example").read_text(encoding="utf-8")
    if report:
        metadata = json.loads(report.read_text(encoding="utf-8"))
        for name, key in IMAGE_KEYS.items():
            reference = metadata["images"][name]["reference"]
            repository = "postgres" if name == "postgres" else rf"ghcr\.io/[a-z0-9-]+/dictatia-{name}"
            if not re.fullmatch(repository + INDEX_DIGEST, reference):
                raise ValueError(f"Invalid immutable reference for {name}")
            template, count = re.subn(rf"^{key}=.*$", f"{key}={reference}", template, flags=re.MULTILINE)
            if count != 1:
                raise ValueError(f"Expected one entry for {key}")

    with ZipFile(output, "w", ZIP_DEFLATED) as bundle:
        bundle.write(source / "compose.yaml", "compose.yaml")
        bundle.writestr(".env.example", template)
        bundle.write(source / "api.env.example", "api.env.example")
        guide = (source / "README.md").read_text(encoding="utf-8").split("\n## Verify without publishing\n", 1)[0]
        bundle.writestr("README.md", guide.rstrip() + "\n")
        if report:
            bundle.write(report, "images.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    build(args.output, args.report)
