# PhotoArchive Phase 15 master checklist

Owner acceptance corrections and refinements for Engineering RC6. The 412 entries below consolidate the supplied master checklist and the Phase 15 brief. The earlier 136 and 60 item counts describe overlapping material. The owner export and brief contain no individual OA identifiers. The [historical owner notes](user-guide/usability-observations.md) and [RC5 qualification](phase-14e-qualification.md) provide context. The 15A–15E identifiers follow the supplied checklist order and remain stable when status changes.

| Stage | Entries | Authority |
| --- | ---: | --- |
| 15A · Image compatibility and reliability | 55 | 45 verified, 10 unresolved |
| 15B · Onboarding, components and local AI | 58 | 58 implemented, 52 verified |
| 15C · People and identity management | 85 | 85 implemented, 78 verified |
| 15D · Search, processing, navigation and polish | 144 | 144 implemented, 80 verified, 64 awaiting verification |
| 15E · Engineering RC6 qualification | 70 | Qualification after corrections |

**Reading the checklist.** Each entry retains the original request. The stage heading and identifier establish assignment. P1 covers correctness, safety and recovery. P2 covers functional and usability changes. P3 covers presentation and convenience. All remain in scope. Any deferral requires explicit owner approval.

Individual entries record status, evidence and limitations for 15A–15D. Each entry inherits the acceptance scenario and owner brief conditions for its section. A tick means the stated check passed within its documented scope. Phase 15E remains open. **255 of 412 entries verified.**

Use Windows x64 and local, offline processing. Preserve all owner data, human decisions, originals, XMP, history, rollback resources and protected evidence. Use synthetic or approved non-private inputs. Keep sensitive processing and file changes behind explicit approval. Preserve the qualified publication, relocation and restoration profiles. No automatic identity confirmation, scope expansion, downloads or cloud activation.

## RC5 owner observations

The owner reported 1,245 photographs and 13 operations taking about 2 hours 13 minutes. Similarity, descriptions, visual search and face detection each reported 655 successes and 590 unsuccessful inputs. Detection reported 744 face instances, discovery 45 suggested people and 206 events. OCR reported 1,121 checked and 124 unsuccessful. Geographic enrichment and location suggestions both returned zero. Matching totals cannot establish which photographs overlapped.

