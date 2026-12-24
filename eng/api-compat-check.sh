#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet_command="${DOTNET:-dotnet}"
skip_solution_build=false
if [[ "${1:-}" == "--no-build" ]]; then
    skip_solution_build=true
fi

baseline_version="$(tr -d '[:space:]' < "$repo_root/eng/stable-api-baseline.txt")"
if [[ -z "$baseline_version" ]]; then
    echo "eng/stable-api-baseline.txt must contain a NuGet package version." >&2
    exit 1
fi

work_dir="$(mktemp -d)"
trap 'rm -rf "$work_dir"' EXIT
candidates="$work_dir/candidates"
baseline="$work_dir/baseline"
tool_dir="$work_dir/tools"
mkdir -p "$candidates" "$baseline" "$tool_dir"

if [[ "$skip_solution_build" != true ]]; then
    "$dotnet_command" restore "$repo_root/NetMetric.sln" --locked-mode \
        -p:ContinuousIntegrationBuild=true --verbosity quiet
    "$dotnet_command" build "$repo_root/NetMetric.sln" -c Release --no-restore \
        -p:ContinuousIntegrationBuild=true --verbosity quiet
fi

"$dotnet_command" pack "$repo_root/NetMetric.sln" -c Release --no-build --no-restore \
    -p:ContinuousIntegrationBuild=true -o "$candidates" --verbosity quiet

sdk_version="$(python3 - "$repo_root/global.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    print(json.load(source)["sdk"]["version"])
PY
)"
"$dotnet_command" tool install Microsoft.DotNet.ApiCompat.Tool --version "$sdk_version" \
    --tool-path "$tool_dir" --verbosity quiet

python3 - "$repo_root" "$candidates" "$baseline" "$baseline_version" <<'PY'
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import urlopen
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import sys

repo_root, candidates, baseline = map(Path, sys.argv[1:4])
version = sys.argv[4]
expected = {path.stem.lower() for path in (repo_root / "src").glob("*/*.csproj")}
packages = list(candidates.glob("*.nupkg"))
actual = set()

def package_id(path):
    with ZipFile(path) as archive:
        nuspec = next(name for name in archive.namelist() if name.endswith(".nuspec"))
        root = ET.fromstring(archive.read(nuspec))
        metadata = next(child for child in root if child.tag.split("}")[-1] == "metadata")
        return next(child.text for child in metadata if child.tag.split("}")[-1] == "id")

for package in packages:
    actual.add(package_id(package).lower())

if actual != expected:
    raise SystemExit(
        f"Stable API package inventory mismatch; missing={sorted(expected - actual)}, "
        f"unexpected={sorted(actual - expected)}."
    )

def download(package_id):
    target = baseline / f"{package_id}.{version}.nupkg"
    url = f"https://api.nuget.org/v3-flatcontainer/{package_id}/{version}/{package_id}.{version}.nupkg"
    try:
        with urlopen(url, timeout=30) as response, target.open("wb") as output:
            output.write(response.read())
        return None
    except Exception as error:
        return package_id, str(error)

with ThreadPoolExecutor(max_workers=12) as pool:
    failures = [failure for failure in pool.map(download, sorted(expected)) if failure]

if failures:
    details = "\n".join(f"{package_id}: {error}" for package_id, error in failures)
    raise SystemExit(f"Could not download all {version} API baseline packages:\n{details}")
print(f"Downloaded all {len(expected)} published API baseline packages ({version}).")
PY

python3 - "$candidates" "$baseline" "$baseline_version" "$tool_dir/apicompat" <<'PY'
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import os
import subprocess
import sys
from xml.etree import ElementTree as ET
from zipfile import ZipFile

candidates, baseline = map(Path, sys.argv[1:3])
tool = sys.argv[4]
baseline_version = sys.argv[3]
candidate_packages = sorted(candidates.glob("*.nupkg"))
environment = dict(os.environ)

def package_id(path):
    with ZipFile(path) as archive:
        nuspec = next(name for name in archive.namelist() if name.endswith(".nuspec"))
        root = ET.fromstring(archive.read(nuspec))
        metadata = next(child for child in root if child.tag.split("}")[-1] == "metadata")
        return next(child.text for child in metadata if child.tag.split("}")[-1] == "id")

def compare(candidate):
    package_name = package_id(candidate).lower()
    baseline_package = baseline / f"{package_name}.{baseline_version}.nupkg"
    arguments = [
        tool,
        "package",
        str(candidate),
        "--baseline-package",
        str(baseline_package),
        "--run-api-compat",
        "--enable-rule-cannot-change-parameter-name",
        "--verbosity",
        "Low",
    ]
    if baseline_version == "1.0.1-preview":
        # The published 1.0.1-preview packages target net9.0, which is now out of support.
        arguments.extend(["--noWarn", "PKV006"])

    result = subprocess.run(
        arguments,
        check=False,
        capture_output=True,
        text=True,
        env=environment,
    )
    if result.returncode:
        return candidate.name, (result.stdout + result.stderr).strip()
    return None

with ThreadPoolExecutor(max_workers=8) as pool:
    failures = [failure for failure in pool.map(compare, candidate_packages) if failure]

if failures:
    for package, output in failures:
        print(f"\n{package}:\n{output}", file=sys.stderr)
    raise SystemExit(f"API compatibility failed for {len(failures)} package(s).")

print(f"API compatibility passed for {len(candidate_packages)} packages against {baseline_version}.")
PY
