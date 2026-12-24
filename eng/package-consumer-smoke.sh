#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet_command="${DOTNET:-dotnet}"
skip_solution_build=false
if [[ "${1:-}" == "--no-build" ]]; then
    skip_solution_build=true
fi

runtime_id="${NETMETRIC_RUNTIME_ID:-}"
if [[ -z "$runtime_id" ]]; then
    case "$(uname -s):$(uname -m)" in
        Linux:x86_64) runtime_id=linux-x64 ;;
        Linux:aarch64|Linux:arm64) runtime_id=linux-arm64 ;;
        Darwin:arm64|Darwin:aarch64) runtime_id=osx-arm64 ;;
        Darwin:x86_64) runtime_id=osx-x64 ;;
        MINGW*:x86_64|MSYS*:x86_64) runtime_id=win-x64 ;;
        MINGW*:aarch64|MINGW*:arm64|MSYS*:aarch64|MSYS*:arm64) runtime_id=win-arm64 ;;
        *)
            echo "Package consumer smoke supports Linux, Windows, and macOS runtimes." >&2
            exit 1
            ;;
    esac
fi

work_dir="$(mktemp -d)"
trap 'rm -rf "$work_dir"' EXIT
feed="$work_dir/feed"
mkdir -p "$feed"

if [[ "$skip_solution_build" != true ]]; then
    "$dotnet_command" restore "$repo_root/NetMetric.sln" --locked-mode \
        -p:ContinuousIntegrationBuild=true --verbosity quiet
    "$dotnet_command" build "$repo_root/NetMetric.sln" -c Release --no-restore \
        -p:ContinuousIntegrationBuild=true --verbosity quiet
fi

"$dotnet_command" pack "$repo_root/NetMetric.sln" -c Release --no-build --no-restore \
    -p:ContinuousIntegrationBuild=true -o "$feed" --verbosity quiet

all_consumer="$work_dir/all-packages-consumer"
mkdir -p "$all_consumer"
package_version="$(python3 - "$repo_root" "$feed" "$all_consumer" <<'PY'
import sys
from pathlib import Path
from xml.sax.saxutils import escape
from xml.etree import ElementTree as ET
from zipfile import ZipFile

repo_root, feed, consumer = map(Path, sys.argv[1:])
projects = {path.stem for path in (repo_root / "src").glob("*/*.csproj")}
packages = sorted(feed.glob("*.nupkg"))
metadata = {}

def find_child(node, name):
    return next((child for child in node if child.tag.split("}")[-1] == name), None)

for package_path in packages:
    with ZipFile(package_path) as package:
        nuspec = next(name for name in package.namelist() if name.endswith(".nuspec"))
        root = ET.fromstring(package.read(nuspec))
        item = find_child(root, "metadata")
        package_id = find_child(item, "id").text
        version = find_child(item, "version").text
        if package_id in metadata:
            raise SystemExit(f"Duplicate package produced for {package_id}.")
        metadata[package_id] = version

        required_entries = {"README.md", "netmetric_logo_256.png"}
        if not required_entries.issubset(package.namelist()):
            raise SystemExit(f"{package_path.name} is missing README or package icon.")
        if find_child(item, "license").text != "Apache-2.0":
            raise SystemExit(f"{package_path.name} is missing its Apache-2.0 license expression.")
        if find_child(item, "readme").text != "README.md":
            raise SystemExit(f"{package_path.name} is missing its NuGet README metadata.")
        if find_child(item, "icon").text != "netmetric_logo_256.png":
            raise SystemExit(f"{package_path.name} is missing its NuGet icon metadata.")
        repository = find_child(item, "repository")
        if (
            repository is None
            or repository.attrib.get("url") != "https://github.com/Huzstudio/netmetric"
            or not repository.attrib.get("commit")
        ):
            raise SystemExit(f"{package_path.name} is missing its SourceLink repository commit.")
        if not any(entry.startswith("lib/net10.0/") and entry.endswith(".dll") for entry in package.namelist()):
            raise SystemExit(f"{package_path.name} is missing its net10.0 assembly.")

    symbols_path = feed / f"{package_id}.{version}.snupkg"
    if not symbols_path.is_file():
        raise SystemExit(f"{package_id} symbol package was not produced.")
    with ZipFile(symbols_path) as symbols:
        pdbs = [symbols.read(entry) for entry in symbols.namelist() if entry.endswith(".pdb")]
    source_link = b"raw.githubusercontent.com/Huzstudio/netmetric/"
    commit = repository.attrib["commit"].encode("ascii")
    if not pdbs or not any(source_link in pdb and commit in pdb for pdb in pdbs):
        raise SystemExit(f"{package_id} symbols are missing embedded SourceLink data.")

