# Controller image advisory record

The controller uses the Microsoft .NET 10.0.16 Ubuntu 24.04 chiseled-extra
multi-architecture base at
`sha256:ec3eec864c197dc642d95cb0c5439cf4c8b8b2d12a1de3d93438580f3dace63e`.
The two architecture-specific base digests are asserted by the
[OCI verifier](../../tests/oci/verify_controller_image.py). The release
workflow runs a scan against each tested archive and seals the reports with
the archives, SBOMs, and checksums. The exact build's `release.json` identifies
the scanner, database, archive, and OCI manifest for each architecture.
[Microsoft .NET servicing policy](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support)

## December base review

**Hold promotion.** On 12 December 2026 the Microsoft
`aspnet:10.0.16-noble-chiseled-extra` index above selected these Linux
manifests. The OS layer and config hashes were checked against each manifest.

| Platform | Microsoft base manifest SHA-256 |
| --- | --- |
| amd64 | `3ea727166ddb02e6cb6ea56cbe8045eff56038c88e9cc4ad265f50e734b7db54` |
| arm64 | `125ec70982d1ea15812fc0f3939dc7277482091d1e9b041519e2b00fc2fa62ff` |

Both configurations specify .NET and ASP.NET Core 10.0.16. The previous
[10.0.15 scans](https://github.com/knightfall/scaleset-dotnet-aws/actions/runs/48964545882)
reported eight High runtime matches per architecture with fixes in 10.0.16.
[Microsoft servicing update](https://devblogs.microsoft.com/dotnet/dotnet-and-dotnet-framework-december-2026-servicing-updates/)

Both new OS layers contain `openssl` and `libssl3t64` at
`3.0.13-0ubuntu3.18`, the Noble update in
[USN-9466-1](https://ubuntu.com/security/notices/USN-9466-1).
Both still contain `libc6` at `2.39-0ubuntu8.12`. Ubuntu lists
`2.39-0ubuntu8.13` as the Noble fix for
[CVE-2026-136270](https://ubuntu.com/security/CVE-2026-136270).
Keep the High threshold. Refresh the index and both verifier pins together
when a corrected base is available, then rebuild and review both native
archives, installed versions, SPDX inventories and fresh Grype matches.
Record the final run, attempt, attested manifest digest and previous qualified
deployment digest before promotion. Do not roll back to a known vulnerable
base as a routine recovery step.

### Local comparison on 12 December

Local SDK 10.0.405 packaging and OCI assembly checks passed for both platforms.
Syft 1.57.2 and Grype 0.122.1 ran on copies on Linux x64. Database v6.1.10
was built at `2026-12-12T06:22:59Z`. The archive hashes were unchanged.
Each scan **failed** the High threshold with the same package, version,
advisory, severity and fix set. These are development builds before commit.
Native smoke tests, attestation and promotion require fresh evidence.

| Installed packages | Per-image findings and disposition |
| --- | --- |
| `libc6` 2.39-0ubuntu8.12 | One High and five Medium have a fix in 8.13. Hold for the [Noble update](https://ubuntu.com/security/notices/USN-9730-1) even though the High concerns secure-execution programs and the controller runs as UID 1654. Four Medium have no listed fix. Recheck locale and character conversion exposure, including native dependencies. One Negligible (CVE-2016-20013) has no planned fix. |
| `gcc-14`, `gcc-14-base`, `libgcc-s1`, `libstdc++6` 14.2.0-4ubuntu2~24.04.1 | Six Medium per package, no fix listed. Track vendor evaluation of the C++ library paths. The managed entry point alone does not exclude transitive native use. |
| `libssl3t64`, `openssl` 3.0.13-0ubuntu3.18 | Three Medium per package, no fix listed. Reassess [AES-SIV](https://ubuntu.com/security/CVE-2026-120666), [encoding](https://ubuntu.com/security/CVE-2026-121481) and [DTLS](https://ubuntu.com/security/CVE-2026-95690) prerequisites on each rebuild. Controller HTTPS and AES-GCM do not establish reachability of those specific paths. |
| `libicu74` 74.2-1ubuntu3.3 | One Medium, no fix listed. Retain for review because globalization is present in the extra variant. |

In total each archive has 0 Critical, 1 High, 40 Medium, 0 Low and 1
Negligible match. No severity exception has been applied. Recheck the full
reports on a patched base before deciding on residual risks.

## November baseline comparison

The initial patched builds on 25 November 2026 used Grype `0.122.1` and
database schema `v6.1.10`, built `2026-11-24T06:22:05Z`. The same database
was used for the original review. Both architectures ran the packaged health
suite with 11 passes. The arm64 test ran natively on the local ARM Linux
engine. The amd64 local test used CPU emulation.

| Package/advisory matches | Original x64 | Patched x64 | Original arm64 | Patched arm64 |
| --- | ---: | ---: | ---: | ---: |
| Critical | 2 | 0 | 2 | 0 |
| High | 15 | 0 | 15 | 0 |
| Medium | 51 | 31 | 51 | 31 |
| Low | 17 | 1 | 17 | 1 |
| Negligible | 1 | 1 | 1 | 1 |
| Total | 86 | 33 | 86 | 33 |

Comparing by package and advisory ID, each patched archive removed all 53
matches that had a listed fix. The 33 remaining matches were already present
in the reviewed archive. There were zero new matches and no severity
exceptions. [Reviewed project revision](https://github.com/knightfall/scaleset-dotnet-aws/commit/35f4c484084e74d206d311affc311a593c0d1583)

| Initial local build | Archive SHA-256 | OCI manifest SHA-256 |
| --- | --- | --- |
| Linux amd64 | `64a994854e36dc94425660c9185e629b6e05574a6efe61a66b5d94ce65d53d73` | `5aec0b3404d9e1cebfa72d5d9b020f0b54e62c7c224632ab909fdf9365db837d` |
| Linux arm64 | `5968458ebfd5890ff0eae74e08b03de47e8ba53c39587d078923697e632ddf9f` | `a418bdd4d6bfc4470fc0827aaa6c8338648acffb90e074d3dd7673c006cf9990` |

## Remaining matches in the published alpha.1 baseline

The package/advisory sets below apply to both architectures. Release
maintainers recheck them when Ubuntu publishes a fix or revises applicability,
when Microsoft refreshes the base image, and when a new candidate scan changes
the matches. The hosted release workflow gates each fresh scan on severity.

| Package | Severity and Ubuntu status | Advisory IDs |
| --- | --- | --- |
| `libc6` | Medium, no fix listed | `CVE-2026-100290`, `CVE-2026-115819`, `CVE-2026-121757`, `CVE-2026-121758`, `CVE-2026-124024` |
| `libc6` | Negligible, vendor will not fix | [CVE-2016-20013](https://ubuntu.com/security/CVE-2016-20013) |
| `libicu74` | Low, no fix listed | [CVE-2025-5222](https://ubuntu.com/security/CVE-2025-5222) |
| `libssl3t64`, `openssl` | Medium, no fix listed, 13 matches per package | `CVE-2026-107493`, `CVE-2026-107494`, `CVE-2026-107496`, `CVE-2026-121481`, `CVE-2026-121482`, `CVE-2026-124709`, `CVE-2026-35190`, `CVE-2026-84786`, `CVE-2026-88822`, `CVE-2026-88823`, `CVE-2026-95690`, `CVE-2026-95691`, `CVE-2026-95692` |

The per-image Grype reports retain installed versions, fix status, and source
links. Check the Ubuntu advisory for any changed status. A scanner error,
missing architecture, invalid database, or unresolved High or Critical match
blocks promotion. [Ubuntu security notices](https://ubuntu.com/security/notices) · [Grype database freshness](https://oss.anchore.com/docs/guides/vulnerability/database/)

### Higher ratings in correlated NVD data

In each published alpha.1 report, Grype matched the Ubuntu package and
recorded the Ubuntu advisory as the primary result. The same report includes
correlated `nvd:cpe` entries. Twenty package/advisory matches carry a
correlated NVD High rating across 11 CVEs even though the Ubuntu ratings
are Medium, Low, or Negligible. The table gives the maximum CVSS base score
recorded in that NVD entry. The automated threshold uses the primary
vulnerability match. Review both sources for the deployed package and feature
before promotion. [Alpha.1 scan assets](https://github.com/knightfall/scaleset-dotnet-aws/releases/tag/v0.1.0-alpha.1)

| Advisory | NVD score | Applicability evidence and disposition for alpha.1 |
| --- | ---: | --- |
| [CVE-2016-20013](https://nvd.nist.gov/vuln/detail/CVE-2016-20013) | 7.5 | Ubuntu recorded `libc6` as Negligible with no planned fix. The costly password-hash path requires SHA-256 or SHA-512 crypt processing. The controller uses token and role credentials and exposes no password-verification endpoint. Track the installed package as residual exposure. |
| [CVE-2025-5222](https://nvd.nist.gov/vuln/detail/CVE-2025-5222) | 7.0 | Ubuntu recorded `libicu74` as Low. The described path is in the ICU `genrb` resource compiler. Neither archive contains `genrb`. Track the package match and reassess if image composition changes. |
| [CVE-2026-107494](https://nvd.nist.gov/vuln/detail/CVE-2026-107494), [CVE-2026-124709](https://nvd.nist.gov/vuln/detail/CVE-2026-124709), [CVE-2026-95691](https://nvd.nist.gov/vuln/detail/CVE-2026-95691) | 7.5, 7.5, 8.1 | Ubuntu recorded both OpenSSL packages as Medium. The described paths require QUIC. Neither archive contains `libmsquic`, and the controller health server listens on HTTP/1. Track the package matches and reassess if QUIC becomes a supported transport. |
| [CVE-2026-107493](https://nvd.nist.gov/vuln/detail/CVE-2026-107493) | 7.7 | Ubuntu recorded both OpenSSL packages as Medium. The PEM path requires a caller-supplied existing stack. No controller source calls that interface directly. Retain the match since the source check does not establish transitive library reachability. |
| [CVE-2026-107496](https://nvd.nist.gov/vuln/detail/CVE-2026-107496), [CVE-2026-121482](https://nvd.nist.gov/vuln/detail/CVE-2026-121482) | 7.5 each | Ubuntu recorded both OpenSSL packages as Medium. The paths require CMS encryption with an attacker-selected recipient certificate or CMS/PKCS#7 signature verification with CRL checking. The controller has no configured CMS processing path. Track package updates and reassess if that changes. |
| [CVE-2026-84786](https://nvd.nist.gov/vuln/detail/CVE-2026-84786) | 7.5 | Ubuntu recorded both OpenSSL packages as Medium. The path requires a DANE-enabled TLS client. The controller configures ordinary TLS certificate validation for its HTTPS clients with no DANE option. Retain the package matches. |
| [CVE-2026-88823](https://nvd.nist.gov/vuln/detail/CVE-2026-88823), [CVE-2026-95692](https://nvd.nist.gov/vuln/detail/CVE-2026-95692) | 7.5 each | Ubuntu recorded both OpenSSL packages as Medium. The findings require AES-GCM-SIV with particular AAD or IV handling. The handoff uses .NET `AesGcm`. Track the installed packages and reassess changes to crypto primitives. |

Release maintainers own these dispositions. Refresh them against both exact
archives for each promotion, whenever the matched package or severity changes,
when an upstream fix or updated base becomes available, and when a controller
or image change affects the listed prerequisites. These historical source and
archive checks describe the examined controller. They do not establish the
reachability of every transitive native path or qualify the next candidate.
