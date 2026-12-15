# Controller image advisory record

The controller uses the Microsoft .NET 10.0.16 Ubuntu 24.04 chiseled-extra
multi-architecture base at
`sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8`.
The [OCI verifier](../../tests/oci/verify_controller_image.py) checks the
architecture-specific base label, the exact sequence of base layer digests
and the bytes of every layer. Refresh these pins together when the Microsoft
index changes. [Microsoft .NET servicing policy](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support)

## December base review

The 16 December 2026 review verified SHA-256 digests for the
refreshed Microsoft `aspnet:10.0.16-noble-chiseled-extra` index, both Linux
child manifests, their configs and OS layers. Both platforms retain .NET and
ASP.NET Core 10.0.16 and the non-root UID 1654.

| Platform | Microsoft base manifest SHA-256 |
| --- | --- |
| amd64 | `a3d371612b0bae49b72f9d625332a439fc739366ac56a0a7702fc09591a13ac2` |
| arm64 | `6e4f3b2dabb8bc0fac9a009e183690b400fe236d0b344335e7d17a0608cea363` |

The [10.0.15 scans](https://github.com/knightfall/scaleset-dotnet-aws/actions/runs/48964545882)
reported eight High runtime matches per platform. The
[previous 10.0.16 build](https://github.com/knightfall/scaleset-dotnet-aws/actions/runs/48981404141)
still had one High match on `libc6` 2.39-0ubuntu8.12. The refreshed base
contains the [Noble fix for CVE-2026-136270](https://ubuntu.com/security/notices/USN-9730-1)
and the [GCC update for CVE-2026-102010](https://ubuntu.com/security/CVE-2026-102010).
The [OpenSSL update](https://ubuntu.com/security/notices/USN-9466-1) remains installed.

### Local archive comparison

Grype 0.122.1 scanned copies of both the previous and refreshed SDK 10.0.405
builds with database v6.1.10 built at `2026-12-15T06:25:18Z`. Syft 1.57.2
produced the refreshed SPDX inventories. The reports matched their respective
OCI archives and the original hashes were unchanged. The two platforms
agreed on packages, versions, severities and fixes for all matches.

| Per architecture | Critical | High | Medium | Low | Negligible | Total |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Previous 10.0.16 | 0 | 1 | 40 | 0 | 1 | 42 |
| Refreshed 10.0.16 | 0 | 0 | 31 | 0 | 1 | 32 |

All ten package/advisory matches with listed fixes disappeared. Six were
on `libc6` and four were on GCC packages. There were no new or suppressed
matches. The High threshold is unchanged.

### Remaining matches in the refreshed base

Release maintainers own the following dispositions as of 16 December 2026.
Grype lists no available fix for these matches. The controller source and
archive checks below do not establish reachability through every native
dependency. Recheck each item before promotion and when vendor status,
image contents or application use change.

| Installed package | Per-image matches and exposure |
| --- | --- |
| `libc6` 2.39-0ubuntu8.13 | Four Medium. Ubuntu deferred [CP949 conversion](https://ubuntu.com/security/CVE-2026-121757) and [regular expression handling](https://ubuntu.com/security/CVE-2026-145112). [Catalog lookup via LANG](https://ubuntu.com/security/CVE-2026-146837) and [CP1255 conversion](https://ubuntu.com/security/CVE-2026-146838) await evaluation. Neither archive contains external gconv modules or sets `LANG`. The controller has no direct calls to these native interfaces. Keep locale settings under deployment control. |
| `libc6` 2.39-0ubuntu8.13 | One Negligible. Ubuntu has no planned fix for [CVE-2016-20013](https://ubuntu.com/security/CVE-2016-20013). The controller exposes no password hashing endpoint and the archives contain no separate libcrypt library. |
| `gcc-14`, `gcc-14-base`, `libgcc-s1`, `libstdc++6` 14.2.0-4ubuntu2~24.04.2 | Five Medium per package. Ubuntu lists GCC 14 as vulnerable in [parallel search](https://ubuntu.com/security/CVE-2026-114690), [boolean vectors](https://ubuntu.com/security/CVE-2026-114691), [bitset input](https://ubuntu.com/security/CVE-2026-115455), [numeric parsing](https://ubuntu.com/security/CVE-2026-115456) and [file output](https://ubuntu.com/security/CVE-2026-125709). Both images ship libstdc++. Track native consumers even though the controller has no direct C++ calls. |
| `libssl3t64`, `openssl` 3.0.13-0ubuntu3.18 | Three Medium per package. Ubuntu is working on [AES-SIV](https://ubuntu.com/security/CVE-2026-120666) and has deferred [encoding](https://ubuntu.com/security/CVE-2026-121481) and [DTLS](https://ubuntu.com/security/CVE-2026-95690). The controller uses HTTPS and AES-GCM. The source review found no direct `EVP_EncodeBlock`, AES-SIV or DTLS use. |
| `libicu74` 74.2-1ubuntu3.3 | One Medium. Ubuntu deferred the [X11 compound text converter fix](https://ubuntu.com/security/CVE-2026-137326). ICU is present for globalization. The controller does not request the affected converter directly. |

Four of the above also have a correlated NVD High rating in each report.
These are CVE-2026-146837, CVE-2026-146838, CVE-2016-20013 and CVE-2026-137326.
The gate uses the primary Ubuntu package matches. Retain the correlated
ratings for independent review.

Local comparisons do not authorize promotion. Require fresh native smoke
tests, verified reports and a sealed, attested main build. Record the
commit, run, attempt, independently verified `release.json` digest and
previous qualified deployment digest in the [qualification record](../qualification-record.md).
Use reviewed image digests for recovery and exclude known vulnerable bases.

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