missing = sorted(projects - metadata.keys())
unexpected = sorted(metadata.keys() - projects)
if missing or unexpected:
    raise SystemExit(f"Package inventory mismatch; missing={missing}, unexpected={unexpected}.")
if len(set(metadata.values())) != 1:
    raise SystemExit(f"Packages have inconsistent versions: {sorted(set(metadata.values()))}.")
if "NetMetric" not in metadata:
    raise SystemExit("NetMetric package was not produced by dotnet pack.")

# Keep source URLs in XML so Git Bash cannot reinterpret them as paths.
config = ET.Element("configuration")
sources = ET.SubElement(config, "packageSources")
ET.SubElement(sources, "clear")
ET.SubElement(sources, "add", key="NetMetric smoke feed", value=str(feed.resolve()))
ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
ET.ElementTree(config).write(consumer / "NuGet.Config", encoding="utf-8", xml_declaration=True)

references = "\n".join(
    f'    <PackageReference Include="{escape(package_id)}" Version="{escape(version)}" />'
    for package_id, version in sorted(metadata.items())
)
(consumer / "AllPackagesConsumer.csproj").write_text(
    "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>"
    "<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>"
    "<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>"
    "<RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>"
    "</PropertyGroup><ItemGroup>\n"
    f"{references}\n"
    "</ItemGroup></Project>\n",
    encoding="utf-8",
)
(consumer / "Program.cs").write_text(
    'Console.WriteLine("All NetMetric packages restored and compiled.");\n', encoding="utf-8"
)
print(f"Validated metadata, symbols, SourceLink, and package inventory for {len(metadata)} packages.", file=sys.stderr)
print(next(iter(metadata.values())))
PY
)"

"$dotnet_command" restore "$all_consumer/AllPackagesConsumer.csproj" \
    --configfile "$all_consumer/NuGet.Config" \
    -p:RestoreLockedMode=false \
    -p:RestorePackagesWithLockFile=false \
    -p:ContinuousIntegrationBuild=true \
    --verbosity quiet
"$dotnet_command" build "$all_consumer/AllPackagesConsumer.csproj" -c Release --no-restore --verbosity quiet

consumer_project="$repo_root/tests/NetMetric.PackageConsumer/NetMetric.PackageConsumer.csproj"
"$dotnet_command" restore "$consumer_project" \
    --configfile "$all_consumer/NuGet.Config" \
    -p:NetMetricPackageVersion="$package_version" \
    -p:RestoreLockedMode=false \
    -p:RestorePackagesWithLockFile=false \
    -p:ContinuousIntegrationBuild=true \
    -r "$runtime_id" \
    -p:PublishAot=true \
    --verbosity quiet

"$dotnet_command" publish "$consumer_project" -c Release --no-restore -r "$runtime_id" \
    -p:NetMetricPackageVersion="$package_version" \
    -p:PublishTrimmed=true -p:SelfContained=true \
    -p:ContinuousIntegrationBuild=true -o "$work_dir/trimmed" --verbosity quiet
app_suffix=""
if [[ "$runtime_id" == win-* ]]; then
    app_suffix=".exe"
fi
"$work_dir/trimmed/NetMetric.PackageConsumer$app_suffix"

"$dotnet_command" publish "$consumer_project" -c Release --no-restore -r "$runtime_id" \
    -p:NetMetricPackageVersion="$package_version" \
    -p:PublishAot=true -p:SelfContained=true \
    -p:ContinuousIntegrationBuild=true -o "$work_dir/aot" --verbosity quiet
"$work_dir/aot/NetMetric.PackageConsumer$app_suffix"
