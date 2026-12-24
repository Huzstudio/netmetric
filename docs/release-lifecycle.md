# Package lifecycle and release policy

## Lifecycle states

Lifecycle is assigned per NuGet package. Until a package has an explicit entry in the support
matrix, treat it as **preview**.

| State | Meaning | Compatibility |
|---|---|---|
| Preview | Active development and feedback; APIs, metric names, units, tags, and defaults can change. | No compatibility guarantee. |
| Stable | Supported for production under the published framework and platform matrix. | Semantic Versioning applies to public APIs and documented metric contracts. Breaking changes require a major version or a documented migration. |
| Legacy | No planned features; maintenance is limited to the published support window and security fixes. | Existing compatibility is maintained during that window; the package page must identify its successor and migration path. |

Do not infer stability from a package's age or from a `1.x` number. The stable contract activates
when a package version is published as stable. A package moves to legacy only after a successor,
deprecation notice, and end-of-support date are recorded.

## Versioning

`Directory.Build.props` configures MinVer with a `v` tag prefix, patch auto-increment, and the
`preview` prerelease identifier for builds without a stable release tag. The version floor is
`1.1`, so untagged builds begin at `1.1.0-preview`. Stable tags use `vMAJOR.MINOR.PATCH`.

All 92 packable projects share a package version and ship together. Build from the full Git history
so MinVer and SourceLink can resolve the release tag and commit. The next stable package target is
`1.1.0` (`v1.1.0`). NuGet already contains `1.0.1-preview` for all 92 packages. The earlier
[GitHub release](https://github.com/Huzstudio/netmetric-legacy/releases/tag/v1.0.0) remains in the legacy repository.

## Stable 1.1.0 scope

The 1.1.0 stable release target includes every package in
[`release-support-matrix-v1.md`](release-support-matrix-v1.md). All packages target `net10.0`; the
support matrix defines the six OS/architecture combinations, package-specific restrictions, and
external service requirements. The stable metric contract is version 1 in the
[metrics catalog](metrics/catalog-v1.md).

The stable NuGet API promise starts at 1.1.0. For this first stable release, CI also compares each
candidate package with its published `1.0.1-preview` package. This preserves the current public API
surface during migration. The comparison runs through
[`eng/api-compat-check.sh`](../eng/api-compat-check.sh), using the version in
[`eng/stable-api-baseline.txt`](../eng/stable-api-baseline.txt). After the stable packages are
published, update the baseline file to `1.1.0`; future API checks then use the previous stable
package. The check allows additive APIs and rejects removals, signature breaks, and parameter-name
changes.

## Stable release gates

Before creating the stable tag:

1. Review the support matrix and verify that the release tag covers all 92 package IDs.
2. Pass locked restore, Release build, and the non-backend test suite on all six supported
   OS/architecture combinations.
3. Pass the RabbitMQ, PostgreSQL, Redis, and Kafka backend integration suite on Linux x64, and the
   Prometheus example smoke check on Linux x64.
4. Compare all 92 package APIs with the baseline, pack all packages, and validate package metadata,
   symbol packages, SourceLink, and an independent consumer that references the entire package set.
5. Run trimmed and Native AOT consumer checks for the core package on all six OS/architecture
   combinations.
6. Review the stable metric IDs, kinds, units, and tag keys in the version 1 catalog. Add migration
   notes for any intentional change.
7. Build and publish from the full-history `v1.1.0` tag. Tie release notes and generated packages to
   that exact commit.

The CI workflow is configured to enforce gates 2–5. The package consumer checks in
[`eng/package-consumer-smoke.sh`](../eng/package-consumer-smoke.sh) pack all NuGet packages, verify
their README, license, icon, symbols, repository metadata, and embedded SourceLink data, restore and
build all 92 packages in an independent consumer, then publish and run a trimmed and Native AOT
consumer. Backend and external service requirements are described in the support matrix.

Preview releases use locked restore, Release build, tests, and package checks as well. Mark them
clearly as previews and avoid describing their APIs or metric contracts as stable.

## Current release status

- The target is stable `1.1.0` for all 92 packages; it has not been published.
- The repository contains the support matrix and metric catalog for that contract.
- Local Release build and API comparison against all 92 published `1.0.1-preview` packages pass.
- The updated six-platform CI workflow must run successfully on the release commit before the stable
  tag is created.
- There is no NuGet publishing workflow. Publishing requires a separate release action after the
  gates pass.