The description diagnostics split the 590 into 569 decoding resource limits, 18 trailing-data or additional-image cases and three rendering or colour failures. The reported 8,160 × 6,120 image has 49,939,200 pixels. The owner workspace and photographs were excluded from investigation. See [15A evidence](#15a-evidence) for the distinction between owner observations and tested cases.

Search returned at least 100 results for a name with 22 confirmed photographs. A folder containing the name could explain the difference. The 15D search cases must verify the actual matching fields.

## 15A · Image compatibility and processing reliability

### High-resolution image compatibility

- [ ] **15A-001** · P1 · Technical investigation — Investigate the 590 unsuccessful visual analysis results.
  - **Check** — Compare reported outcomes with shared decoder gates and independent worker paths. **Investigated · unresolved** · [CameraAnalysisTests, RC5 observations](#a1). The owner-specific cause and overlap across operations are unverified.
- [ ] **15A-002** · P1 · Technical investigation — Establish the actual causes rather than assuming all failures relate to resolution.
  - **Check** — Reproduce each failure class on synthetic inputs and account for any unverified owner cases. **Investigated · unresolved** · [CameraAnalysisTests, SkiaImageDecoder](#a2). Only synthetic variants were inspected.
- [x] **15A-003** · P1 · Observed defect — Support ordinary high-resolution smartphone photographs.
  - **Check** — Process a camera JPEG above the full-pixel ceiling. **Implemented · verified** · [CameraAnalysisTests, Camera_jpeg_scales](#a3). Baseline JPEG only.
- [x] **15A-004** · P1 · Observed defect — Support representative 50-megapixel photographs (8,160 × 6,120).
  - **Check** — Decode 8,160 × 6,120 within the camera ceiling. **Implemented · verified** · [CameraAnalysisTests](#a4).
- [x] **15A-005** · P2 · Owner-requested improvement — Implement memory-conscious analytical image decoding.
  - **Check** — Measure managed allocation and process working set during preparation. **Implemented · verified** · [CameraAnalysisTests](#a5).
- [x] **15A-006** · P3 · Owner-requested improvement — Downsample analytical representations where appropriate.
  - **Check** — Use native JPEG scaling before allocating the raster. **Implemented · verified** · [CameraAnalysisTests](#a6).
- [x] **15A-007** · P2 · Observed usability issue — Avoid unnecessary full-resolution pixel allocations.
  - **Check** — Keep the camera RGBA buffer below 64 MiB. **Implemented · verified** · [CameraAnalysisTests](#a7).
- [x] **15A-008** · P1 · Owner-requested improvement — Maintain safe resource and execution limits.
  - **Check** — Exercise edge, pixel, byte, truncation, cancellation and deadline limits. **Implemented · verified** · [CameraAnalysisTests, VisualIdentityTests](#a8). Native calls use cooperative cancellation at decode boundaries.
- [x] **15A-009** · P1 · Owner-requested improvement — Preserve correct image aspect ratios.
  - **Check** — Check 4:3 input and 3:4 rotated output. **Implemented · verified** · [CameraAnalysisTests](#a9).
- [x] **15A-010** · P1 · Observed usability issue — Correctly apply EXIF orientation during analysis.
  - **Check** — Check orientations 6 and 8 and the existing eight-way mapping. **Implemented · verified** · [CameraAnalysisTests, VisualIdentityTests](#a10).
- [x] **15A-011** · P1 · Owner-requested improvement — Preserve appropriate colour rendering.
  - **Check** — Compare tagged linear RGB output with the sRGB preview. **Implemented · verified** · [CameraAnalysisTests, Jpeg_icc_marker](#a11). RGB ICC only.
- [x] **15A-012** · P1 · Owner-requested improvement — Maintain useful face-detection quality on high-resolution photographs.
  - **Check** — Compare detections before and after enlarging the approved sample. **Implemented · verified** · [Pinned_face_models_process](#a12). One approved sample.
- [x] **15A-013** · P1 · Owner-requested improvement — Keep ordinary photograph previews available when analytical processing is unsupported.
  - **Check** — Display the preview of an analytically excluded image. **Implemented · verified** · [Jpeg_icc_marker, Camera_jpeg_scales](#a13). Separate preview decoder.
- [x] **15A-014** · P1 · Technical investigation — Investigate legitimate JPEG trailing-data and additional-image structures (18 reported failures).
  - **Check** — Check declared video, padding and extra-image boundaries. **Implemented · verified** · [CameraAnalysisTests](#a14). Other motion formats and additional images remain excluded.
- [x] **15A-015** · P1 · Technical investigation — Investigate unsupported colour and rendering metadata (3 reported failures).
  - **Check** — Validate ICC segments and reject unsupported colour declarations. **Implemented · verified** · [CameraAnalysisTests, VisualIdentityTests](#a15). Other colour declarations remain excluded.
- [x] **15A-016** · P1 · Observed usability issue — Distinguish legitimate smartphone image structures from malformed images.
  - **Check** — Reject truncated video and concatenated JPEGs. **Implemented · verified** · [CameraAnalysisTests](#a16).
- [x] **15A-017** · P1 · Owner-requested improvement — Maintain safe refusal behaviour for genuinely unsupported or unsafe images.
  - **Check** — Reject oversized, truncated and unsupported structures. **Implemented · verified** · [CameraAnalysisTests, VisualIdentityTests](#a17).
- [x] **15A-018** · P1 · Owner-requested improvement — Keep original-file mutation restrictions separate from read-only analytical compatibility.
  - **Check** — Retain strict original-file qualification and verify source hashes. **Implemented · verified** · [CameraAnalysisTests, JpegEmbeddedXmp](#a18).

### Analytical feature coverage

- [x] **15A-019** · P1 · Observed defect — Improve similar-photograph fingerprinting compatibility.
  - **Check** — Return a similar match without claiming full-pixel equality. **Implemented · verified** · [CameraAnalysisTests](#a19).
- [x] **15A-020** · P1 · Observed defect — Improve AI description generation compatibility.
  - **Check** — Prepare a 640-pixel-edge oriented description input. **Implemented · verified** · [CameraAnalysisTests](#a20).
- [x] **15A-021** · P1 · Observed defect — Improve visual search indexing compatibility.
  - **Check** — Produce a finite 512-value CLIP vector. **Implemented · verified** · [CameraAnalysisTests](#a21).
- [ ] **15A-022** · P1 · Technical investigation — Investigate and improve OCR compatibility, including the 124 unsuccessful results.
  - **Check** — Read the word ARCHIVE with the local English provider and identify limits. **Implemented in part · unresolved** · [CameraAnalysisTests, Large_camera_jpeg_ocr](#a22). The 124 owner outcomes remain unattributed.
- [x] **15A-023** · P1 · Observed defect — Improve face-detection compatibility.
  - **Check** — Retain seven high-confidence detections on the camera sample. **Implemented · verified** · [Pinned_face_models_process](#a23).
- [x] **15A-024** · P1 · Observed defect — Improve face-comparison input compatibility.
  - **Check** — Generate an aligned, validated 128-value embedding. **Implemented · verified** · [Pinned_face_models_process, FacialEmbeddingTests](#a24).
- [x] **15A-025** · P2 · Verification requirement — Verify analytical preprocessing is appropriate for each individual feature.
  - **Check** — Check feature-specific dimensions and outputs. **Implemented · verified** · [CameraAnalysisTests, Pinned_face_models_process](#a25).
- [x] **15A-026** · P2 · Verification requirement — Evaluate the quality of successfully generated local AI descriptions.
  - **Check** — Compare the description with the drawing and note unsupported inferences. **Implemented · verified** · [Local_description_of_synthetic_camera_input](#a26). The model inferred an unsupported indoor scene.
- [x] **15A-027** · P2 · Verification requirement — Verify live local inference with the revised analytical input pipeline where available.
  - **Check** — Run the pinned local model on the revised camera input. **Implemented · verified** · [Local_description_of_synthetic_camera_input](#a27). One drawing.

### Processing outcomes and recovery

- [ ] **15A-028** · P1 · Observed usability issue — Distinguish successfully processed, failed, unsupported, skipped and unprocessed photographs.
  - **Check** — Distinguish each outcome per operation and identify missing work. **Implemented in part · unresolved** · [ProcessingWorkflowTests, ProcessingPanel](#a28). Pending coverage is incomplete for some operations.
- [x] **15A-029** · P1 · Observed usability issue — Provide understandable reasons for individual processing failures.
  - **Check** — Display the reason linked to the affected revision. **Implemented · verified** · [ProcessingWorkflowTests, CatalogueSearch](#a29). Only linked attempts have individual reasons.
- [x] **15A-030** · P2 · Observed usability issue — Provide direct access to affected photographs.
  - **Check** — Open the affected gallery and verify the matching revisions. **Implemented · verified** · [ProcessingWorkflowTests, PhotoGallery](#a30).
- [x] **15A-031** · P1 · Owner-requested improvement — Allow targeted retry of unsuccessful photographs.
  - **Check** — Retry the two rejected camera images only. **Implemented · verified** · [CameraAnalysisTests, ProcessingWorkflowTests](#a31). Linked attempts only.
- [ ] **15A-032** · P1 · Owner-requested improvement — Allow targeted retry of unsuccessful operations.
  - **Check** — Select the affected operation independently of successful operations. **Implemented in part · unresolved** · [ProcessingPanel, ProcessingWorkflowTests](#a32). Operation selection was build-checked.
- [x] **15A-033** · P2 · Observed usability issue — Avoid unnecessarily repeating successful work.
  - **Check** — Recheck without running the model again for unchanged inputs. **Implemented · verified** · [DescriptionJobTests, OcrTests, FacialEmbeddingTests](#a33).
- [x] **15A-034** · P1 · Owner-requested improvement — Preserve compatible existing analytical results.
  - **Check** — Retain the successful small-image fingerprint on camera retry. **Implemented · verified** · [CameraAnalysisTests, VisualCatalogueTests](#a34).
- [x] **15A-035** · P1 · Owner-requested improvement — Invalidate incompatible analytical results when processing profiles change.
  - **Check** — Reject incompatible profiles and stale detection dependencies. **Implemented · verified** · [VisualCatalogueTests, FacialEmbeddingTests, OcrTests](#a35).
- [x] **15A-036** · P1 · Owner-requested improvement — Prevent duplicate results during reprocessing.
  - **Check** — Reuse existing suggestions, vectors and OCR rows. **Implemented · verified** · [DescriptionJobTests, OcrTests, SemanticTests](#a36).
- [ ] **15A-037** · P2 · Observed usability issue — Make analytical coverage understandable for each feature.
  - **Check** — Show current and missing coverage for each feature. **Implemented in part · unresolved** · [ProcessingPanel, CatalogueProcessing](#a37). Per-feature pending counts are incomplete.
- [x] **15A-038** · P2 · Observed usability issue — Distinguish newly generated results from existing library results.
  - **Check** — Distinguish newly recorded work, reused work and current results. **Implemented · verified** · [ProcessingFeedbackTests, ProcessingWorkflowTests](#a38). Shared visual results overlap reuse.

### Geographic processing

- [ ] **15A-039** · P2 · Technical investigation — Investigate why geographic enrichment returned zero results.
  - **Check** — Trace eligibility, pack availability and the lookup path. **Investigated · unresolved** · [ReverseGeographyTests, GeographicEnrichmentWorker](#a39). Owner-specific cause unknown.
- [ ] **15A-040** · P2 · Technical investigation — Investigate why location suggestions returned zero results.
  - **Check** — Trace evidence required for temporal inference. **Investigated · unresolved** · [TemporalLocationTests](#a40). Owner-specific cause unknown.
- [x] **15A-041** · P1 · Observed usability issue — Distinguish absent GPS from unsupported GPS.
  - **Check** — Separate absent coordinates from invalid or unsupported data. **Implemented · verified** · [GeographicTests, CatalogueProcessing](#a41).
- [x] **15A-042** · P1 · Observed usability issue — Distinguish conflicting coordinate metadata from valid coordinates.
  - **Check** — Distinguish conflicting observations from valid WGS84. **Implemented · verified** · [GeographicTests, ReverseGeographyTests](#a42).
- [x] **15A-043** · P2 · Owner-requested improvement — Identify missing geographic processing prerequisites.
  - **Check** — Identify missing metadata and missing or changed packs. **Implemented · verified** · [ReverseGeographyTests, ProcessingFeedback](#a43).
- [ ] **15A-044** · P1 · Owner-requested improvement — Identify geographic lookup failures.
  - **Check** — Report lookup errors separately from ineligible records. **Implemented in part · unresolved** · [GeographicEnrichmentWorker, ProcessingFeedback](#a44). No injected lookup exception.
- [x] **15A-045** · P2 · Observed usability issue — Explain insufficient evidence for inferred locations.
  - **Check** — Report insufficient, conflicting and ineligible assessments. **Implemented · verified** · [TemporalLocationTests, CatalogueProcessing](#a45).
- [x] **15A-046** · P2 · Verification requirement — Verify geographic processing with known valid WGS84 coordinates.
  - **Check** — Resolve known synthetic coordinates in the offline pack. **Implemented · verified** · [ReverseGeographyTests](#a46).
- [x] **15A-047** · P1 · Observed usability issue — Correct established geographic defects without inventing locations.
  - **Check** — Keep invalid and conflicting coordinates out of lookups. **Implemented · verified** · [ReverseGeographyTests, GeographicTests](#a47). No confirmed lookup defect.

### Face processing and grouping accuracy

- [x] **15A-048** · P2 · Technical investigation — Investigate potentially misleading face-comparison statistics.
  - **Check** — Compare one mixed photograph with its face rows. **Implemented · verified** · [FacialEmbeddingTests, CatalogueFacialEmbeddings](#a48).
- [x] **15A-049** · P2 · Observed usability issue — Distinguish photograph counts from face-instance counts.
  - **Check** — Label photographs and face instances separately. **Implemented · verified** · [FacialEmbeddingTests, ProcessingDetails](#a49).
- [x] **15A-050** · P1 · Observed usability issue — Accurately report eligible faces, unsuitable faces and upstream exclusions.
  - **Check** — Count excluded photographs and unsuitable face instances independently. **Implemented · verified** · [FacialEmbeddingTests](#a50). Recorded attempts only.
- [x] **15A-051** · P1 · Observed usability issue — Accurately report successful face embeddings and grouped faces.
  - **Check** — Compare accepted vectors and grouped members with persisted rows. **Implemented · verified** · [FacialEmbeddingTests, PeopleTests](#a51). Cached checks may have no new attempt rows.
- [x] **15A-052** · P1 · Observed defect — Avoid presenting overlapping outcomes as distinct photograph counts.
  - **Check** — Count each mixed photograph once per stage. **Implemented · verified** · [FacialEmbeddingTests](#a52).
- [ ] **15A-053** · P2 · Technical investigation — Investigate excessive fragmentation of suggested people groups.
  - **Check** — Check synthetic chains, ambiguous candidates and incremental groups. **Investigated · unresolved** · [PeopleTests](#a53). No labelled owner ground truth.
- [x] **15A-054** · P1 · Verification requirement — Evaluate grouping improvements without weakening identity confirmation safeguards.
  - **Check** — Evaluate available evidence before changing grouping thresholds. **Implemented · verified** · [PeopleTests](#a54). No recognition threshold changes.
- [x] **15A-055** · P1 · Owner-requested improvement — Preserve existing confirmed identities during analytical reprocessing.
  - **Check** — Check human decisions and stale references after reprocessing. **Implemented · verified** · [NamedPeopleTests, FacialEmbeddingTests](#a55).

## 15B · Onboarding, components and local AI

### First-run setup and onboarding

**Acceptance** — Use a fresh setup and a saved draft. Compare minimal, all and individual selections, trusted and untrusted prerequisites, skipped setup and gallery entry. Verify explicit consent before any sensitive work.

**Owner brief conditions** — Replace the confusing Recommended feature selection with Select all and Select minimal actions. Define minimal functionality in plain language. Preserve individual feature choices and clear selection behaviour. Substantially reduce text density and unnecessary technical explanations. Automatically discover and configure trusted available components where safe. Automatically activate configured components when safe and when existing jobs permit. Preserve explicit consent for new trust decisions, downloads, model acquisition and sensitive processing. Present a simple readiness summary and actionable exceptions. Avoid requiring users to understand underlying tools, file formats or technical architecture. Preserve setup draft, resume, skip and workspace behaviour. Clearly distinguish opening the gallery from preparing or starting processing.

- [x] **15B-001** · P2 · Observed usability issue — Replace the Recommended feature selection with Select all and Select minimal.
  - **Implemented · verified** · [Setup evidence](#b1). All and minimal buttons switched feature choices in the fresh wizard.
- [x] **15B-002** · P2 · Observed usability issue — Explain what the minimal configuration provides.
  - **Implemented · verified** · [Setup evidence](#b1). Minimal showed browsing, filename search and duplicate checks.
- [x] **15B-003** · P2 · Owner-requested improvement — Retain individual feature-selection controls.
  - **Implemented · verified** · [Setup evidence](#b1). A single visual search choice survived draft resume.
- [x] **15B-004** · P2 · Owner-requested improvement — Provide clear feature-selection and clearing behaviour.
  - **Implemented · verified** · [Setup evidence](#b1). Select all and minimal toggled the same checkboxes on and off.
- [x] **15B-005** · P3 · Owner-requested improvement — Substantially reduce onboarding text density.
  - **Implemented · verified** · [Setup evidence](#b1). The constrained wizard displayed the shortened feature list.
- [x] **15B-006** · P2 · Owner-requested improvement — Remove unnecessary technical explanations from ordinary setup screens.
  - **Implemented · verified** · [Setup evidence](#b1). Feature explanations moved to help text and tooltips.
- [x] **15B-007** · P2 · Owner-requested improvement — Automatically discover available trusted components.
  - **Implemented · verified** · [Setup evidence](#b1). The wizard found the approved local CLIP installation.
- [x] **15B-008** · P2 · Owner-requested improvement — Automatically configure previously trusted available components where safe.
  - **Implemented · verified** · [Setup evidence](#b1). The reopened workspace loaded saved CLIP automatically. Checked workspace English data can also be reused.
- [x] **15B-009** · P2 · Owner-requested improvement — Automatically activate configured components when safe.
  - **Implemented · verified** · [Setup evidence](#b1). Selecting the existing English data activated OCR immediately in the idle workspace.
- [x] **15B-010** · P1 · Owner-requested improvement — Preserve explicit approval for new component trust decisions.
  - **Implemented · verified** · [Setup evidence](#b1). The discovered camera executable required approval. ComponentTests checked discovery without execution.
- [x] **15B-011** · P1 · Owner-requested improvement — Preserve explicit approval for downloads and model acquisition.
  - **Implemented · verified** · [Setup evidence](#b1). ComponentTests exercised transfer refusal and approval. Runtime tests observed no model pull.
- [x] **15B-012** · P1 · Owner-requested improvement — Preserve explicit consent for sensitive processing.
  - **Implemented · verified** · [Setup evidence](#b1). Preparing a plan left the synthetic workspace with zero active jobs.
- [x] **15B-013** · P2 · Owner-requested improvement — Display a simple overall readiness summary.
  - **Implemented · verified** · [Setup evidence](#b1). The Components summary showed three ready, zero pending and five needing setup.
- [x] **15B-014** · P2 · Observed usability issue — Clearly identify components requiring attention.
  - **Implemented · verified** · [Setup evidence](#b1). The discovered camera tool displayed Approval required.
- [x] **15B-015** · P2 · Owner-requested improvement — Provide direct actions for resolving setup exceptions.
  - **Implemented · verified** · [Setup evidence](#b1). Check and use appeared alongside the camera warning.
- [x] **15B-016** · P1 · Owner-requested improvement — Preserve setup drafts and resume functionality.
  - **Implemented · verified** · [Setup evidence](#b1). Finish later saved the feature and resumed at the same step.
- [x] **15B-017** · P1 · Owner-requested improvement — Preserve Skip setup behaviour.
  - **Implemented · verified** · [Setup evidence](#b1). Skip setup cleared the draft and completed the welcome state.
- [x] **15B-018** · P2 · Observed usability issue — Clearly distinguish opening the gallery from preparing processing.
  - **Implemented · verified** · [Setup evidence](#b1). Open photograph gallery completed setup separately from Prepare processing.
- [x] **15B-019** · P2 · Observed usability issue — Clearly distinguish preparing processing from starting processing.
  - **Implemented · verified** · [Setup evidence](#b1). Prepare processing opened a plan with no running jobs.
- [x] **15B-020** · P1 · Observed usability issue — Avoid unnecessary application restarts during setup.
  - **Implemented · verified** · [Setup evidence](#b1). Activation and return to the plan ran in the same desktop session.

### Components screen

**Acceptance** — Inspect all readiness states, expand details and return to the originating workflow after configuration. Verify attribution, automatic refresh and active-job protections.

**Owner brief conditions** — Replace verbose component presentation with a compact, understandable list. Display component names, useful readiness states and relevant actions. Move technical paths, versions, diagnostics and lengthy licensing information into expandable details while preserving mandatory attribution. Use consistent status colours, icons and labels: ready, attention required, unavailable, checking/starting and not enabled. Make unavailable components immediately obvious. Provide direct resolution actions beside unavailable states. Refresh readiness automatically following successful configuration and activation. Preserve active jobs and prevent unsafe runtime replacement. Provide clear navigation back to the originating workflow.

- [x] **15B-021** · P2 · Observed usability issue — Replace large verbose component panels with a compact component list.
  - **Implemented · verified** · [Components evidence](#b2). The constrained Components list displayed compact status rows and actions.
- [x] **15B-022** · P2 · Owner-requested improvement — Display understandable component names.
  - **Implemented · verified** · [Components evidence](#b2). The displayed names included Camera information, Text recognition and Visual search.
- [x] **15B-023** · P2 · Owner-requested improvement — Display component readiness beside each component.
  - **Implemented · verified** · [Components evidence](#b2). The status appeared next to each name.
- [x] **15B-024** · P2 · Owner-requested improvement — Display relevant configuration and resolution actions.
  - **Implemented · verified** · [Components evidence](#b2). The list exposed use, browse and approval actions.
- [x] **15B-025** · P2 · Observed usability issue — Move technical paths into expandable details.
  - **Implemented · verified** · [Components evidence](#b2). The expanded text recognition row exposed its data folder.
- [ ] **15B-026** · P2 · Observed usability issue — Move component versions into expandable details.
  - **Implemented · verification pending** · [Components evidence](#b2). The camera version check and runtime revision are displayed in details. Version disclosure was inspected in code only.
- [x] **15B-027** · P2 · Observed usability issue — Move technical diagnostics into expandable details.
  - **Implemented · verified** · [Components evidence](#b2). The expanded details included provider messages.
- [x] **15B-028** · P2 · Observed usability issue — Move lengthy licensing information into expandable details.
  - **Implemented · verified** · [Components evidence](#b2). The expanded row included the English data notice.
- [x] **15B-029** · P1 · Owner-requested improvement — Preserve required licensing notices and attribution.
  - **Implemented · verified** · [Components evidence](#b2). The English notice and copy action were present. Existing attribution strings were retained.
- [ ] **15B-030** · P2 · Owner-requested improvement — Use consistent green, amber, red, blue and grey status indicators.
  - **Implemented · verification pending** · [Components evidence](#b2). The two themes define all five colours. The captured rows showed ready and attention colours only.
- [x] **15B-031** · P3 · Owner-requested improvement — Accompany status colours with understandable text and icons.
  - **Implemented · verified** · [Components evidence](#b2). The list displayed symbols and accessible text for ready and attention states.
- [ ] **15B-032** · P2 · Observed usability issue — Make unavailable components immediately obvious.
  - **Implemented · verification pending** · [Components evidence](#b2). The unavailable and failed states have red labels. No failed installation was displayed in the desktop trial.
- [x] **15B-033** · P2 · Owner-requested improvement — Place contextual resolution buttons directly beside actionable warnings.
  - **Implemented · verified** · [Components evidence](#b2). The camera warning and its approval action appeared together.
- [x] **15B-034** · P2 · Owner-requested improvement — Automatically refresh component readiness after configuration.
  - **Implemented · verified** · [Components evidence](#b2). Selecting installed English data refreshed the row and saved the choice.
- [x] **15B-035** · P2 · Owner-requested improvement — Automatically refresh readiness after activation.
  - **Implemented · verified** · [Components evidence](#b2). OCR showed Ready immediately after activation.
- [x] **15B-036** · P1 · Owner-requested improvement — Prevent unsafe component replacement while jobs are active.
  - **Implemented · verified** · [Components evidence](#b2). A paused synthetic job kept the OCR change pending.
- [x] **15B-037** · P2 · Owner-requested improvement — Provide consistent Back navigation from Components.
  - **Implemented · verified** · [Components evidence](#b2). Back returned from Components to the gallery.
- [x] **15B-038** · P2 · Owner-requested improvement — Return users to their originating workflow.
  - **Implemented · verified** · [Components evidence](#b2). Back to processing plan restored the originating plan.
- [x] **15B-039** · P2 · Owner-requested improvement — Refresh processing readiness when returning from Components.
  - **Implemented · verified** · [Components evidence](#b2). The returned plan rechecked the missing camera prerequisite.

### Ollama and local AI management

**Acceptance** — Exercise installed, stopped, starting, running, unresponsive and unavailable states with configured and missing models. Test manual start, opt-in startup, reconnect and failure feedback using local resources only.

**Owner brief conditions** — Automatically start a previously approved trusted local AI runtime when required and authorised by user settings. Provide a prominent Start local AI action as a manual alternative. Detect installed, stopped, starting, running, unresponsive and unavailable runtime states. Distinguish runtime problems from missing or unconfigured models. Display the selected model and its readiness. Provide startup progress, understandable failures, retry and reconnect. Refresh availability without unnecessary application restarts. Keep runtime details accessible without overwhelming ordinary users. Maintain loopback-only local operation and cloud-disabled configuration. Never silently download models or enable cloud services. Never terminate an unrelated Ollama instance. Do not start photograph analysis merely because a runtime was started.

- [x] **15B-040** · P2 · Owner-requested improvement — Detect whether Ollama is installed.
  - **Implemented · verified** · [Local AI evidence](#b3). The runtime tests distinguished an installed stopped service from an absent installation.
- [x] **15B-041** · P2 · Owner-requested improvement — Detect whether Ollama is running.
  - **Implemented · verified** · [Local AI evidence](#b3). The existing Ollama instance showed Running.
- [x] **15B-042** · P2 · Owner-requested improvement — Detect whether Ollama is responding correctly.
  - **Implemented · verified** · [Local AI evidence](#b3). The loopback test rejected an invalid response as unresponsive.
- [x] **15B-043** · P2 · Observed usability issue — Distinguish an unavailable runtime from a missing model.
  - **Implemented · verified** · [Local AI evidence](#b3). The test distinguished unavailable runtime and missing model.
- [x] **15B-044** · P2 · Observed usability issue — Distinguish a missing model from an unconfigured model.
  - **Implemented · verified** · [Local AI evidence](#b3). The test distinguished an empty selection and an absent model.
- [ ] **15B-045** · P3 · Owner-requested improvement — Provide a prominent Start local AI action.
  - **Implemented · verification pending** · [Local AI evidence](#b3). The start action is conditional on a stopped, failed or unavailable service. The connected desktop could only exercise reconnect.
- [ ] **15B-046** · P2 · Proposed enhancement — Support automatic startup of a previously approved trusted runtime.
  - **Implemented · verification pending** · [Local AI evidence](#b3). The simulated launcher started a responding loopback service after opt-in. A real stopped executable was unavailable for launch testing.
- [x] **15B-047** · P2 · Proposed enhancement — Make automatic runtime startup configurable.
  - **Implemented · verified** · [Local AI evidence](#b3). The desktop persisted an explicit opt-in from the default off setting.
- [ ] **15B-048** · P2 · Owner-requested improvement — Display runtime startup progress.
  - **Implemented · verification pending** · [Local AI evidence](#b3). The startup callback ran before the simulated launch. The desktop startup indicator was not observed.
- [x] **15B-049** · P2 · Owner-requested improvement — Display the currently selected local AI model.
  - **Implemented · verified** · [Local AI evidence](#b3). The desktop displayed the selected Qwen3-VL model.
- [x] **15B-050** · P2 · Owner-requested improvement — Display model readiness.
  - **Implemented · verified** · [Local AI evidence](#b3). The connected desktop showed model ready. The loopback test covered missing models.
- [x] **15B-051** · P1 · Owner-requested improvement — Provide understandable runtime startup failure messages.
  - **Implemented · verified** · [Local AI evidence](#b3). The launcher test returned actionable failure and changed-file messages.
- [x] **15B-052** · P1 · Owner-requested improvement — Provide retry and reconnect actions.
  - **Implemented · verified** · [Local AI evidence](#b3). The launcher test exercised retry. The desktop reconnected to the existing service.
- [x] **15B-053** · P1 · Owner-requested improvement — Refresh local AI availability without restarting PhotoArchive.
  - **Implemented · verified** · [Local AI evidence](#b3). Reconnect refreshed availability in the running desktop.
- [x] **15B-054** · P2 · Owner-requested improvement — Keep advanced runtime information available without overwhelming ordinary users.
  - **Implemented · verified** · [Local AI evidence](#b3). The runtime details exposed startup preferences and approval information.
- [x] **15B-055** · P1 · Owner-requested improvement — Do not silently download AI models.
  - **Implemented · verified** · [Local AI evidence](#b3). The test observed no pull or chat requests.
- [x] **15B-056** · P1 · Owner-requested improvement — Do not enable cloud processing.
  - **Implemented · verified** · [Local AI evidence](#b3). The launcher test checked loopback binding and OLLAMA_NO_CLOUD=1.
- [x] **15B-057** · P1 · Owner-requested improvement — Do not terminate unrelated Ollama instances.
  - **Implemented · verified** · [Local AI evidence](#b3). A responding service was reused without launching a replacement. The original process remained running.
- [x] **15B-058** · P1 · Owner-requested improvement — Do not automatically begin photograph analysis merely because Ollama has started.
  - **Implemented · verified** · [Local AI evidence](#b3). The loopback test issued only inspection requests and the desktop reported no active jobs.

## 15B evidence

### B1 · Setup

Windows UI Automation exercised a fresh workspace, a constrained 610 × 560 setup window, all and minimal selections, an individual feature, draft resume, skip and both finish routes. The desktop activated the selected CLIP installation. A separate dark-theme draft registered an empty synthetic folder and opened its processing plan with zero active jobs. The camera executable remained behind an approval action.

### B2 · Components

The desktop showed the compact list in both themes and expanded text recognition details. Back returned to the gallery and to the originating plan. The latter refreshed the missing prerequisite. Keyboard focus reached Back. Selecting English data saved the path and activated OCR while idle. In a second synthetic workspace a paused visual job kept OCR pending. The original worker replacement checks still guard activation.

The captures and local UI checks are in `.artifacts/maintenance/phase15b-98060819c62547269e6aa367767006d4`. The visible ready and attention colours were checked. The complete five-state palette, unavailable rows and version disclosure still need interactive verification. Supported paths retain existing approval rules. Only previously configured components and validated workspace English data can be applied without a new selection.

### B3 · Local AI

The desktop reconnected to the existing local Ollama service and showed the selected model as ready. A synthetic preference fixture with an approved executable exercised the default-off startup setting and persisted explicit opt-in. The [runtime tests](../tests/PhotoArchive.InventoryTests/AiExperimentTests.cs) exercised stopped, missing, unresponsive and running services, missing and unconfigured models, changed executable refusal, failure, retry and a successful simulated start. The launcher test checked the loopback binding, cloud-disabled environment and existing model store. The test service received no pull or chat requests.

The existing service was left running. The real stopped-to-running sequence, start button and progress indicator remain unverified. Automatic startup is limited to an explicitly enabled description plan with a saved approval and matching executable digest. Existing services retain their own configuration. No models or dependencies were acquired.

The Release build passed with zero warnings and errors. Three architecture tests and 76 focused functional tests passed, followed by seven focused component and runtime checks after final edits. The runs overlap. The complete RC6 suite was outside this stage. Scoped cleanup reclaimed 1.85 GiB and retained the desktop. RC2–RC5 package and installation manifests matched and all listed files were present. The 10 unresolved 15A entries retain their original evidence.

## 15C · People and identity management

### People landing screen and collection cards

**Acceptance** — Open an empty collection, a suggestions-only library and a populated library. Compare visible names, group sizes, counts, thumbnail sizes, sorting and navigation against the catalogue.

**Owner brief conditions** — Display live counts for named people, suggested people and relevant outstanding reviews. When no named people exist but suggestions are available, guide users directly to suggestions. Provide useful empty states. Use context-specific search placeholders such as Find a person. Move Discover recurring people out of the card grid into an appropriate toolbar. Sort outstanding groups by useful review priority, normally largest outstanding group first. Provide adjustable thumbnail sizes. Display collection counts and pagination clearly. Make person and candidate cards conveniently clickable. Improve card sizing, spacing, alignment and representative thumbnail presentation.

- [x] **15C-001** · P2 · Owner-requested improvement — Display live counts beside Named people and Suggested people.
  - **Implemented · verified** · [People evidence](#c1). Live counts showed one named person and one suggestion on first entry.
- [x] **15C-002** · P2 · Owner-requested improvement — Display outstanding identity-review counts.
  - **Implemented · verified** · [People evidence](#c1). Two outstanding faces fell to zero as decisions were made.
- [ ] **15C-003** · P2 · Owner-requested improvement — Open or guide users to Suggested people when no named people exist but suggestions are available.
  - **Implemented · verification pending** · [People evidence](#c1). The empty named collection selects suggestions on first entry when available. Suggestions-only desktop entry was not exercised.
- [x] **15C-004** · P2 · Owner-requested improvement — Provide useful guidance when no people have been identified.
  - **Implemented · verified** · [People evidence](#c1). The empty desktop showed the review and management guidance.
- [x] **15C-005** · P3 · Owner-requested improvement — Use context-specific search placeholders such as Find a person.
  - **Implemented · verified** · [People evidence](#c1). The named view displayed Find a person.
- [x] **15C-006** · P2 · Observed usability issue — Move Discover recurring people into a dedicated toolbar.
  - **Implemented · verified** · [People evidence](#c1). Discover recurring people was visible in the toolbar.
- [x] **15C-007** · P1 · Owner-requested improvement — Prevent discovery controls from occupying person-card grid positions.
  - **Implemented · verified** · [People evidence](#c1). The queue showed cards without a discovery tile.
- [x] **15C-008** · P2 · Owner-requested improvement — Sort outstanding suggested people by useful review priority.
  - **Implemented · verified** · [People evidence](#c1). The two-group test returned the higher remaining count first.
- [x] **15C-009** · P2 · Owner-requested improvement — Prefer larger outstanding candidate groups first.
  - **Implemented · verified** · [People evidence](#c1). A three-face group preceded a two-face group.
- [x] **15C-010** · P3 · Owner-requested improvement — Provide adjustable People thumbnail sizes.
  - **Implemented · verified** · [People evidence](#c1). Both thumbnail size actions ran on the populated collection.
- [x] **15C-011** · P2 · Observed usability issue — Make entire suggested-person cards clickable.
  - Implemented · verified · The earlier review-button check passed. The completion pass clicked the suggested-person heading outside the button and opened the three-face review. Back returned to the partially reviewed group.
- [x] **15C-012** · P2 · Observed usability issue — Make named-person cards conveniently clickable.
  - Implemented · verified · The earlier Browse button check passed. The completion pass clicked the named-person heading outside the button and opened the confirmed gallery. Back returned to People.
- [x] **15C-013** · P1 · Owner-requested improvement — Provide direct access to confirmed photographs.
  - **Implemented · verified** · [People evidence](#c1). Browse Rowan opened the confirmed gallery and returned to People.
- [x] **15C-014** · P3 · Observed usability issue — Improve person-card alignment and spacing.
  - **Implemented · verified** · [People evidence](#c1). The constrained capture showed aligned thumbnails and consistent spacing.
- [x] **15C-015** · P3 · Observed usability issue — Standardise person-card sizes.
  - **Implemented · verified** · [People evidence](#c1). Card widths track the selected thumbnail size.
- [x] **15C-016** · P3 · Observed usability issue — Improve representative thumbnail presentation.
  - **Implemented · verified** · [People evidence](#c1). A square crop centred the synthetic face.
- [x] **15C-017** · P2 · Owner-requested improvement — Display collection counts and pagination clearly.
  - **Implemented · verified** · [People evidence](#c1). The page range and total were displayed. The test paged through separate groups.

### Suggested people and review queue

**Acceptance** — Confirm and reject subsets of a group, switch filters in both lists, then reopen and rediscover. Verify remaining work, names, review history and correction access.

**Owner brief conditions** — Hide fully reviewed groups from the default outstanding review queue. Apply equivalent behaviour to specialist candidate lists. Provide Awaiting review, Reviewed and All filters. Keep partially reviewed groups visible with accurate remaining counts. Immediately refresh review state following confirmation or rejection. Display completed groups using assigned identity names where unambiguous. Preserve review history and correction access. Offer progression to the next outstanding group. Preserve confirmed decisions across candidate discovery and processing runs.

- [x] **15C-018** · P2 · Observed usability issue — Hide fully reviewed candidate groups from the default outstanding queue.
  - **Implemented · verified** · [Queue evidence](#c2). Completed groups disappeared from Awaiting review.
- [x] **15C-019** · P2 · Owner-requested improvement — Apply equivalent filtering to the Recurring people view.
  - **Implemented · verified** · [Queue evidence](#c2). The specialist list displayed the same reviewed group and filter options.
- [x] **15C-020** · P2 · Owner-requested improvement — Provide an Awaiting review filter.
  - **Implemented · verified** · [Queue evidence](#c2). The default queue displayed outstanding suggestions.
- [x] **15C-021** · P2 · Owner-requested improvement — Provide a Reviewed or Completed filter.
  - **Implemented · verified** · [Queue evidence](#c2). Reviewed displayed the completed card.
- [x] **15C-022** · P2 · Owner-requested improvement — Provide an All groups filter.
  - **Implemented · verified** · [Queue evidence](#c2). All displayed the completed card alongside the shared count.
- [x] **15C-023** · P2 · Owner-requested improvement — Keep partially reviewed groups visible.
  - **Implemented · verified** · [Queue evidence](#c2). A group remained visible after a single confirmation.
- [x] **15C-024** · P1 · Owner-requested improvement — Display accurate remaining-review counts.
  - **Implemented · verified** · [Queue evidence](#c2). The outstanding count fell from three to two in the catalogue test.
- [ ] **15C-025** · P2 · Observed usability issue — Clearly distinguish untouched, partially reviewed and completed groups.
  - **Implemented · verification pending** · [Queue evidence](#c2). Untouched, partial and complete statuses follow decision counts. The untouched desktop label was not exercised.
- [x] **15C-026** · P1 · Owner-requested improvement — Refresh candidate-group status immediately after confirmation.
  - **Implemented · verified** · [Queue evidence](#c2). The review returned to the refreshed collection immediately after confirmation.
- [x] **15C-027** · P1 · Owner-requested improvement — Refresh candidate-group status immediately after rejection.
  - **Implemented · verified** · [Queue evidence](#c2). Rejecting Casey refreshed the completed card with the remaining assigned name.
- [x] **15C-028** · P2 · Owner-requested improvement — Remove completed groups from the outstanding queue without deleting history.
  - **Implemented · verified** · [Queue evidence](#c2). The reviewed filter retained the completed group and its history.
- [x] **15C-029** · P2 · Owner-requested improvement — Display assigned identity names on completed groups where unambiguous.
  - **Implemented · verified** · [Queue evidence](#c2). After rejection the remaining unambiguous name was Rowan.
- [x] **15C-030** · P1 · Owner-requested improvement — Preserve access to completed review history.
  - **Implemented · verified** · [Queue evidence](#c2). The evidence panel displayed prior decisions and the revision.
- [x] **15C-031** · P1 · Owner-requested improvement — Preserve the ability to correct previous decisions.
  - **Implemented · verified** · [Queue evidence](#c2). The correction checkbox enabled explicit replacement. The test retained rejection and correction history.
- [ ] **15C-032** · P2 · Owner-requested improvement — Provide an obvious way to continue to the next outstanding group.
  - **Implemented · verification pending** · [Queue evidence](#c2). The next-review action advanced to the remaining queue when the single group ended. A multi-group desktop transition was not exercised.
- [x] **15C-033** · P1 · Owner-requested improvement — Preserve confirmed identity associations during recurring-person discovery.
  - **Implemented · verified** · [Queue evidence](#c2). Rediscovery preserved five associations across two groups and restart preserved reviewed faces.

### Integrated identity review workflow

**Acceptance** — Start from a card, select faces, inspect the original context and assign a new or existing identity. Check confirmation, rejection, skipping, Back, next-group navigation, advanced evidence and stale inputs.

**Owner brief conditions** — Replace stacked ordinary review windows with a coherent integrated workflow. Provide consistent Back navigation and preserve the originating view. Open candidate review directly from its card. Use a searchable existing-person selector. Make creating a person and assigning an existing person clear. Combine naming and confirmation into an understandable guided workflow without weakening explicit confirmation. Display the intended identity and selected-face count before confirmation. Prioritise face thumbnails rather than filenames. Provide explicit selection checkboxes, Select all and Clear selection. Make selected and unselected faces unmistakable. Provide full-photograph context and highlight the relevant detected face. Provide a persistent action bar. Provide Confirm and review next, rejection and Skip for now actions with distinct meanings. Keep identity merging in an appropriate management workflow. Hide GUIDs, candidate identifiers, run numbers, binding details and offsets from ordinary workflows while retaining advanced evidence. Preserve correction, rejection, stale-evidence and identity-integrity safeguards.

- [x] **15C-034** · P2 · Observed usability issue — Reduce unnecessary navigation between Suggested people, Recurring people and Named people.
  - **Implemented · verified** · [Review evidence](#c3). Suggested people opened directly into review.
- [x] **15C-035** · P2 · Owner-requested improvement — Eliminate unnecessary stacked review windows.
  - **Implemented · verified** · [Review evidence](#c3). The review used the existing People content area.
- [x] **15C-036** · P2 · Owner-requested improvement — Provide a coherent integrated identity-review workflow.
  - **Implemented · verified** · [Review evidence](#c3). The desktop created Casey and assigned Rowan from the same review screen.
- [x] **15C-037** · P2 · Owner-requested improvement — Provide a consistent Back button.
  - **Implemented · verified** · [Review evidence](#c3). Back returned to People and preserved its active view.
- [ ] **15C-038** · P2 · Owner-requested improvement — Return to the previous candidate-group position after review.
  - **Implemented · verification pending** · [Review evidence](#c3). The return path restores the collection offset. A long scrolled list was not exercised.
- [x] **15C-039** · P2 · Owner-requested improvement — Open candidate review directly from its card.
  - **Implemented · verified** · [Review evidence](#c3). The review action opened the selected group directly.
- [x] **15C-040** · P2 · Observed usability issue — Clearly distinguish creating a new person from selecting an existing person.
  - **Implemented · verified** · [Review evidence](#c3). Separate name entry and existing-person controls were visible.
- [x] **15C-041** · P2 · Owner-requested improvement — Provide a searchable existing-person selector.
  - **Implemented · verified** · [Review evidence](#c3). The desktop searched for Rowan and selected the result.
- [x] **15C-042** · P2 · Observed usability issue — Simplify assigning additional candidate groups to an existing person.
  - **Implemented · verified** · [Review evidence](#c3). The two-group test assigned both groups to one person.
- [x] **15C-043** · P1 · Owner-requested improvement — Combine naming and confirmation into an understandable workflow.
  - **Implemented · verified** · [Review evidence](#c3). The name and selected faces were saved together. Invalid membership rolled back creation.
- [x] **15C-044** · P1 · Observed usability issue — Clearly display the intended identity before confirmation.
  - **Implemented · verified** · [Review evidence](#c3). The selected name appeared before confirmation.
- [x] **15C-045** · P1 · Observed usability issue — Clearly display the number of selected faces before confirmation.
  - **Implemented · verified** · [Review evidence](#c3). The selection summary displayed the number of checked faces.
- [x] **15C-046** · P2 · Owner-requested improvement — Prioritise face thumbnails over filenames.
  - **Implemented · verified** · [Review evidence](#c3). The review displayed face crops above the decision text.
- [x] **15C-047** · P1 · Owner-requested improvement — Provide explicit face-selection checkboxes.
  - **Implemented · verified** · [Review evidence](#c3). Each face had its own named checkbox.
- [x] **15C-048** · P2 · Owner-requested improvement — Provide Select all faces.
  - **Implemented · verified** · [Review evidence](#c3). Select all faces selected eligible rows.
- [x] **15C-049** · P2 · Owner-requested improvement — Provide Clear selection.
  - **Implemented · verified** · [Review evidence](#c3). Clear selection removed the checks.
- [x] **15C-050** · P2 · Observed usability issue — Make selected faces visually unmistakable.
  - **Implemented · verified** · [Review evidence](#c3). The selected face had a blue border and checkmark.
- [x] **15C-051** · P2 · Owner-requested improvement — Allow switching between face thumbnails and full photographs.
  - **Implemented · verified** · [Review evidence](#c3). The full-photo control switched to the image and back to thumbnails.
- [x] **15C-052** · P2 · Owner-requested improvement — Highlight the relevant detected face in the full photograph.
  - **Implemented · verified** · [Review evidence](#c3). The context capture showed the detected face outlined in yellow.
- [x] **15C-053** · P2 · Owner-requested improvement — Provide a persistent review action bar.
  - **Implemented · verified** · [Review evidence](#c3). The action bar stayed visible during preview and review.
- [ ] **15C-054** · P1 · Owner-requested improvement — Provide Confirm and review next.
  - **Implemented · verification pending** · [Review evidence](#c3). Confirm and review next saved only checked faces. A second group opening automatically was not exercised.
- [x] **15C-055** · P2 · Owner-requested improvement — Provide Skip for now.
  - **Implemented · verified** · [Review evidence](#c3). Skip for now returned to the pending group.
- [x] **15C-056** · P1 · Observed usability issue — Clearly distinguish skipping from rejecting a face.
  - **Implemented · verified** · [Review evidence](#c3). A skipped group remained pending. Rejection recorded a separate decision.
- [x] **15C-057** · P2 · Observed usability issue — Move Merge identities into a dedicated management workflow.
  - **Implemented · verified** · [Review evidence](#c3). Management retains merging. The identity regression exercised a merge.
- [x] **15C-058** · P2 · Observed usability issue — Replace source GUIDs with understandable folder names and paths.
  - **Implemented · verified** · [Review evidence](#c3). The review displayed source names and paths.
- [x] **15C-059** · P2 · Observed usability issue — Hide candidate identifiers, run numbers, binding details and offsets from ordinary review screens.
  - **Implemented · verified** · [Review evidence](#c3). Ordinary review displayed no technical identifiers. The specialist accessibility labels were checked again after correction.
- [x] **15C-060** · P2 · Owner-requested improvement — Retain technical identity evidence in advanced details.
  - **Implemented · verified** · [Review evidence](#c3). Expanded history displayed detection, source, run and decision details.
- [x] **15C-061** · P1 · Owner-requested improvement — Preserve explicit human confirmation and stale-evidence safeguards.
  - **Implemented · verified** · [Review evidence](#c3). Stale group and decision versions were refused. Naming alone made no association.

### Finding additional photographs of known people

**Acceptance** — Use confirmed references with known possible matches, distractors and unassigned faces. Check rankings, uncertainty labels and explicit confirmation before identity changes.

**Owner brief conditions** — Provide a Find more photographs of this person workflow using confirmed reference faces. Investigate and implement useful ranking of additional unassigned candidates where supported. Clearly distinguish potential matches from confirmed identities. Require explicit human confirmation. Do not automatically propagate identity decisions or weaken recognition safeguards.

- [x] **15C-062** · P2 · Proposed enhancement — Provide a Find more photographs of this person action.
  - **Implemented · verified** · [Matches evidence](#c4). The named card opened the match view.
- [x] **15C-063** · P1 · Proposed enhancement — Use confirmed faces as references for finding potential matches.
  - **Implemented · verified** · [Matches evidence](#c4). Confirmed reference faces produced two eligible suggestions.
- [ ] **15C-064** · P2 · Technical investigation — Investigate useful ranking of additional unassigned candidate faces.
  - **Implemented · verification pending** · [Matches evidence](#c4). The test compared matching vectors and excluded an explicitly rejected pair. Separate distractors were not tested in this workflow.
- [x] **15C-065** · P2 · Proposed enhancement — Suggest existing named identities for additional candidate groups where supported.
  - **Implemented · verified** · [Matches evidence](#c4). The group displayed Rowan as a possible identity.
- [x] **15C-066** · P1 · Proposed enhancement — Clearly distinguish suggested identities from confirmed identities.
  - **Implemented · verified** · [Matches evidence](#c4). Potential matches were labelled as suggestions.
- [x] **15C-067** · P1 · Owner-requested improvement — Require explicit human confirmation of additional matches.
  - **Implemented · verified** · [Matches evidence](#c4). The search left the confirmed count unchanged until a separate confirmation.
- [x] **15C-068** · P1 · Owner-requested improvement — Prevent automatic propagation of uncertain identity associations.
  - **Implemented · verified** · [Matches evidence](#c4). The match and reference were checked again before writing.

### Custom person cover photographs

**Acceptance** — Preview and save a cover, restart, rerun discovery, remove a link and restore automatic selection. Compare private preferences, originals, sidecars and identity records.

**Owner brief conditions** — Allow manual selection of a person's cover photograph or confirmed face. Provide a preview before saving. Allow crop, positioning and zoom adjustments. Persist the selection across restarts and processing runs. Provide Restore automatic cover. Handle unavailable or no-longer-associated photographs gracefully. Preserve the user's preference where possible. Keep the preference private in the catalogue. Do not modify originals, sidecars, embeddings or recognition decisions.

- [x] **15C-069** · P2 · Owner-requested improvement — Allow manually changing a named person's representative photograph.
  - **Implemented · verified** · [Covers evidence](#c5). Change cover photograph opened the private editor.
- [x] **15C-070** · P1 · Owner-requested improvement — Allow selecting a cover from existing confirmed photographs.
  - **Implemented · verified** · [Covers evidence](#c5). The editor offered confirmed photographs and refused unconfirmed input.
- [x] **15C-071** · P2 · Owner-requested improvement — Allow selecting the representative face within a photograph.
  - **Implemented · verified** · [Covers evidence](#c5). The test persisted a specific face in a multi-face photograph. The desktop sample showed one face per photo.
- [x] **15C-072** · P2 · Owner-requested improvement — Provide a cover-photograph preview before saving.
  - **Implemented · verified** · [Covers evidence](#c5). The crop preview appeared before saving.
- [x] **15C-073** · P2 · Owner-requested improvement — Allow manual crop adjustment.
  - **Implemented · verified** · [Covers evidence](#c5). The editor accepted positioning and zoom adjustments.
- [x] **15C-074** · P3 · Owner-requested improvement — Allow manual positioning.
  - **Implemented · verified** · [Covers evidence](#c5). Horizontal and vertical controls were exercised.
- [x] **15C-075** · P3 · Owner-requested improvement — Allow zoom adjustment.
  - **Implemented · verified** · [Covers evidence](#c5). Zoom changed to 1.5 and persisted.
- [x] **15C-076** · P2 · Observed usability issue — Improve automatic face centring and aspect ratios.
  - **Implemented · verified** · [Covers evidence](#c5). The square preview centred the face with its aspect preserved.
- [x] **15C-077** · P1 · Owner-requested improvement — Persist the chosen cover across application restarts.
  - **Implemented · verified** · [Covers evidence](#c5). Reopening the desktop restored the saved zoom.
- [ ] **15C-078** · P1 · Owner-requested improvement — Preserve manually chosen covers during processing.
  - **Implemented · verification pending** · [Covers evidence](#c5). The preference is independent of processing rows. Forced detector replacement was not exercised with a saved cover.
- [x] **15C-079** · P1 · Owner-requested improvement — Preserve manually chosen covers during recurring-person discovery.
  - **Implemented · verified** · [Covers evidence](#c5). Rediscovery preserved the custom cover.
- [x] **15C-080** · P2 · Owner-requested improvement — Provide Restore automatic cover.
  - **Implemented · verified** · [Covers evidence](#c5). Restore automatic cover cleared the selection.
- [x] **15C-081** · P2 · Owner-requested improvement — Handle temporarily unavailable cover photographs gracefully.
  - **Implemented · verified** · [Covers evidence](#c5). The collection prioritises available photos. The offline fixture withheld the custom crop and restored it on reconnection.
- [x] **15C-082** · P2 · Owner-requested improvement — Handle removed identity associations safely.
  - **Implemented · verified** · [Covers evidence](#c5). Removing the association excluded its custom cover.
- [x] **15C-083** · P2 · Owner-requested improvement — Retain the cover preference where possible.
  - **Implemented · verified** · [Covers evidence](#c5). The saved preference survived the unavailable association.
- [x] **15C-084** · P2 · Owner-requested improvement — Store cover preferences privately in the catalogue.
  - **Implemented · verified** · [Covers evidence](#c5). The migration created a private cover table and retained the prior catalogue backup.
- [x] **15C-085** · P1 · Owner-requested improvement — Do not modify original photographs, XMP sidecars, embeddings or identity decisions when changing covers.
  - **Implemented · verified** · [Covers evidence](#c5). The test compared original and XMP hashes, vectors and human decisions before and after cover changes.

## 15C evidence

### C1 · People

Windows UI Automation exercised an empty library, a populated synthetic collection, both thumbnail controls and confirmed gallery navigation. The light-theme People view was checked at 1,050 × 760. A clipped search prompt was shortened. The desktop captures are in `.artifacts/maintenance/phase15c-33e8f6bdd30148e19bf3a57beb83f070`. The synthetic trial used three copies of one drawing with scripted detections. The owner catalogue was excluded.

### C2 · Queue

The [collection tests](../tests/PhotoArchive.InventoryTests/CollectionTests.cs) exercised untouched, partial, completed and rejected states, paging, descending remaining counts, two separate groups assigned to one person, rediscovery and restart. The desktop checked Awaiting review, Reviewed and All. The specialist list displayed Rowan with two confirmations and one rejection. The saved review history remained accessible.

### C3 · Review

The desktop trial used direct card actions, face checkboxes, select all, clear, a highlighted full photograph, skipping, naming Casey, searching for Rowan, confirming and correcting a decision by rejection. The dark-theme evidence panel showed the prior decision. The name and review write share one transaction. The tests refused stale group evidence and rolled back a new name after a failed selection. A second group opening automatically and restoration of a long scrolled list still need desktop verification.

### C4 · Matches

The matching workflow uses up to 64 confirmed references and returns at most 100 candidates. It excludes existing decisions, rejected pairs, stale evidence and incompatible profiles. A separate group hint compares up to 256 references and uses the existing representative and separation thresholds. The tests exercised duplicate vectors, explicit rejection and confirmation. The desktop displayed a possible identity and a separate match review. These correlated fixtures cannot establish recognition performance or fragmentation in the owner's library. The 15A-053 investigation remains open.

### C5 · Covers

Schema 30 adds private cover preferences. A schema 29 fixture migrated with a verified backup containing the original review. The cover tests checked multi-face selection, reopening, rediscovery, offline fallback, restored availability, removed associations and automatic reset. The desktop saved a zoomed crop, reopened it in dark mode, changed both position controls and restored automatic selection. Original and XMP hashes, embedding bytes and identity decisions matched across cover edits. All three desktop fixture original hashes also matched. Forced analytical replacement with a saved cover remains unverified.

The Release build passed with zero warnings or errors. Three architecture tests passed. The first functional run recorded 67 passes, three gated skips and one SQL failure. The corrected query passed focused retests. A separate migration test exposed a pooled backup handle and passed after disabling pooling in that test. Final focused runs passed 12 identity and grouping checks and three cover and collection checks. Runs overlap. A synthetic PNG with a gamma declaration was excluded by the analytical decoder. The desktop fixture used an untagged synthetic drawing. Full RC6 qualification remains pending.

Scoped cleanup reclaimed 1.85 GiB. The retained desktop and RC2–RC5 rollback resources remain available. The 16 earlier outstanding entries retain their original evidence.

## 15D · Search, browsing, processing experience and polish

### Search modes and scope

**Acceptance** — Search a fixture with the same name in a folder and a confirmed identity. Check each field, case variants, exact names, empty results and visual mode independently.

**Owner brief conditions** — Verify confirmed-person search accuracy. Preserve broad text search across supported fields. Provide dedicated confirmed-people search. Provide field-specific search for filenames, folders/paths, titles/descriptions, keywords, OCR and other existing supported metadata. Preserve visual search as a distinct mode. Clearly display the active search scope. Explain actual matching fields and evidence. Distinguish path-only name matches from confirmed-person matches. Preserve case-insensitive, exact-filename and zero-result behaviour. Use context-specific search placeholders and useful empty states. Display total matching counts and current page ranges distinctly. Provide a visible Searching photographs activity indicator. Clearly distinguish stale previous results from pending new results. Prevent stale or cancelled searches from replacing newer results. Retain existing visual-search coverage and weak-match explanations.

- [x] **15D-001** · P1 · Verification requirement — Verify confirmed-person search accuracy.
  - Implemented · verified · Rowan returned two broad hits and one confirmed association. The alias and path-only controls passed.
- [x] **15D-002** · P1 · Observed usability issue — Clearly distinguish broad text search from confirmed-person search.
  - Implemented · verified · Rowan returned two broad hits and one confirmed association. The alias and path-only controls passed.
- [x] **15D-003** · P1 · Owner-requested improvement — Preserve broad All text search.
  - Implemented · verified · Rowan returned two broad hits and one confirmed association. The alias and path-only controls passed.
- [x] **15D-004** · P1 · Owner-requested improvement — Provide a dedicated Confirmed people search mode.
  - Implemented · verified · Rowan returned two broad hits and one confirmed association. The alias and path-only controls passed.
- [x] **15D-005** · P2 · Owner-requested improvement — Provide filename-specific search.
  - Implemented · verified · Filename and folder searches returned the expected synthetic file and match source.
- [x] **15D-006** · P2 · Owner-requested improvement — Provide folder or path-specific search.
  - Implemented · verified · Filename and folder searches returned the expected synthetic file and match source.
- [x] **15D-007** · P2 · Owner-requested improvement — Provide title and description search.
  - Implemented · verified · Reviewed and observed text tests passed. The desktop displayed the reviewed title and keyword.
- [x] **15D-008** · P2 · Owner-requested improvement — Provide keyword search.
  - Implemented · verified · Reviewed and observed text tests passed. The desktop displayed the reviewed title and keyword.
- [x] **15D-009** · P2 · Owner-requested improvement — Provide OCR text search.
  - Implemented · verified · The OCR fixture returned the current recognised phrase with its text label.
- [ ] **15D-010** · P2 · Owner-requested improvement — Expose other appropriate existing searchable metadata fields.
  - Implemented · verification pending · Camera filtering passed. The remaining metadata modes, visual provider and placeholder changes need desktop checks.
- [ ] **15D-011** · P1 · Owner-requested improvement — Preserve Visual content search as a distinct mode.
  - Implemented · verification pending · Camera filtering passed. The remaining metadata modes, visual provider and placeholder changes need desktop checks.
- [x] **15D-012** · P1 · Owner-requested improvement — Display the active search scope prominently.
  - Implemented · verified · Camera filtering passed. The remaining metadata modes, visual provider and placeholder changes need desktop checks.
- [ ] **15D-013** · P3 · Owner-requested improvement — Update search placeholders according to the selected mode.
  - Implemented · verification pending · Camera filtering passed. The remaining metadata modes, visual provider and placeholder changes need desktop checks.
- [x] **15D-014** · P1 · Owner-requested improvement — Preserve case-insensitive text matching.
  - Implemented · verified · Case variants, exact filenames and empty results passed. The desktop showed No matches for a folder-only name in People.
- [x] **15D-015** · P1 · Owner-requested improvement — Preserve exact-filename search behaviour.
  - Implemented · verified · Case variants, exact filenames and empty results passed. The desktop showed No matches for a folder-only name in People.
- [x] **15D-016** · P1 · Owner-requested improvement — Preserve correct zero-result behaviour.
  - Implemented · verified · Case variants, exact filenames and empty results passed. The desktop showed No matches for a folder-only name in People.
- [x] **15D-017** · P2 · Owner-requested improvement — Provide helpful no-results guidance.
  - Implemented · verified · Case variants, exact filenames and empty results passed. The desktop showed No matches for a folder-only name in People.

### Search explanations and feedback

**Acceptance** — Compare each displayed match reason with the actual field. Inspect counts, pages, weak visual matches and cancelled or superseded queries.

- [x] **15D-018** · P2 · Observed usability issue — Explain why each photograph matched a search.
  - Implemented · verified · The desktop showed distinct folder, filename, confirmed person and review labels. The inspector showed the searched term and matching field.
- [x] **15D-019** · P2 · Owner-requested improvement — Identify the actual matching information fields.
  - Implemented · verified · The desktop showed distinct folder, filename, confirmed person and review labels. The inspector showed the searched term and matching field.
- [x] **15D-020** · P1 · Observed usability issue — Distinguish folder-name matches from confirmed-person matches.
  - Implemented · verified · The desktop showed distinct folder, filename, confirmed person and review labels. The inspector showed the searched term and matching field.
- [x] **15D-021** · P2 · Observed usability issue — Make it clear that a matching filename or path does not establish a person's presence.
  - Implemented · verified · The desktop showed distinct folder, filename, confirmed person and review labels. The inspector showed the searched term and matching field.
- [x] **15D-022** · P2 · Owner-requested improvement — Provide understandable matching evidence in the photograph inspector.
  - Implemented · verified · The desktop showed distinct folder, filename, confirmed person and review labels. The inspector showed the searched term and matching field.
- [x] **15D-023** · P2 · Owner-requested improvement — Display total matching photograph counts.
  - Implemented · verified · The gallery showed 1–30 of 130 and 61–120 of 135.
- [x] **15D-024** · P2 · Observed usability issue — Distinguish total results from the current page count.
  - Implemented · verified · The gallery showed 1–30 of 130 and 61–120 of 135.
- [ ] **15D-025** · P2 · Owner-requested improvement — Display a visible Searching photographs indicator.
  - Implemented · verification pending · Pending queries hide the old cards and cancel obsolete requests. Pre-cancellation passed. A controlled in-flight race remains open.
- [ ] **15D-026** · P2 · Observed usability issue — Distinguish previous gallery contents from pending search results.
  - Implemented · verification pending · Pending queries hide the old cards and cancel obsolete requests. Pre-cancellation passed. A controlled in-flight race remains open.
- [ ] **15D-027** · P1 · Owner-requested improvement — Prevent stale or cancelled searches from replacing newer results.
  - Implemented · verification pending · Pending queries hide the old cards and cancel obsolete requests. Pre-cancellation passed. A controlled in-flight race remains open.
- [ ] **15D-028** · P1 · Owner-requested improvement — Preserve visual-search coverage explanations.
  - Implemented · verification pending · Synthetic vectors produced stronger and weak labels. Live model coverage and owner understanding need checking.
- [x] **15D-029** · P2 · Observed usability issue — Explain that visually ranked results may include weak matches.
  - Implemented · verified · Synthetic vectors produced stronger and weak labels. Live model coverage and owner understanding need checking.
- [ ] **15D-030** · P2 · Observed usability issue — Make search behaviour understandable without database or search-engine knowledge.
  - Implemented · verification pending · Synthetic vectors produced stronger and weak labels. Live model coverage and owner understanding need checking.

### Processing scope and presets

**Acceptance** — Reopen the last discovered folder and change presets, subfolders and prerequisites. Compare the reviewed scope and omissions with the enqueued jobs, including an empty saved-place list.

**Owner brief conditions** — Default to the previously discovered scope when appropriate, with the included subfolder setting and photograph count prominently visible. Never silently expand scope. Simplify presets to Minimal, All features and Custom, or an equivalent owner-understandable presentation. Hide detailed operation configuration behind progressive disclosure when a preset is selected. Preserve the originating preset context when modified. Provide a Prepare processing workflow that resolves trusted available prerequisites. Refresh readiness when returning from Components. Summarise all blocking operations prominently beside the primary action. Provide contextual resolution buttons directly beside actionable warnings. Gracefully handle inapplicable operations, including matching saved places when none exist. Clearly disclose omitted operations and obtain appropriate acceptance before starting a reduced plan. Preserve explicit approval and exact processing scope. Use consistent meaningful status colours, icons and labels.

- [x] **15D-031** · P1 · Owner-requested improvement — Default processing to the previously discovered scope where appropriate.
  - Implemented · verified · The desktop inherited recursive discovery with 135 known photos. Clearing recursion gave six and survived a Components round trip.
- [x] **15D-032** · P3 · Owner-requested improvement — Retain and prominently display the previous subfolder setting.
  - Implemented · verified · The desktop inherited recursive discovery with 135 known photos. Clearing recursion gave six and survived a Components round trip.
- [x] **15D-033** · P1 · Owner-requested improvement — Display the photograph count associated with the proposed scope.
  - Implemented · verified · The desktop inherited recursive discovery with 135 known photos. Clearing recursion gave six and survived a Components round trip.
- [x] **15D-034** · P1 · Owner-requested improvement — Never silently expand the processing scope.
  - Implemented · verified · The desktop inherited recursive discovery with 135 known photos. Clearing recursion gave six and survived a Components round trip.
- [x] **15D-035** · P3 · Observed usability issue — Simplify processing presets to Minimal, All features and Custom or an equivalent clear presentation.
  - Implemented · verified · The desktop selected Minimal, All features and Custom. Recommended remains available.
- [ ] **15D-036** · P2 · Observed usability issue — Hide individual operation settings behind expandable controls when using a preset.
  - Implemented · verification pending · Individual controls expand for custom choices and blockers. The reduced plan retained All features. Manual edits need checking.
- [ ] **15D-037** · P1 · Owner-requested improvement — Preserve the originating preset name when operations are modified.
  - Implemented · verification pending · Individual controls expand for custom choices and blockers. The reduced plan retained All features. Manual edits need checking.
- [ ] **15D-038** · P2 · Owner-requested improvement — Provide a Prepare processing workflow.
  - Implemented · verification pending · Preparation checks saved paths and uses the existing activation guard. A trusted activation during preparation needs a live fixture.
- [ ] **15D-039** · P2 · Owner-requested improvement — Resolve trusted available prerequisites during preparation.
  - Implemented · verification pending · Preparation checks saved paths and uses the existing activation guard. A trusted activation during preparation needs a live fixture.
- [x] **15D-040** · P2 · Owner-requested improvement — Automatically refresh processing readiness after component changes.
  - Implemented · verified · Returning from Components refreshed the plan and preserved the six-photo scope.
- [x] **15D-041** · P3 · Owner-requested improvement — Prominently summarise all blocking operations beside Start processing.
  - Implemented · verified · The plan displayed unavailable operations and contextual resolution buttons. Check placement and individual actions at narrow sizes.
- [ ] **15D-042** · P2 · Owner-requested improvement — Provide contextual resolution buttons beside actionable warnings.
  - Implemented · verification pending · The plan displayed unavailable operations and contextual resolution buttons. Check placement and individual actions at narrow sizes.
- [x] **15D-043** · P2 · Owner-requested improvement — Gracefully handle operations that are not applicable.
  - Implemented · verified · The reduced plan disclosed missing tools, absent saved places and dependent omissions. Start required explicit acceptance.
- [x] **15D-044** · P2 · Owner-requested improvement — Handle saved-place matching when no saved places exist.
  - Implemented · verified · The reduced plan disclosed missing tools, absent saved places and dependent omissions. Start required explicit acceptance.
- [x] **15D-045** · P2 · Observed usability issue — Clearly disclose excluded operations.
  - Implemented · verified · The reduced plan disclosed missing tools, absent saved places and dependent omissions. Start required explicit acceptance.
- [x] **15D-046** · P2 · Observed usability issue — Explain why operations are excluded.
  - Implemented · verified · The reduced plan disclosed missing tools, absent saved places and dependent omissions. Start required explicit acceptance.
- [x] **15D-047** · P2 · Owner-requested improvement — Obtain acceptance before starting a reduced processing plan.
  - Implemented · verified · The reduced plan disclosed missing tools, absent saved places and dependent omissions. Start required explicit acceptance.
- [ ] **15D-048** · P3 · Owner-requested improvement — Apply consistent status colours, icons and labels to processing operations.
  - Implemented · verification pending · Status text, warning accents and activity bars are present. Verify animation and contrast under both themes.

### Processing activity and progress

**Acceptance** — Observe checks and processing with known and unknown totals, stalled work and reduced motion. Verify responsiveness, operation labels, elapsed time and estimate expiry.

**Owner brief conditions** — Add animated activity indicators during background checks and processing. Identify the current check or operation. Display indeterminate activity when percentage completion is unknown. Keep the application responsive. Make the persistent active Jobs control substantially more prominent. Add a spinner or subtle pulsing accent while jobs are actively running. Stop active animation when paused or completed. Respect reduced-motion preferences. Clearly distinguish idle, running, paused, failed and completed-with-warning states. Provide separate overall-job and current-operation progress. Display elapsed time. Display estimated remaining time only when reliably calculable. Avoid stale or misleading estimates. Highlight metadata and processing warnings with affected counts where available. Simplify completed-job summaries. Provide a prominent View results action. Reduce competing equally prominent actions. Preserve detailed diagnostics through progressive disclosure. Preserve durable pause, resume, cancellation, retry and restart recovery.

- [ ] **15D-049** · P2 · Owner-requested improvement — Add animated spinners during background checks.
  - Implemented · verification pending · Status text, warning accents and activity bars are present. Verify animation and contrast under both themes.
- [x] **15D-050** · P2 · Owner-requested improvement — Add animated activity indicators during processing.
  - Implemented · verified · A running binary job displayed activity and progress controls.
- [ ] **15D-051** · P2 · Owner-requested improvement — Identify the component currently being checked.
  - Implemented · verification pending · Component and operation labels use the shared activity control. Check indeterminate animation and sustained responsiveness.
- [x] **15D-052** · P2 · Owner-requested improvement — Identify the current processing operation.
  - Implemented · verified · Component and operation labels use the shared activity control. Check indeterminate animation and sustained responsiveness.
- [ ] **15D-053** · P2 · Owner-requested improvement — Display indeterminate progress when percentage completion is unknown.
  - Implemented · verification pending · Component and operation labels use the shared activity control. Check indeterminate animation and sustained responsiveness.
- [ ] **15D-054** · P2 · Owner-requested improvement — Keep the application responsive during checks and processing.
  - Implemented · verification pending · Component and operation labels use the shared activity control. Check indeterminate animation and sustained responsiveness.
- [x] **15D-055** · P2 · Owner-requested improvement — Display separate overall-job and current-operation progress indicators.
  - Implemented · verified · A running job showed operation counts, the current progress control and increasing elapsed time.
- [x] **15D-056** · P2 · Owner-requested improvement — Display elapsed processing time.
  - Implemented · verified · A running job showed operation counts, the current progress control and increasing elapsed time.
- [ ] **15D-057** · P2 · Owner-requested improvement — Display estimated remaining time when reliably calculable.
  - Implemented · verification pending · Estimates require three recent advancing samples and at least ten completed items. Test reliability with a stalled worker.
- [x] **15D-058** · P1 · Owner-requested improvement — Remove stale or misleading remaining-time estimates.
  - Implemented · verified · Reopened completed results showed elapsed time without an estimate or activity bar.
- [ ] **15D-059** · P2 · Owner-requested improvement — Respect reduced-motion preferences.
  - Implemented · verification pending · The desktop queries the Windows client-area animation setting. A reduced-motion session remains open.

### Jobs navigation and results

**Acceptance** — Exercise active, paused, failed, resumed and completed jobs with warnings. Check result actions, affected counts, diagnostics and recovery after reopening.

- [x] **15D-060** · P3 · Observed usability issue — Make the persistent Jobs button substantially more prominent while processing.
  - Implemented · verified · The pinned Jobs action showed active processing and a highlighted state.
- [ ] **15D-061** · P1 · Owner-requested improvement — Add a spinner or subtle pulsing accent to the active Jobs button.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [ ] **15D-062** · P2 · Owner-requested improvement — Stop active animation when jobs are paused or completed.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [ ] **15D-063** · P2 · Owner-requested improvement — Visually distinguish idle, running, paused, failed and completed jobs.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [ ] **15D-064** · P2 · Observed usability issue — Clearly distinguish successful completion from completion with warnings.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [ ] **15D-065** · P2 · Owner-requested improvement — Highlight metadata processing warnings.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [ ] **15D-066** · P2 · Owner-requested improvement — Display affected-photograph counts where reliably available.
  - Implemented · verification pending · The desktop showed paused, running and completed states. Verify animation transitions, failure and warning presentation with affected counts.
- [x] **15D-067** · P2 · Observed usability issue — Simplify completed-job summaries.
  - Implemented · verified · View results expanded the completed job and reported 3,204 checked photographs and two groups.
- [x] **15D-068** · P3 · Owner-requested improvement — Provide a prominent View results action.
  - Implemented · verified · View results expanded the completed job and reported 3,204 checked photographs and two groups.
- [ ] **15D-069** · P3 · Observed usability issue — Reduce the number of competing equally prominent action buttons.
  - Implemented · verification pending · The panel groups operation details and diagnostics. Check action hierarchy and diagnostic access on a failed workflow.
- [ ] **15D-070** · P2 · Owner-requested improvement — Keep detailed processing diagnostics available through progressive disclosure.
  - Implemented · verification pending · The panel groups operation details and diagnostics. Check action hierarchy and diagnostic access on a failed workflow.
- [x] **15D-071** · P1 · Owner-requested improvement — Preserve durable pause and resume.
  - Implemented · verified · Workflow tests exercised durable controls, retry and interruption. Desktop Resume and restart completed the interrupted scan.
- [x] **15D-072** · P1 · Owner-requested improvement — Preserve cancellation and targeted retry.
  - Implemented · verified · Workflow tests exercised durable controls, retry and interruption. Desktop Resume and restart completed the interrupted scan.
- [x] **15D-073** · P1 · Owner-requested improvement — Preserve restart and interruption recovery.
  - Implemented · verified · Workflow tests exercised durable controls, retry and interruption. Desktop Resume and restart completed the interrupted scan.

### Application navigation

**Acceptance** — Navigate through previews and secondary screens, then return by keyboard and mouse. Compare selected photos, filters, sort order and scroll position.

**Owner brief conditions** — Provide a consistent Back button near the top of secondary screens. Provide an obvious way to close photograph previews and return to the gallery. Preserve the previous view, selection, filters and relevant scroll position. Avoid unnecessary secondary windows. Implement an Are you sure you want to quit PhotoArchive? confirmation dialog. Apply consistent confirmation behaviour to the main window close button, Alt+F4 and application exit commands. Provide Cancel and Quit actions. Include contextual warnings for active jobs and unsaved changes. Avoid duplicate or contradictory confirmation dialogs. Ensure cancelling exit leaves the workspace and jobs intact. Ensure confirmed exit follows existing safe shutdown and recovery semantics. Do not confuse closing a preview or secondary view with exiting the application.

- [x] **15D-074** · P2 · Owner-requested improvement — Provide a consistent Back button near the top of secondary screens.
  - Implemented · verified · Top Back actions returned from Albums, Events, People, Saved places, Settings, private review and the metadata view. The comparison and picker use the same placement.
- [x] **15D-075** · P2 · Owner-requested improvement — Provide an obvious way to close photograph previews.
  - Implemented · verified · Closing the preview returned to the gallery in the same running desktop.
- [x] **15D-076** · P2 · Owner-requested improvement — Return users from photograph previews to their previous gallery.
  - Implemented · verified · Closing the preview returned to the gallery in the same running desktop.
- [x] **15D-077** · P2 · Observed usability issue — Avoid closing the application when closing a photograph preview.
  - Implemented · verified · Closing the preview returned to the gallery in the same running desktop.
- [x] **15D-078** · P2 · Observed usability issue — Reduce unnecessary secondary windows.
  - Implemented · verified · The gallery opened metadata and face evidence in place. The preview and private review stayed in the gallery. The contextual processing plan also opened in the originating collection.
- [x] **15D-079** · P1 · Owner-requested improvement — Preserve the previous view when returning from specialist screens.
  - Implemented · verified · The desktop returned from People, Jobs and Components to the originating view.
- [x] **15D-080** · P1 · Owner-requested improvement — Preserve relevant photograph selections.
  - Implemented · verified · The second page retained 30 photographs selected on the first page.
- [x] **15D-081** · P1 · Owner-requested improvement — Preserve gallery filters.
  - Implemented · verified · The gallery retained the search term after cancelling exit and returning from inspection.
- [ ] **15D-082** · P1 · Owner-requested improvement — Preserve sorting preferences.
  - Implemented · verification pending · Gallery refresh restores the previous scroll offset and keeps the sort choice. Test long collections and alternative sort orders.
- [ ] **15D-083** · P1 · Owner-requested improvement — Preserve relevant scroll positions.
  - Implemented · verification pending · Gallery refresh restores the previous scroll offset and keeps the sort choice. Test long collections and alternative sort orders.
- [x] **15D-084** · P2 · Owner-requested improvement — Provide consistent navigation across modified workflows.
  - Implemented · verified · Back returned from comparison and processing to the selected person photograph. Escape returned from evidence to preview and then to the filtered gallery. The selection survived both returns.

### Application exit confirmation

**Acceptance** — Try each exit command with idle, busy and unsaved work. Cancel and confirm separately. Verify exactly one prompt and correct recovery on restart.

- [x] **15D-085** · P1 · Owner-requested improvement — Display an Are you sure you want to quit PhotoArchive? confirmation dialog.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-086** · P1 · Owner-requested improvement — Apply exit confirmation to the main window close button.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-087** · P1 · Owner-requested improvement — Apply exit confirmation to Alt+F4.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-088** · P1 · Owner-requested improvement — Apply exit confirmation to application exit commands.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-089** · P1 · Owner-requested improvement — Provide an explicit Cancel action.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-090** · P1 · Owner-requested improvement — Provide an explicit Quit PhotoArchive action.
  - Implemented · verified · The desktop displayed the exact question with Cancel and Quit PhotoArchive for main close, targeted Alt+F4 and the sidebar command.
- [x] **15D-091** · P2 · Owner-requested improvement — Warn users when active processing jobs exist.
  - Implemented · verified · The desktop showed separate active-job and unsaved-plan warnings.
- [x] **15D-092** · P2 · Owner-requested improvement — Warn users when unsaved changes exist.
  - Implemented · verified · The desktop showed separate active-job and unsaved-plan warnings.
- [x] **15D-093** · P1 · Observed usability issue — Avoid duplicate or contradictory confirmation dialogs.
  - Implemented · verified · One prompt appeared per tested request. Cancel retained the workspace and query.
- [x] **15D-094** · P1 · Owner-requested improvement — Ensure cancelling exit preserves the current workspace.
  - Implemented · verified · One prompt appeared per tested request. Cancel retained the workspace and query.
- [x] **15D-095** · P1 · Owner-requested improvement — Ensure cancelling exit leaves active jobs unaffected.
  - Implemented · verified · Cancel left a paused job paused and a running job processing. Confirmed quit and restart recovered all 3,204 binary checks.
- [x] **15D-096** · P1 · Owner-requested improvement — Ensure confirmed exit follows safe shutdown behaviour.
  - Implemented · verified · Cancel left a paused job paused and a running job processing. Confirmed quit and restart recovered all 3,204 binary checks.
- [x] **15D-097** · P1 · Owner-requested improvement — Preserve catalogue integrity and job recovery after confirmed exit.
  - Implemented · verified · Cancel left a paused job paused and a running job processing. Confirmed quit and restart recovered all 3,204 binary checks.
- [x] **15D-098** · P2 · Observed usability issue — Distinguish closing secondary views from quitting the application.
  - Implemented · verified · The close-preview action returned to browsing without a quit prompt.

### Gallery and pagination

**Acceptance** — Browse missing, pending and known dates. Change page size, filters and collection, then reopen and check the range, card layout and loading controls.

**Owner brief conditions** — Display filenames as a fallback when capture dates are unavailable. Distinguish Date not yet checked from Date unknown. Provide actionable guidance when metadata has not been extracted. Preserve photographs-per-page preferences across gallery and collection views. Preserve relevant navigation, scroll, filter, sorting and selection context. Standardise pagination controls. Improve collection headings and active-filter descriptions. Avoid awkward card clipping. Display confirmed people in the main photograph inspector. Distinguish confirmed identities from unreviewed suggestions. Provide direct access to identity review. Reduce unnecessary duplication between main and specialist inspectors. Make folder and path information easy to find. Explain metadata conflicts and link to their specific evidence. Distinguish missing optional metadata from errors. Present encoded and orientation-corrected dimensions consistently. Display readable capture timestamps without losing precision or inventing timezone information. Use consistent terminology for private review, observed metadata and processing evidence.

- [x] **15D-099** · P2 · Owner-requested improvement — Display filenames when capture dates are unavailable.
  - Implemented · verified · The desktop showed the filename with Date unknown on checked photographs.
- [ ] **15D-100** · P2 · Observed usability issue — Distinguish Date not yet checked from Date unknown.
  - Implemented · verification pending · Pending metadata has a separate label and extraction guidance. Compare both states in a dedicated inspector trial.
- [ ] **15D-101** · P2 · Owner-requested improvement — Provide guidance when metadata has not been extracted.
  - Implemented · verification pending · Pending metadata has a separate label and extraction guidance. Compare both states in a dedicated inspector trial.
- [x] **15D-102** · P1 · Owner-requested improvement — Preserve photographs-per-page preferences across gallery views.
  - Implemented · verified · The gallery reopened at 60 photographs per page after a desktop restart.
- [ ] **15D-103** · P1 · Owner-requested improvement — Preserve photographs-per-page preferences across person collections.
  - Implemented · verification pending · Person galleries use the same setting and pager. Verify multiple pages in a populated person collection.
- [ ] **15D-104** · P2 · Observed usability issue — Standardise pagination controls and placement.
  - Implemented · verification pending · Person galleries use the same setting and pager. Verify multiple pages in a populated person collection.
- [x] **15D-105** · P2 · Observed usability issue — Clearly display current page ranges and total counts.
  - Implemented · verified · The desktop showed ranges and totals for filtered and unfiltered pages.
- [ ] **15D-106** · P2 · Observed usability issue — Improve collection headings.
  - Implemented · verification pending · Collection headings and totals are available. Check long names at smaller sizes.
- [x] **15D-107** · P3 · Observed usability issue — Make active filter descriptions prominent.
  - Implemented · verified · Active search mode and query appear with the gallery results.
- [ ] **15D-108** · P3 · Observed usability issue — Avoid awkward partial card clipping where practical.
  - Implemented · verification pending · Cards resize to fit the available width. Verify clipped rows and controls during a slow search.
- [ ] **15D-109** · P1 · Owner-requested improvement — Display loading and cancellation controls only when relevant.
  - Implemented · verification pending · Cards resize to fit the available width. Verify clipped rows and controls during a slow search.

### Photograph inspector and metadata

**Acceptance** — Inspect known and unknown timestamps, rotation, conflicting fields, confirmed people and suggestions. Follow each evidence link and review action.

- [x] **15D-110** · P1 · Owner-requested improvement — Display confirmed people directly in the main photograph inspector.
  - Implemented · verified · The main inspector displayed Confirmed people and Rowan.
- [ ] **15D-111** · P1 · Observed usability issue — Distinguish confirmed people from unreviewed face suggestions.
  - Implemented · verification pending · The inspector labels unreviewed faces separately and offers Review people. Test mixed identities and the action.
- [ ] **15D-112** · P2 · Owner-requested improvement — Provide direct access to identity review from the inspector.
  - Implemented · verification pending · The inspector labels unreviewed faces separately and offers Review people. Test mixed identities and the action.
- [x] **15D-113** · P2 · Observed usability issue — Reduce unnecessary duplication between main and secondary metadata inspectors.
  - Implemented · verified · The gallery showed the photograph and private review once. The evidence view opened on observed metadata with the duplicate photograph tab hidden. Standalone searches retain their photograph tab.
- [x] **15D-114** · P2 · Observed usability issue — Make photograph folder information easier to discover.
  - Implemented · verified · Inspection displayed the source and relative filename or folder path.
- [x] **15D-115** · P2 · Observed usability issue — Make photograph path information easier to discover.
  - Implemented · verified · Inspection displayed the source and relative filename or folder path.
- [ ] **15D-116** · P2 · Observed usability issue — Explain conflicting metadata in understandable language.
  - Implemented · verification pending · The conflict action selects observed metadata and expands matching assertions. Verify mixed conflict types and evidence links.
- [ ] **15D-117** · P2 · Owner-requested improvement — Provide direct access to specific conflicting metadata observations.
  - Implemented · verification pending · The conflict action selects observed metadata and expands matching assertions. Verify mixed conflict types and evidence links.
- [ ] **15D-118** · P2 · Observed usability issue — Distinguish missing optional metadata from actual errors.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [ ] **15D-119** · P2 · Owner-requested improvement — Present encoded image dimensions consistently.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [ ] **15D-120** · P2 · Owner-requested improvement — Present orientation-corrected dimensions consistently.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [ ] **15D-121** · P2 · Owner-requested improvement — Format capture timestamps in readable language.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [ ] **15D-122** · P1 · Owner-requested improvement — Preserve capture timestamp precision and uncertainty.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [ ] **15D-123** · P1 · Owner-requested improvement — Do not invent missing capture timezones.
  - Implemented · verification pending · Metadata tests covered missing and conflicting observations. Verify oriented dimensions, capture precision, offsets and failure states in the desktop.
- [x] **15D-124** · P2 · Owner-requested improvement — Use consistent terminology for private review, observed metadata and processing evidence.
  - Implemented · verified · The desktop showed Private review, Observed metadata and Advanced processing evidence. Face decisions and unreviewed suggestions retained separate labels.

### Visual consistency and quality of life

**Acceptance** — Exercise changed views in both themes, at narrow sizes and by keyboard. Check contrast, labels, focus, action hierarchy and existing Phase 14 journeys.

**Owner brief conditions** — Standardise light and dark theme styling across ordinary and specialist views. Improve text contrast and disabled-control readability. Standardise primary and secondary action styling. Improve spacing, alignment and unnecessary empty space. Reduce excessive text density throughout modified workflows. Keep important actions visible at constrained window sizes. Provide meaningful accessible names. Preserve keyboard navigation and visible focus. Use colour together with text and icons rather than colour alone. Standardise confirmation and completion feedback. Retain technical details through advanced disclosure. Preserve all Phase 14 usability corrections and safeguards.

- [ ] **15D-125** · P3 · Observed usability issue — Standardise light-theme styling across modified screens.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-126** · P3 · Observed usability issue — Standardise dark-theme styling across modified screens.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-127** · P2 · Observed usability issue — Correct inconsistent backgrounds between main and secondary windows.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-128** · P2 · Observed usability issue — Improve text contrast.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-129** · P2 · Observed usability issue — Improve disabled-control readability.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-130** · P3 · Observed usability issue — Standardise primary action styling.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-131** · P3 · Observed usability issue — Standardise secondary action styling.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-132** · P3 · Observed usability issue — Improve spacing between headings, controls and content.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-133** · P3 · Observed usability issue — Improve control alignment.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-134** · P3 · Observed usability issue — Reduce unnecessary empty space.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [ ] **15D-135** · P3 · Observed usability issue — Reduce excessive text density.
  - Implemented · verification pending · Both themes ran. Shared backgrounds, focus, disabled controls and spacing need visual review across specialist screens.
- [x] **15D-136** · P2 · Owner-requested improvement — Keep important actions visible at smaller window sizes.
  - Implemented · verified · At the minimum window size, the gallery, search, page navigation and quit controls remained visible.
- [x] **15D-137** · P2 · Owner-requested improvement — Provide meaningful accessible control names.
  - Implemented · verified · Automation located search, pagination, preview, identity and exit actions by accessible names.
- [ ] **15D-138** · P2 · Observed usability issue — Improve keyboard navigation.
  - Implemented · verification pending · Cancel received focus and the desktop handled Alt+F4. Full keyboard traversal, focus appearance and status contrast need checking.
- [ ] **15D-139** · P2 · Owner-requested improvement — Maintain visible keyboard focus indicators.
  - Implemented · verification pending · Cancel received focus and the desktop handled Alt+F4. Full keyboard traversal, focus appearance and status contrast need checking.
- [ ] **15D-140** · P3 · Owner-requested improvement — Use colour together with text and icons.
  - Implemented · verification pending · Cancel received focus and the desktop handled Alt+F4. Full keyboard traversal, focus appearance and status contrast need checking.
- [ ] **15D-141** · P1 · Observed usability issue — Standardise confirmation feedback.
  - Implemented · verification pending · Private decisions and membership changes use explicit confirmation and saved feedback. The desktop checked identity and album saves. Verify the remaining confirmation paths, including location decisions and publication.
- [ ] **15D-142** · P2 · Observed usability issue — Standardise completion feedback.
  - Implemented · verification pending · Specialist saves and successful jobs use a shared completion message with polite announcement. The desktop showed Album saved and Person updated. Check assistive announcements and completion after recovery and publication.
- [x] **15D-143** · P2 · Owner-requested improvement — Retain advanced engineering details without overwhelming ordinary users.
  - Implemented · verified · The desktop expanded processing and face detection evidence to show provider, revision and profile data. Specialist map, OCR, search and location diagnostics remain available through advanced sections.
- [ ] **15D-144** · P1 · Owner-requested improvement — Preserve existing Phase 14 usability corrections.
  - Implemented · verification pending · Focused regressions passed. Full Phase 14 journey coverage remains open.

## 15D evidence

The Release build passed with zero warnings and errors. Three architecture tests passed. The focused inventory run passed 41 tests and skipped six. A search and workflow retest passed 27 with two skipped. The tests covered identity and aliases, field evidence, OCR, synthetic vectors, collection counts, metadata, scope, progress, retry and restart. The optional provider checks included skips for CLIP and ExifTool. The run used schema 30 and existing dependencies.

Windows desktop automation exercised two isolated workspaces with 135 and 3,204 synthetic photographs. Both themes ran. The minimum-size gallery retained its main actions. The close button path used the main window close request. Alt+F4 used a targeted Windows system key message. The sidebar command, Cancel focus, unsaved choices, active-job warning and one prompt per attempt were checked. Cancelling did not interrupt processing. Confirmed exit during binary processing was followed by reopening and completion. These checks establish automated behaviour only.

All 3,339 original files and both XMP companions matched their pre-run hashes, modification times and attributes. Scoped development cleanup retained the desktop and RC2–RC5 manifests. The retained repository measured approximately 15.16 GiB. The remaining checks include live providers, slow-search races, motion settings, inspector evidence and specialist navigation. No RC6 qualification or packaging ran.


### 15D completion pass

The completion pass began at `5388c40` and implemented the eight partial entries. The Release build passed with no errors or warnings. Three architecture tests and 13 focused tests passed. The optional ExifTool integration was skipped. The two isolated workspaces contained 40 and 135 synthetic photographs. All 175 originals and both XMP companions matched their initial hashes, timestamps and attributes.

Windows desktop automation used both themes, including a constrained dark window. It exercised Back, Escape, the in-place inspector, contextual processing, review, specialist saves and quit confirmation. Targeted mouse messages activated the two People card headings. This closes 15C-011 and 15C-012. The earlier 62 pending Phase 15D checks remain open alongside 15D-141 and 15D-142. The desktop and RC2–RC5 manifests were retained. No RC6 work ran.

## 15E · Regression testing and RC6 qualification

### Backlog and functional verification

**Acceptance** — Record the tested build, scenario, expected and actual behaviour, result and evidence for each applicable entry. Reconcile omissions with documented owner decisions.

**Owner brief conditions** — Reconcile every master backlog entry against implemented behaviour and evidence. Verify every agreed correction, including minor refinements. Obtain explicit owner approval for any proposed deferral. Execute the existing integrated qualification suite and relevant new regression tests. Verify high-resolution analytical processing and bounded memory behaviour. Verify targeted retry and analytical result freshness. Verify local AI startup, readiness, failure handling and recovery. Verify candidate review filters, identity assignment and custom cover persistence. Verify search scopes and accurate match explanations. Verify navigation, exit confirmation, preferences and job recovery. Verify both themes, constrained layouts and keyboard accessibility. Verify catalogue migration, rollback and preservation of human decisions. Verify original photograph and XMP integrity. Verify publication, recovery and byte-for-byte restoration safeguards. Update the offline user guide and contextual help. Update programme, backlog and relevant architecture documentation. Build and package Engineering RC6. Verify package and installed manifests. Exercise installed owner journeys. Prepare fresh manual acceptance instructions. Preserve RC5 and earlier protected releases. Clearly report outstanding physical, accessibility, signing, distribution and other qualification gates.

- [ ] **15E-001** · P2 · Verification requirement — Reconcile all previous backlog entries against the authoritative master backlog.
- [ ] **15E-002** · P2 · Verification requirement — Account for every recovered owner acceptance observation.
- [ ] **15E-003** · P2 · Verification requirement — Distinguish observed defects from proposed enhancements and technical investigations.
- [ ] **15E-004** · P2 · Verification requirement — Verify every agreed correction and minor refinement.
- [ ] **15E-005** · P1 · Verification requirement — Obtain owner approval for any proposed deferral.
- [ ] **15E-006** · P2 · Verification requirement — Create representative synthetic high-resolution photograph fixtures.
- [ ] **15E-007** · P2 · Verification requirement — Verify bounded analytical memory consumption.
- [ ] **15E-008** · P2 · Verification requirement — Measure representative processing performance.
- [ ] **15E-009** · P3 · Verification requirement — Verify orientation and colour handling.
- [ ] **15E-010** · P2 · Verification requirement — Verify safe JPEG compatibility and refusal behaviour.
- [ ] **15E-011** · P1 · Verification requirement — Verify targeted retry without duplicate results.
- [ ] **15E-012** · P1 · Verification requirement — Verify analytical result freshness and invalidation.
- [ ] **15E-013** · P2 · Verification requirement — Verify geographic processing with known coordinates.
- [ ] **15E-014** · P1 · Verification requirement — Verify accurate photograph and face-processing counters.
- [ ] **15E-015** · P2 · Verification requirement — Verify local AI runtime detection and startup.
- [ ] **15E-016** · P1 · Verification requirement — Verify local AI failure handling and recovery.
- [ ] **15E-017** · P2 · Verification requirement — Verify automatic trusted component configuration and activation.
- [ ] **15E-018** · P2 · Verification requirement — Verify onboarding resume and skip behaviour.
- [ ] **15E-019** · P2 · Verification requirement — Verify candidate-group review filtering.
- [ ] **15E-020** · P2 · Verification requirement — Verify assigning multiple candidate groups to an existing person.
- [ ] **15E-021** · P1 · Verification requirement — Verify identity-review correction and rejection behaviour.
- [ ] **15E-022** · P1 · Verification requirement — Verify additional-person-match suggestions require confirmation.
- [ ] **15E-023** · P2 · Verification requirement — Verify custom cover selection, persistence and fallback.
- [ ] **15E-024** · P1 · Verification requirement — Verify confirmed-person searches exclude path-only matches.
- [ ] **15E-025** · P2 · Verification requirement — Verify broad text searches retain legitimate path matches.
- [ ] **15E-026** · P2 · Verification requirement — Verify search explanations reflect actual matching evidence.
- [ ] **15E-027** · P1 · Verification requirement — Verify search cancellation and stale-result protection.
- [ ] **15E-028** · P2 · Verification requirement — Verify navigation, pagination and preference persistence.
- [ ] **15E-029** · P1 · Verification requirement — Verify processing scope and reduced-plan approval.
- [ ] **15E-030** · P2 · Verification requirement — Verify progress, warning and completion feedback.
- [ ] **15E-031** · P1 · Verification requirement — Verify application exit confirmation.
- [ ] **15E-032** · P1 · Verification requirement — Verify job recovery following application exit.
- [ ] **15E-033** · P2 · Verification requirement — Verify light and dark themes.
- [ ] **15E-034** · P2 · Verification requirement — Verify constrained window layouts.
- [ ] **15E-035** · P2 · Verification requirement — Verify keyboard navigation and accessible control names.
- [ ] **15E-036** · P1 · Verification requirement — Execute the existing integrated engineering qualification suite.
- [ ] **15E-037** · P2 · Verification requirement — Execute relevant new regression tests.

### Data integrity and compatibility

**Acceptance** — Compare before and after catalogue records, original and XMP hashes, approval gates, backups and recovery history on approved fixtures. Exercise migration and rollback.

- [ ] **15E-038** · P2 · Verification requirement — Verify existing catalogue compatibility.
- [ ] **15E-039** · P1 · Verification requirement — Verify any necessary catalogue migrations.
- [ ] **15E-040** · P1 · Verification requirement — Verify preservation of confirmed human decisions.
- [ ] **15E-041** · P1 · Verification requirement — Verify original photograph hashes remain unchanged during private processing.
- [ ] **15E-042** · P1 · Verification requirement — Verify XMP sidecar hashes remain unchanged during private processing.
- [ ] **15E-043** · P1 · Verification requirement — Verify existing publication approval safeguards.
- [ ] **15E-044** · P1 · Verification requirement — Verify existing relocation approval safeguards.
- [ ] **15E-045** · P1 · Verification requirement — Verify existing recovery and restoration safeguards.
- [ ] **15E-046** · P2 · Verification requirement — Verify byte-for-byte restoration within qualified profiles.
- [ ] **15E-047** · P1 · Verification requirement — Preserve existing recovery history.
- [ ] **15E-048** · P1 · Verification requirement — Verify appropriate rollback arrangements.
- [ ] **15E-049** · P2 · Verification requirement — Keep the current owner acceptance workspace intact.

### Documentation, packaging and release

**Acceptance** — Verify the packaged and installed manifests and owner journeys, compare the footprint to the limits and record the remaining gates and manual trial instructions.

- [ ] **15E-050** · P2 · Verification requirement — Update the offline user guide.
- [ ] **15E-051** · P2 · Verification requirement — Update contextual help.
- [ ] **15E-052** · P2 · Verification requirement — Update programme documentation.
- [ ] **15E-053** · P2 · Verification requirement — Update the requirements and acceptance backlog.
- [ ] **15E-054** · P2 · Verification requirement — Update relevant architectural documentation.
- [ ] **15E-055** · P2 · Verification requirement — Build Engineering RC6.
- [ ] **15E-056** · P2 · Verification requirement — Package Engineering RC6.
- [ ] **15E-057** · P1 · Verification requirement — Verify the RC6 package manifest.
- [ ] **15E-058** · P2 · Verification requirement — Verify the installed RC6 application.
- [ ] **15E-059** · P2 · Verification requirement — Exercise installed owner journeys.
- [ ] **15E-060** · P1 · Verification requirement — Preserve RC5 for rollback.
- [ ] **15E-061** · P1 · Verification requirement — Preserve earlier protected releases and qualification evidence.
- [ ] **15E-062** · P1 · Verification requirement — Use scoped cleanup for eligible regenerated artifacts.
- [ ] **15E-063** · P2 · Verification requirement — Prefer a retained repository footprint of 16 GiB.
- [ ] **15E-064** · P1 · Verification requirement — Report when the footprint exceeds the 18 GiB warning threshold.
- [ ] **15E-065** · P2 · Verification requirement — Verify compliance with the 20 GiB maximum retained footprint.
- [ ] **15E-066** · P1 · Verification requirement — Report remaining physical-device qualification gates.
- [ ] **15E-067** · P2 · Verification requirement — Report remaining independent usability and accessibility gates.
- [ ] **15E-068** · P2 · Verification requirement — Report remaining signing and distribution gates.
- [ ] **15E-069** · P2 · Verification requirement — Prepare fresh manual owner acceptance instructions.
- [ ] **15E-070** · P1 · Verification requirement — Do not claim production readiness from automated engineering verification.

## 15A evidence

### A1 · Decoder and source compatibility

The RC5 full-pixel decoder used a 16-million-pixel default ceiling across visual fingerprints, descriptions, visual search, detection and comparison. OCR and browsing already used scaled JPEG decoding. The synthetic camera input reached the legacy resource limit and succeeded on retry through `SkiaImageDecoder.ForAnalysis`. This explains a possible common cause. Individual owner failures and the overlap between operations remain unknown.

For baseline JPEG the extension uses native scaling towards a 4,096-pixel edge when the full raster exceeds the policy. The source ceiling is 50 million pixels, with encoded-byte and dimension checks and a separate decoded-pixel bound. OCR retains its 2,048-pixel target. The original full-pixel protocol remains available for compatible images. The new `JPEG-scaled-v1` representation has a separate hash domain. Schema 29 exposes its perceptual result to similarity search and excludes it from exact-pixel groups and exact location evidence. The comparison and description inputs retain their own profile and input checks.

The [camera tests](../tests/PhotoArchive.InventoryTests/CameraAnalysisTests.cs) checked rotation, aspect ratio, cancellation, resource ceilings, truncation, retry, cache reuse, original and XMP SHA-256 and exclusion from exact groups. An isolated run decoded the camera fixture in 104 ms and completed preparation in 1,449 ms. The 4,080 × 3,060 RGBA raster used 49,939,200 bytes. Managed allocation during decode was 50,402,280 bytes. Process working set went from 84,557,824 to 177,324,032 bytes, with a 432,214,016-byte peak including synthetic fixture creation. These are single-run measurements. The native call checks cancellation before and after decoding.

Analysis accepts validated RGB JPEG ICC profiles converted to sRGB and a bounded legacy motion-photo envelope with a declared offset and checked MP4 box lengths. The video is ignored. The fixture checks the envelope only. Unknown trailers, ambiguous additional images, malformed profiles and unsupported rendering declarations remain restricted. The existing [visual profile](phase-3b-visual-identity.md) describes full-pixel evidence. Original publication and recovery qualification remain separate.

### A2 · Provider inputs and output quality

The synthetic drawing contained an orange circle on light blue above black ARCHIVE text. Local English Tesseract recognised ARCHIVE and the pinned CLIP provider produced a finite 512-component vector. The [approved public face sample](../tests/PhotoArchive.InventoryTests/FaceQualificationTests.cs) produced seven detections at confidence ≥ 0.8 before and after enlargement. SFace returned a validated 128-component embedding. The experiment checks one sample and does not establish general recall.

The approved loopback Qwen3-VL 4B model returned a contract-valid description of the synthetic camera image in about 18 seconds. It identified the circle, colours, text and zero people, but inferred an indoor scene without evidence. The owner’s 655 successful descriptions remain reported observations. No new model or runtime was acquired.

### A3 · Outcomes and retry

[ProcessingWorkflowTests](../tests/PhotoArchive.InventoryTests/ProcessingWorkflowTests.cs) and CameraAnalysisTests exercised revision-linked affected results, retry after reopening and preservation of compatible successes. Jobs displays per-operation outcomes and affected photographs with reasons. Completed analytical stages with linked failures restrict retries to the original operation and matching revisions. Interrupted stages and prerequisites may recheck the reviewed folder. Reused descriptions, OCR and semantic results retain the existing current record when compatible. Profile changes and stale detection dependencies retain their existing freshness checks.

Individual explanations depend on retained attempts. Some upstream skips have counters only. Coverage for unprocessed inputs and current library results is incomplete across all operations. Visual reuse can include shared results already counted as successes. Desktop changes were compiled and the underlying queries tested. Interactive acceptance remains open.

### A4 · Geographic evidence

[ReverseGeographyTests](../tests/PhotoArchive.InventoryTests/ReverseGeographyTests.cs), GeographicTests and TemporalLocationTests tested valid WGS84, missing, unsupported and conflicting evidence, pack changes and inference requirements. Five eligible records produced five lookups in the scoped enrichment fixture. Jobs distinguishes missing metadata, absent GPS, conflicts, unsupported or incomplete coordinates and unavailable evidence. The lookup worker reports pack problems separately from lookup exceptions. The new exception mapping was build-checked.

A zero result can follow ineligible GPS, missing prerequisites or insufficient corroboration for inference. No software defect was established for the owner’s zero results. The original coordinates and evidence requirements remain intact.

### A5 · Face comparison and grouping

[FacialEmbeddingTests](../tests/PhotoArchive.InventoryTests/FacialEmbeddingTests.cs) checked three upstream exclusions and a separate mixed case with three completed photographs, four face instances, two usable embeddings and two unsuitable faces. The two mixed photographs each contributed once to the operation totals. Jobs separates recorded face instances and grouped members from photograph outcomes. Unchanged reused results can lack new attempt rows.

PeopleTests exercised complete-link chains, competing groups, same-photograph exclusions, profile incompatibility and incremental membership. These cases explain why conservative grouping may split candidates. The 45 owner groups cannot establish fragmentation without labelled reference identities. No recognition threshold or identity confirmation rule changed.

### Verification and retention

Release build passed with zero warnings and errors on SDK 10.0.400. All three architecture tests passed. The initial targeted run recorded 121 passes, seven failures and six configuration-gated skips. Legacy upgrade fixtures exposed a cross-table view dependency and outdated backup expectations. The query now runs at use time. Focused migration and workflow retests passed 13 cases with one installed skip. The subsequent provider and workflow run passed 31 cases with one gated skip. The final focused run passed 34 cases. These runs overlap. The standalone camera and live description checks also passed. Full RC6 qualification, installed journeys, manual acceptance and physical-device checks remain for their authorised stages.

Scoped development cleanup removed 1,986,691,115 bytes, retaining the runnable desktop. Repository size fell from 16.99 GiB immediately before cleanup to 15.14 GiB afterwards. The RC2–RC5 packages and installations matched their respective manifests across 169, 171, 208 and 188 files each. The protection list includes an intentionally unavailable synthetic source. Cleanup evidence is under `.artifacts/maintenance/evidence/20261231-115147-270`.
