#!/usr/bin/env python3
"""Inventory official NuGet ILCompiler packages without extracting or installing them."""

import argparse
import concurrent.futures
import hashlib
import io
import json
import urllib.request
import zipfile


DEFAULT_RIDS = (
    "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"
)
FLAT_CONTAINER = "https://api.nuget.org/v3-flatcontainer"


def inspect_package(package_id: str, version: str) -> dict:
    url = f"{FLAT_CONTAINER}/{package_id}/{version}/{package_id}.{version}.nupkg"
    request = urllib.request.Request(url, headers={"User-Agent": "lattice-pgo-audit/1"})
    with urllib.request.urlopen(request, timeout=60) as source:
        payload = source.read()

    with zipfile.ZipFile(io.BytesIO(payload)) as archive:
        entries = archive.infolist()
        profile_files = [
            {
                "path": entry.filename,
                "bytes": entry.file_size,
                "sha256": hashlib.sha256(archive.read(entry)).hexdigest(),
            }
            for entry in entries
            if entry.filename.casefold().endswith(".mibc")
        ]
        mibc_directory_entries = [
            entry.filename
            for entry in entries
            if "mibc" in entry.filename.casefold().split("/")
        ]

    return {
        "package": package_id,
        "version": version,
        "url": url,
        "bytes": len(payload),
        "sha256": hashlib.sha256(payload).hexdigest(),
        "archive_entries": len(entries),
        "mibc_count": len(profile_files),
        "mibc_files": profile_files,
        "mibc_directory_entries": mibc_directory_entries,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default="10.0.15")
    parser.add_argument("--rids", nargs="+", default=DEFAULT_RIDS)
    arguments = parser.parse_args()
    package_ids = ["microsoft.dotnet.ilcompiler"]
    package_ids.extend(f"runtime.{rid}.microsoft.dotnet.ilcompiler" for rid in arguments.rids)

    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as workers:
        results = list(workers.map(lambda package: inspect_package(package, arguments.version), package_ids))
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    main()
