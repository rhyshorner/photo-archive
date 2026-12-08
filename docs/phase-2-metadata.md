# Phase 2 read-only metadata extraction

PhotoArchive extracts metadata for an inventoried occurrence on its current source binding. Inventory discovery and metadata extraction remain distinct jobs. Phase 2 reads image and companion metadata and writes only the private catalogue and local operational diagnostics.

## Setup and provider choice

Install the maintainer's Windows x64 ExifTool package as a separate local dependency. Keep its bundled support directory beside the executable. Name it `exiftool.exe`, set `PHOTOARCHIVE_EXIFTOOL` to its absolute path, and launch PhotoArchive from that environment. Configure a trusted installation directory separate from archive roots. The app never downloads or updates the provider. The verified bundle was ExifTool **13.66**, with package hash recorded in the verification record. ExifTool is offered under the Perl Artistic License or GPL. Its Windows bundle includes a Perl runtime. Review the exact bundle and third-party notices before redistributing it. [Official installation](https://exiftool.sourceforge.net/install.html), [source and licensing](https://github.com/ExifTool/exiftool).

The adapter uses one local `-stay_open` process per desktop worker. The benchmark compares it with one process per file using the same options. One request per file keeps response size, cancellation and failure attribution bounded. Multi-file command batches are deferred. The measured persistent strategy reduced read wall time for 27 requests from 6.35 s to 0.40 s. [Verification and batch comparison](phase-2-verification.md)

The fixed request uses `-j -G0:1:4:7 -a -u -struct -n -e` and `StructFormat=JSONQ`. Evidence includes group, tag identifier or provider instance marker when returned, structured values, numeric representations and language alternatives. JSON enumeration retains repeated properties, and repeated tags are numbered per origin and group. Provider tag-family names are identifiers rather than guaranteed namespace URIs. XMP packets parsed directly from companions preserve namespace URIs. The adapter excludes the provider's source path and System properties. File observations come from inventory. This is a read projection of ExifTool output. Exact binary blocks, byte offsets, EXIF rational numerators and denominators, vendor text encoding, and formatted display strings are not guaranteed. `-e` avoids synthetic composite tags. [ExifTool command options](https://exiftool.sourceforge.net/exiftool_pod.html)

## Tested read-support matrix

Discovery still uses extension candidates. Format detection in the catalogue is the provider's report from the actual bytes. The matrix qualifies only the named synthetic cases on Windows x64.

| Candidate | Physical fixture and result |
| --- | --- |
| JPEG / JPG | Valid JPEG, metadata-free JPEG and EXIF, IPTC IIM and XMP-rich JPEG. Unicode with spaces, initial hyphen, ampersand and equals sign qualified. |
| PNG | Valid PNG and valid PNG with a JPG suffix. Provider identified PNG independently of discovery. |
| TIFF / TIF | Synthetic uncompressed TIFF with EXIF/camera and GPS metadata. |
| BMP / GIF | Valid small synthetic fixtures identified in the workload. |
| WebP | Tiny Pillow-generated image; detected format and dimensions were exercised. |
| HEIC / HEIF | Tiny Pillow/pillow-heif HEIC fixture exercised with both suffixes. Provider reported HEIC and container/coded dimensions. Generic non-HEIC HEIF brands and display crop interpretation remain unqualified. |
| DNG | Minimal synthetic CFA DNG with an image strip. Provider identification and dimension tags were exercised. RAW rendering and interoperability remain unqualified. |
| Proprietary RAW | Phase 1 candidate extensions are retained. Physical extraction qualification awaits authorised fixtures. |
| Invalid samples | Text with a JPG extension is detected as text and reported as failed/unsupported. Malformed and DTD-bearing XMP raise a companion issue and preserve embedded observations. Provider errors, timeouts, missing installed executable and process restarts have separate categories. |

Actual detection, availability of embedded EXIF/IPTC/XMP, observed values, and extraction status are separate fields. A valid metadata-free image can complete successfully. A partial result preserves available evidence. A status of Failed with reported format TXT describes a successful file-type observation and an unsupported image input.

## Evidence, assertions and projection

The [extraction envelope](metadata/extraction-v1.json) supplements the existing [canonical v1 contract](metadata.md). It contains the occurrence UUID, inventory revision, extraction contract, provider/version/options, observation time, status, companion bindings, raw evidence, observed assertions, conflict keys and an effective summary. The Phase 0 schema and its examples remain compatible. Internal processing and filesystem state remain private. A conversion to portable metadata is a future phase.

