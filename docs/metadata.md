# Canonical metadata v1

Phase 5A adds a private geographic projection (version 1) alongside the unchanged extraction envelope and raw evidence; it changes no portable metadata schema. Decimal/DMS observations retain evidence IDs, origin, container, group, companion, image revision and metadata run. Latitude/longitude, altitude/reference, GPS UTC, horizontal accuracy, datum and existing place text remain original observations, separate from any future suggestions or local confirmation. Coordinate states are missing, valid, invalid, conflicting, incomplete and stale. Optional-field conflicts remain explicit and their effective values unknown. An explicit zero/zero pair is valid with a review note. Missing/unsupported datums are retained without conversion; only current, resolved, explicitly recognised WGS84 points enter authoritative spatial searches. Missing GPS components are not filled from another origin. Existing raw observations remain independently readable. See [Phase 5A lifecycle, limitations and acceptance](development.md#phase-5a-geographic-data-foundation).

The [JSON Schema](metadata/schema-v1.json) defines the versioned image record used for interchange between future application modules. [Observed metadata](metadata/examples/observed.json) and [reviewed metadata](metadata/examples/reviewed.json) are synthetic examples of the same image before and after enrichment. The canonical record is private by default. The portable representation is a deliberate projection into standard tags and selected XMP extensions.

Phase 2 stores a complementary [observed extraction envelope](metadata/extraction-v1.json) containing provider/version, extraction status, occurrence revision, companion binding, source-qualified evidence and effective summaries. The initial canonical image record and examples retain their original version. [Extraction mappings and validation](phase-2-metadata.md#evidence-assertions-and-projection)

## Record and semantics

| Section | Meaning |
| --- | --- |
| `schemaVersion` | Exact canonical contract version. Dispatch by version and migrate explicitly. |
| `imageId`, `originalFile` | Local stable occurrence ID, registered source ID, observed path/name, byte count, media type and file-system timestamps. Preserve path spelling and use root-relative paths. Source and occurrence IDs remain local. |
| `binaryIdentity`, `visualIdentity` | Optional SHA-256 of the complete byte stream and a versioned visual-content fingerprint. Each applies to an observed revision. Similarity embeddings are stored separately with their vector-space version. |
| `embeddedEvidence` | Source-qualified EXIF, IPTC IIM, XMP, sidecar and file-system observations, including unknown or duplicate keys. Include group, namespace, language and occurrence in the key when applicable. Raw observations may preserve rational values and source representations. Retain relevant opaque block references separately when required for round-trip safety. |
| `assertions` | One typed candidate per value, with field, status, provenance, optional language/confidence and review. Multiple candidates may coexist. |
| `processingRuns` | Provider, model and revision, output schema version, capabilities, preprocessing version and completion time. Inference providers produce candidate outputs validated by the application. They do not produce review decisions or portable packets. |

Assertions cover captions, detailed descriptions, keywords, activities, objects, scenes, environment, clothing, animals, composition, quality, people, counts, places, dates, events, OCR and inter-image relationships. Original camera, exposure, colour profile, orientation, capture and embedded thumbnail observations remain in evidence or use references to retained local artifacts. Derive normalised numeric camera units in the Phase 2 extraction projection without discarding original rationals and vendor tags.

Missing assertions mean no recorded value or attempt. An explicit `unknown` represents an attempted but undetermined value and carries `null`. Zero is a valid measured count. Preserve local capture values with their original precision and optional UTC offset. Dates with unknown offsets remain local and partial dates remain intervals for filtering. WGS84 coordinates use decimal degrees. Store original GPS, reverse-geocoded results, contextual suggestions and manual places as distinct location kinds. Face and OCR rectangles use fractional top-left coordinates on the orientation-corrected image. Validate that the rectangle fits before converting back to a target format’s coordinate frame.

### Assertion resolution

- `observed` is an imported observation. A `suggested` value can derive from a provider, dataset or contextual analysis. `confirmed` and `rejected` require a human review record. Retain evidence and candidates across review actions. Confirmation may preserve machine provenance and add an independent review record.
- A confirmed assertion wins for its field, qualifier and language. Resolve singleton conflicts explicitly by naming superseded assertions. Competing active confirmations stay unresolved. Imported alternatives remain visible and a disagreeing sidecar has no automatic precedence over embedded human metadata. A valid observed value provides the default display when unambiguous. Suggestions remain separately labelled and can be searched when users choose to include them. Rejected, superseded and unknown values are never selected as effective values.
- Resolve sets such as keywords by normalised value, retaining original spelling and language for export. Keep subtype-specific values such as capture versus digitised date and GPS versus named location separate. Never overwrite user-confirmed values implicitly or treat an imported third-party claim of confirmation as local review.
- Validate identifier uniqueness, evidence/model run links, acyclic supersession, field/language compatibility, valid date/calendar precision, region bounds, meaningful event/place data and provenance requirements in application code in addition to JSON Schema. Provider results require run linkage, dataset observations require dataset revision, and observed content should link back to its evidence.

## Standard mappings

Tag names below describe semantic mappings. Phase 2 tests extraction aliases and language handling. Phase 7 qualifies writable fields and reader interoperability on synthetic fixtures.

| Canonical content | Preferred portable mapping | Import or publication notes |
| --- | --- | --- |
| Title | XMP `dc:title` | IPTC IIM Object Name (2:05) can import as title. Keep editorial headline distinct. |
| Caption and description | XMP `dc:description` language alternatives, IPTC IIM Caption/Abstract (2:120) | Import EXIF ImageDescription and IIM as evidence. Standard description is a single language-alternative field. Use the reviewed description, falling back to the caption where no description exists. An approved distinct short caption may use the extension. |
| Keywords | XMP `dc:subject`, IPTC IIM Keywords (2:25) | Preserve existing values and add approved terms through set merge. Respect legacy IIM byte/encoding limits when synchronising. |
| Original capture and digitisation | EXIF DateTimeOriginal, OffsetTimeOriginal, SubSecTimeOriginal and DateTimeDigitized; XMP `exif:DateTimeOriginal`; IPTC IIM Date Created (2:55) / Time Created (2:60) | Existing camera measurements are evidence. Prefer appropriate XMP fields for corrections only after explicit review and avoid filling missing time or zone. |
| Camera and optics | EXIF Make, Model, LensModel, ExposureTime, FNumber, ISO/PhotographicSensitivity and FocalLength | Extract with units and original representations. Excluded from automatic write-back. |
| Original GPS | EXIF GPSLatitude/Ref and GPSLongitude/Ref, optional GPSAltitude/Ref; XMP `exif:GPSLatitude` and `exif:GPSLongitude` | Keep measured coordinates and source tags intact. A manual or inferred place must never masquerade as measured GPS. |
| Named locations | XMP IPTC Extension Location Created / Location Shown | Use the property that matches the actual place semantics. Populate components such as country, province/state, city and sublocation only when supported and reviewed. Legacy IIM City (2:90), Province/State (2:95) and Country (2:101) can be imported with their ambiguity. |
| People and face regions | IPTC Extension Person Shown in the Image, IPTC Extension Image Region or interoperable MWG Regions | Read existing annotations as evidence. Publish only confirmed names and appropriate confirmed regions. Qualify orientation/unit conversion and interoperability before selecting an export profile. |
| Named events | IPTC Extension Event | Use the extension namespace for approved event classification and dates that lack a suitable standard target. |
| Activities, objects, scene, environment, clothing, animals, people count, composition, quality, OCR | Applicable controlled vocabularies in standard fields only when semantics match, otherwise the PhotoArchive extension | Explicit publication for sensitive content, especially OCR. Avoid stuffing OCR and machine classifications into conventional description or keyword fields. |
| Relationships and review | Approved portable event label via standard field where possible; minimal field-level provenance via extension | Internal graph links, reviewer IDs and raw evidence stay local. |

Standards references include [IPTC Photo Metadata 2025.1](https://www.iptc.org/std/photometadata/specification/IPTC-PhotoMetadata-2025.1.html), [CIPA Exif standards](https://www.cipa.jp/e/std/std-sec.html), [Adobe XMP specifications](https://developer.adobe.com/xmp/docs/XMPSpecifications/) and [Metadata Working Group guidance](https://s3.amazonaws.com/software.tagthatphoto.com/docs/mwg_guidance.pdf).

## Portable projection and private data

Use XMP in an approved embedded location or companion sidecar. Preserve unrecognised namespaces, untouched fields, multilingual alternatives and human edits. Review existing companion conventions per format. A candidate default for Phase 7 is the media filename including extension followed by `.xmp`, subject to reader compatibility and collision testing with basename-only companions. Discover existing recognised sidecars, never publish to an ambiguous companion and record binding evidence locally.

The proposed XML prefix is `pa` with placeholder URI `urn:photoarchive:metadata:1`. Ratify its stable identifier and physical RDF encoding before Phase 7 freezes a writer. Use `pa:SchemaVersion`, `pa:StructuredFields` and `pa:FieldProvenance` as the logical v1 record. The latter is a list keyed by exported field path plus language or normalised member key, containing verification status, broad origin kind and optional model ID, revision and processing schema version. Use an explicit namespace/packet version for incompatible migrations. Preserve foreign packets and unknown versions. Standard tags remain readable without this extension.

Keep source paths, fingerprints used for internal reconciliation, operation journals, raw model output, embeddings, private IDs, unresolved candidates, cluster membership and log data in the private workspace. Exported provenance omits private IDs, notes, machine-specific paths and sensitive provider details. User-approved portable data must survive index rebuild. Private data needs an independent backup and retention policy.
## Visual identity and metadata

Phase 3B visual fingerprints and perceptual results are private catalogue evidence. They have independent evidence versions and do not alter portable metadata schema v1. Rendering-significant EXIF orientation contributes to canonical identity. Other description, sidecar and source context remains attached to the occurrence. [Visual identity and reuse](phase-3b-visual-identity.md)

Phase 4A experimental description fields draw from this vocabulary and use a separate, independently validated output schema. JSON null represents unknown evidence and model responses remain unreviewed experimental records. Eligible future candidates require an explicit projection with provenance before joining catalogue assertions. [Experimental description contract](phase-4a-ai-infrastructure.md#prompt-and-output-v1)