| Category | Normalised examples |
| --- | --- |
| File and image | Observed path and extension candidate, separately detected format/MIME, size and file times, dimensions, orientation, bit depth, colour-space/profile, compression and thumbnail availability where reported. |
| Capture and camera | Capture, digitisation, metadata and filesystem dates with their own qualifiers. Precision, subseconds and original offsets survive when present. Includes camera/lens, exposure seconds, aperture, ISO, focal length, compensation, flash, metering, program, white balance and software. |
| Geography | Signed WGS84 latitude and longitude with validation, altitude, GPS time and accuracy when available. Named locations and IPTC Location Created versus Location Shown remain separate. |
| Description and rights | Title, description, caption, headline, keywords, subject, event, activity, rating, label, creator, artist, copyright, attribution and licensing observations. Multilingual alternatives remain distinct. |
| People and regions | Existing IPTC person names, rectangular MWG and IPTC image region data where the boundary can be understood. Apply the observed orientation for the oriented-image projection, retain the original region structure in evidence and retain non-rectangular or unsupported structures as evidence. Imported people remain observations. |

GPS coordinate refs are validated before signed conversion. Invalid values remain as raw evidence without a coordinate assertion. Date validation uses the calendar and observed precision, without inferring missing offsets or substituting a filesystem date for capture. Effective fields require one distinct eligible observation at the field/qualifier/language. Conflicting alternatives survive with evidence links, and no embedded or sidecar value gains priority merely from its container. Recognised XMP namespaces supply standard assertions; other namespaces remain evidence. Application validation checks status, required fields, field/value types, evidence IDs and source consistency. An independent Draft 2020-12 validator checks stored record examples. Unsupported or absent values are represented by absence of an assertion. A failed extraction remains distinguishable through its status and issue.

## Read-only companion binding and revisions

Check the image's verified directory for `filename.ext.xmp` and `filename.xmp`. Accept one exact full-name companion, or one basename companion with no competing image stem under that directory's path comparison rules. Multiple possible companions are recorded as ambiguous and left unread. Reparse points or redirected files cannot serve as companions. Directory and file paths are validated against the source, and resolved file handles are checked. Selected file handles deny write/delete sharing during extraction where Windows supports it. Companions use a bounded XML reader with DTDs prohibited and a null resolver. XML resources are never fetched.

The semantic input includes inventory occurrence/revision, observed image and companion file IDs, size, attributes and timestamps, provider identity/options and extraction contract. File observation hints are compared with the inventory and the full input is checked again before publication. The SQLite checkpoint also rechecks the actual occurrence revision, active source binding and lease. Sidecar appearance, disappearance, modification and replacement can cause re-extraction without changing the image revision. Phase 1 inventory changes mark an older projection stale immediately. Otherwise companion edits are detected when the next metadata job checks that occurrence. Same-ID, same-attribute rewrites can evade this process. Phase 1 rows lack a file ID from discovery, so a same-hint replacement before the first extraction cannot always be inferred. Production uses no content hashes.

## Persistence and recovery

Schema 3 transactionally adds job kind and metadata cursors to the existing jobs table. One active job per source and kind is enforced. The existing worker, leases, renewal, waiting, pause, cancel, bounded retries and restart recovery handle both job kinds. A metadata job uses a durable keyset cursor and the highest occurrence row observed at enqueue. Revoked or expired leases cannot publish. One occurrence's evidence, assertions, projection and cursor commit together. Stable completed or partial inputs are reused. Failed inputs are eligible for retry, and explicit re-extraction recalculates even unchanged results. Confirming a new source binding preserves prior records separately.

`metadata_runs` retains one record per occurrence/revision/provider/input combination. Raw evidence and assertions are parts of its versioned JSON record. `metadata_current` points to the current run and indexes status and detected format with small projected fields. Changed semantic inputs can grow history. Re-extracting the same identity updates its record without retaining a duplicate payload. Back up the local catalogue independently through SQLite's snapshot tooling. Retention and broader backup tooling remain later work.
## Process and privacy limits

ExifTool starts with a fixed argument policy, no shell, no user config, UTF-8 argument-file input, and the literal executable basename `exiftool.exe`. Start-up settings remove Perl option/library overrides. Archive paths must be absolute, resolved within the source and free of control characters. Windows disallows double quotes and newlines in filenames. Absolute paths beginning with a drive letter or UNC prefix cannot become protocol options. JSON parsing has a depth limit of 48, a 2,097,152-character provider response ceiling and a 4,096-tag limit. XML companions are capped at 1 MiB, with bounded parsed depth/tag counts. A request deadline defaults to 12 seconds. Timeout and cancellation discard the process and the next request can restart it. Diagnostics contain only operational identifiers, timings, counts and categories.

The helper runs under the current user's account. Phase 2 does not establish an OS sandbox, a provider heap limit or a policy firewall. The app issues local read requests and has no upload or geocoding path. Release qualification still needs a review of the provider's resource behaviour, distribution and sandbox options for untrusted archives, especially additional image containers and complex network paths.
