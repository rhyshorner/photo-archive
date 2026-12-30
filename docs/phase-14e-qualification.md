# Phase 14E · Engineering RC5 qualification

30 December 2026 · **Qualified private Engineering RC5 within the tested Windows x64 profiles.** All 83 executable scenarios, three architecture tests and 31 integrated usability retests passed. Two physical checks remain blocked. Independent acceptance and the limits on original operations remain open. Two optional description tests were configuration-gated. This unsigned candidate has no production, signing or distribution approval.

## Build and evidence

Clean main, origin/main and GitHub main agreed at `649de0f2e7da862e59e3acd043dda5fa30a1d52e` before work. Its history includes 14A `802d361`, 14B `258fad1`, 14C `702567d` and 14D `649de0f`. The review covered setup draft and component settings, guide content, occurrence selection, AI review versions, collection decisions, operation revalidation and draft dismissal. No new migration, dependency lock change or broader original eligibility was needed. Schema 28 remains current.

The qualifying source is **`0fceef7a9986b8ae6f28d1feee0ef58e3eeff802`**, committed and fast-forwarded before packaging. Phase 14E changed release and verification tooling, the migration test and owner guidance. Application code stayed at the 14D baseline. The reporting commit follows the build. The candidate contains the guide and launch instructions from its source commit.

- Windows x64 build 26300, .NET SDK 10.0.400, .NET and Windows Desktop 10.0.11. Locked Release solution rebuild using the existing local package cache succeeded with zero warnings and zero errors. All three architecture cases passed.
- From a clean checkout of the qualifying commit, build the solution in Release with the pinned SDK and locked packages. Run `tools/Package-Windows.ps1 -Version engineering-rc-5 -UseReleaseBuild` in a fresh release location, then the package installer with a new destination parent and again with `-VerifyOnly`. Keep the released version folders intact. The manifest records a clean source tree. The installed Desktop, Application and Infrastructure DLL product versions all embed the full qualifying commit. The comparison covered built application assemblies, executable, guide files and both complete file sets. This is source and payload verification, without a second independent rebuild.
- Package `.artifacts/release/PhotoArchive-win-x64-engineering-rc-5/`. Installed executable `.artifacts/irc5/PhotoArchive-engineering-rc-5/app/PhotoArchive.Desktop.exe`. Framework-dependent .NET 10 x64. Manifest SHA-256 **`185986BA471138837AD4842FFE76568D5FBC5D371526714E924DA1843FEBDD94`**. All 188 payload files (194,657,055 bytes) passed installer verification and independent size, file count and SHA-256 checks. The manifest itself was compared separately. All five Authenticode entries were unsigned.
- Package contents include the local guide index, 18 chapters, project licence, available third-party notices, dependency inventory and unmatched-file list. No external model weights, geographic packs or personal catalogues were packaged. Licence completeness, model usage rights, signing and redistribution require separate review.

Local evidence is intentionally excluded from Git. **Q** means `.artifacts/maintenance/rc5/`. The other keys refer to isolated runs below `.artifacts/rc3-acceptance/`. Use the run's `runtime.txt` with the named screenshots. Q contains the consolidated `matrix.csv`, build logs, `architecture.trx`, independent checks, cleanup records and local automation.

| Key | Run | Contents |
| --- | --- | --- |
| I | `e6f844daafbc4727b56d7a69672914f3` | Installed matrix, fixtures, migration, crash, publication and recovery |
| A | `12bbc94e08f84a608fb1f78bd3b38155` | Setup, components, accessibility, help, retry and relocation |
| B | `e1dcd7449fa4482585ee6a60c24767b7` | Providers, AI review, browsing and collections |
| C | `bcfa229b6de64c8884b27de15a967f40` | Feedback, refusal, scope, performance and picker |

## Installed journeys and integrity

| Journey | Result | Evidence |
| --- | --- | --- |
| A · First start | PASS. The Windows picker registered one synthetic photograph. Recommended offered camera metadata. The alternate review route showed zero active jobs and no inventory before explicit start. | I registered.png, A folder.png, alternate.png |
| B · Interrupted setup | PASS. Finish later, application exit and resume retained the theme, seven choices and recursive folder. Rechecking and activating four providers returned two photos in one window. Reopening retained both. | A resumed.png, review.png, completed.png, before.txt, after.txt |
| C · Processing | PASS. Six-stage reduced run included 135 photos. Two mixed results led to the two affected entries. The retry excluded unsupported work. A separate withheld input failed once, then an explicit retry processed one and reused one after reconnection. | C results.png, affected.png, retry.png, A recoverable.png, ready-retry.png, retry-done.png, retry-before.txt, retry-after.txt |
| D · Browsing | PASS. Off-page identity survived inspection and return. Text, visual ranking, comparison and bounded paging worked in the installed desktop. | B offpage.png, variant.png, visual.png, C hundred.png |
| E · Collections | PASS. Confirmations, individual corrections, place evidence, album notes and event membership persisted. A rejected event re-add required explicit review. | I individual-review.png, event-confirmed.png, B refused-event.png, C places.png, Q state.txt |
| F · Private edit and XMP | PASS. Seven private fields survived restart. Implicit replacement was refused. The exact approved sidecar matched the preview and independent XML parsing. Original and backup SHA-256 matched. The ineligible JPEG alternative required new approval. | I preview.txt, hashes.json, original-properties.json, catalogue.trx, C alternative.txt |
| G · Same-volume original | PASS. Explicitly approved one disposable rename. The new path and independent backup matched the source, the old path disappeared and the journal completed. Separate restoration approval after restart restored the source and removed the new name. Time and attributes matched. | A relocation.txt, rename.json, renamed.png, relocation-restored.png, Q state.txt |
| H · Interruption | PASS. A service fault after writing a qualified JPEG produced attention state. Installed RC5 checked the expected output and backup, required renewed approval, reconciled the journal and restored the exact original on separate approval after restart. | I setup.trx, interrupted.png, resumed.png, restored.png, recovery/baseline.json, Q restoration.json |
| I · Offline help and keyboard | PASS for automated checks. The installed reader loaded each chapter locally. Focus, Tab, Shift+Tab, Enter, Space, Escape, status text, scrolling and compact actions were sampled. | A accessibility.json, inspect-focus.png, chapter18.png, C light-compact.png |

I's original and backup SHA-256 were `931162CBE43A475855318642E2ECD7BF3AD5B6FA622C983DBAB9E9EAA59F564E`. The approved XMP was `F7D4B8CE6F25F998872A47991ED867BD8F34D7431D9BF7C6E8CD73DF23BFE274`. The original's modification ticks and Archive attribute were unchanged. B gallery and C feedback each matched SHA-256, modification ticks and attributes for 135 photos and one existing XMP, with directory membership checked. All 804 C scale inputs matched their baseline hashes. Existing companion merge, refusal and exact restoration were exercised at service level. Q state.txt records independent read-only SQLite integrity and foreign-key checks, including the final operation states. The two original operations ended rolled back with completed backup and mutation steps. No owner data was used.

### Migration and rollback

I migration.trx used an isolated backed copy shaped as schema 27 by dropping the schema 28 album description column. Upgrade produced a schema 27 backup and a current schema 28 database. Both matched the seed in both directions across 14 populated tables covering bindings, occurrence identities, people, confirmed places, events, memberships, review history, plans, steps, journal history and jobs. One active draft, one dismissed draft, two private reviews and two paused jobs survived. Album descriptions first exist in 28. B integrated.trx covered description editing and reopen, and B retained its note after membership changes.

I rollback.json records RC3 opening Photo explorer on a separate restored copy. The protected installation and backup were unchanged. The schema 27 snapshot SHA-256 was `82BB29D1DD64832F705C3C7EEE943489B8B9C0433DEC9934CA2E1A0B9AF86A28`. I crash.trx separately terminated a synthetic desktop after two durable OCR results. Simulated lease expiry allowed completion of all 16 results. Physical interruption remains untested.

### Providers, responsiveness and accessibility

B integrated.trx recorded 25 passes and two skips. Approved ExifTool 13.66, local Tesseract 5.5.5 English, CLIP, world and Australian packs and the pinned YuNet and SFace models ran. The approved public face sample produced seven high-confidence detections and a validated 128-dimensional vector. No biometric vector was retained by that check. A real.png records rendering restrictions on two synthetic JPEGs. On two eligible drawings, the activated tools completed seven stages including two CLIP entries, two OCR checks and face processing with zero faces (A providers.png, providers-before.txt and providers-after.txt). This small run establishes integration only. Installed Components reported the local description service unavailable. No approved running Ollama endpoint was available for the two live description cases. No service was started, trust added or model downloaded. The valid description in B review.trx came from a deterministic test provider.

C paused an 800-photo Recommended job during metadata work, reopened, resumed and cancelled it. A fresh run reused 82 results, processed the other 718 and completed all four stages. The gallery remained usable during processing. C runtime.txt measured the 30-tile page at 412 ms, changing to 100 at 1,113 ms, page two at 786 ms, single-result search at 472 ms and clearing filters at 596 ms. Rapid changes settled on the intended single result in 1,041 ms and held it after a one-second wait. The desktop peak working set was 329 MiB in the sampled paging process. No sustained freeze was observed. B also traversed 1,201 service rows with cancellation and boundary checks. These are single-run UI Automation timings including control lookup and waits. The gallery requests thumbnails two at a time for the bounded page. No long-duration memory or comparative performance claim is made.

Actual Windows scaling was 120 DPI (125%). Light and dark compact galleries ran at 1000 × 720. B's 780 × 700 comparison stacked and scrolled to the second image. Its collapsed long filename truncates, with the full identity shown in the details. A tested four available window sizes down to 1000 × 625. Window sizes cannot establish other OS scaling results. UI Automation observed changing status and progress text and visible focus. Speech, announcement delivery and independent keyboard usability remain human checks. Narrator was not running and was left off to avoid changing the owner's session.

## RC4 usability findings retested in RC5

| Finding | Result | Expected behaviour | Installed observation and supporting checks | Evidence | Remaining limits |
| --- | --- | --- | --- | --- | --- |
| RC4-UX-001 | PASS | Explain publishing at first use | Help named the original, sidecar, embedded values and privacy boundary. | A welcome-focus.png, runtime.txt | Speech untested |
| RC4-UX-002 | PASS | Choose appearance before setup | Dark selected at entry and retained in the resumed draft. | A resumed.png | One display |
| RC4-UX-003 | PASS | Identify folder and recursion | Picker supplied the folder name. Edited Beach and its recursive scope appeared together. Outside selection refused. | A folder.png, I registration-approval.png | Synthetic NTFS |
| RC4-UX-004 | PASS | Explain starter features | Recommended selected camera information. Selecting all saved seven choices. | A runtime.txt | Resource-dependent |
| RC4-UX-005 | PASS | Separate discovery, verification and use | Eight checks distinguished four verified tools, pending camera and maps, and unavailable descriptions. | A readiness.png | No new trust |
| RC4-UX-006 | PASS | Show cancellable progress | Named activity reported 1 of 8. Cancellation left settings unchanged and recheck completed. | A activity.png, runtime.txt | Individual checks can take time |
| RC4-UX-007 | PASS | Identify component pickers | English folder picker accepted a verified local copy. Details named the required data. | A runtime.txt, locked.png | Technical paths visible |
| RC4-UX-008 | PASS | Summarise setup before commitment | Review grouped scope, tools, edit links and discovery-only action. | A review.png | Long reviews scroll |
| RC4-UX-009 | PASS | Activate in one window and recover | Four active tools. Locking the trial OCR copy prevented activation. Recheck after release restored four active tools in one window. | A locked.png, activated-again.png | Idle worker |
| RC4-UX-010 | PASS | Separate discovery and processing review | Gallery discovered two. Direct review registered a source with zero active jobs before start. | A completed.png, alternate.png | First source |
| RC4-UX-011 | PASS | Give a useful discovery result | Completion reported two photos, unchanged originals and a processing route. | A completed.png | Successful scan |
| RC4-UX-012 | PASS | Keep paging and search predictable | 30 and 100 tiles, positions 101–200 and rapid query changes were verified. Service traversal returned 1,201 unique occurrences. | C hundred.png, runtime.txt, B integrated.trx | Bounded pages |
| RC4-UX-013 | PASS | Reject only a displayed AI record | Empty editor disabled rejection. Suggestion 3 saved privately, then explicit correction preserved history. Stale and wrong-photo attempts refused. | B editor.png, rejected-ai.png, corrected-ai.png, integrated.trx, Q review.txt | Deterministic provider |
| RC4-UX-014 | PASS | Retain off-page identity | Page two counted one elsewhere. Inspect opened the original cat selection. Back returned to page two. | B offpage.png, runtime.txt | Changed occurrences require reselection |
| RC4-UX-015 | PASS | Resume an interrupted setup | Finish later and restart restored the recursive folder and features. Rechecking completed setup without duplicates. | A resumed.png, runtime.txt | Reverification required |
| RC4-UX-016 | PASS | State source and recursion | Six root photos became 135 when matching discovery. The two-source fixture selected the intended Holiday folder. | C scope.png, reduced.png, runtime.txt | One source per plan |
| RC4-UX-017 | PASS | Explain exclusions and retry | Accepted six available operations. Unsupported-only retry blocked. A restored input succeeded on explicit retry. | C reduced.png, retry.png, A ready-retry.png, retry-done.png | Rechecks folder scope |
| RC4-UX-018 | PASS | Explain photograph outcomes | 133 successes only and two mixed outcomes. Affected view listed the truncated and unsupported inputs. | C results.png, affected.png | Some operations lack photo-linked identities |
| RC4-UX-019 | PASS | Expose names, focus and status | UI Automation read Jobs, duplicate groups, GPS and progress. Escape returned visible focus to Inspect. Tab and Shift+Tab reached Find similar and back. | A inspect-focus.png, activity.png, C light-compact.png, places.png, B duplicates.png | No speech judgement |
| RC4-UX-020 | PASS | Explain unavailable previews | Tiles separated invalid and unsupported inputs. Retry loaded the drawing after restoring its path. | C truncated.png, offline.png, reconnected.png | Logical loss only |
| RC4-UX-021 | PASS | Choose a reference photograph | Library picker selected sample 0284. The comparison identified the same reference. | C picker.png, reference.png | Default similarity radius |
| RC4-UX-022 | PASS | Compare without mutation | Exact cross-source copy had distance 0. Changed PNG had distance 1. Stacked second image reached by scrolling. No archive plans in B gallery. | B exact.png, variant.png, stack.png, Q state.txt | Recorded evidence, no continuous monitoring |
| RC4-UX-023 | PASS | Qualify visual matches | CLIP search showed five indexed, 130 unindexed, weak-match guidance and a 100-result ceiling. | B visual.png | Aggregate coverage |
| RC4-UX-024 | PASS | Separate GPS evidence | One plottable, one unsupported, four missing and 129 awaiting processing. Unsupported location search matched the intended file. | C places.png, setup.trx | Deterministic metadata |
| RC4-UX-025 | PASS | Protect collection decisions | Added two across pages to each collection, reopened and removed one. Re-add respected the prior rejection and album note survived. | B album-add.png, event-removed.png, refused-event.png, Q state.txt | Existing action limits |
| RC4-UX-026 | PASS | Compare physical and proposed fields | Preview showed absent to revised title. Published seven fields matched. Event change disabled execution. Service checked a populated packet too. | I preview.txt, hashes.json, C runtime.txt, B integrated.trx | Eligible profiles |
| RC4-UX-027 | PASS | Offer a safe alternative | JPEG embedding refused. Separate XMP preview retained Morning walk and required independent approval. | C refusal.png, alternative.txt | Alternative left at draft |
| RC4-UX-028 | PASS | Distinguish and dismiss drafts | Dawn and dusk destinations differed for the same source. Dismissal kept the history and performed no move. | C drafts.png, dismissed.png, Q state.txt | Unstarted drafts only |
| RC4-UX-029 | PASS | Show local operation times | Review and Jobs displayed +11:00. Tests included midnight and repeated daylight-saving time. | B rejected-ai.png, integrated.trx, C results.png | Capture precision unchanged |
| RC4-UX-030 | PASS | Read packaged help offline | Installed reader loaded contents and all 18 chapter bodies from disk. | A contents.png, chapter18.png, runtime.txt | Local text, no network isolation test |
| RC4-UX-031 | PASS | Keep actions usable in compact views | 1000 × 720 light and dark galleries exposed Inspect, More actions and Jobs. Narrow comparison scrolled. | B compact.png, narrow.png, stack.png, C light-compact.png | 125% actual scaling |

## Qualification exceptions and retention

- The initial development run `bb149e2bf0004387a3b4d3f16f65e1a5` had 68 passes, two dependent catalogue failures and 15 blocked rows including installation and physical gates. The old selectors expected a different setup heading, an actionable unchecked approval, earlier summary and recovery text, and a list instead of individual folder controls. The corrected checks passed in `34a4f1ab0b6749d2ad9d6977d599bb60` and `daef8ab7d6dd46ee8b1a9c91663034f1`. I reran the programme against the installed payload. No previous RC4 result contributed a pass.
- Sandboxed GitHub access and PowerShell packaging failed initially. Normal Windows execution succeeded. I matrix.csv recorded 82 passes and a missed visual-mode menu item in Albums. The isolated installed retry is in I album-retry.csv and album-model.png. Q matrix.csv retains the original defect reference. The aggregate runner returns nonzero with blocked physical rows. The raw run is distinct from the consolidated result.
- The older optional accessibility helper expected Escape to focus a tile. The Phase 14D implementation focuses Inspect for a selected tile. Q accessible.ps1 checked the actual target and captured the outline. Some exploratory UI Automation lookups required expanding panels, using the backup picker, closing a modal or reconnecting after a transient COM error. C perf-stop.png records that interruption. The same job finished, and the completed counters and independent database checks agree. No unresolved application failure was observed in the tested profiles.
- RC2, RC3 and RC4 installations and packages verified before development and again after cleanup. Q verified.txt records the full manifest hashes and source commits for 169, 171 and 208 files respectively, plus all 188 RC5 files. Q cleanup-preview.txt and cleanup.txt cover only four regenerated test and tool Release outputs (1,986,565,763 bytes). The repository including Git and ignored files measured 14.63 GiB initially, peaked at a measured 16.92 GiB and ended near 15.07 GiB. The initial short-path enumeration missed a long fixture, so totals use long-path-aware robocopy listing. The 800-file fixture retains cancellation evidence including partially completed claims. Recovery material, activated local data, original acceptance runs, protected baselines and notices remain in place.
- **BLOCKED** for real full-volume, cross-volume and physical device testing. No designated pair of capacity-limited disposable fixed NTFS volumes, authorised administrator-controlled test disks or expendable physical disconnect rig was available. Use [owner checks in section 8](release.md#8-outstanding-physical-and-accessibility-checks) on isolated hardware. Compare actual capacity refusal, recovery, binding identity and restored hashes. Injected capacity faults and temporarily withheld paths do not qualify these physical conditions.
- **DEFERRED** for race-safe atomic whole-file original replacement, expansion of original JPEG packets and cross-volume or unequal-binding original relocation. No new mutation authority. Independent beginner, screen-reader and owner acceptance, actual 100%, 150% and 200% scaling, model licensing and release clearance remain outstanding. The packaged dependency inventory flags 24 packages for further notice review.

## Functional results

The table preserves the original 83 executable scenario identifiers and the four additional programme rows. The historical RC3 identifier in the first row refers to the installed RC5 manifest check in this run. All file references below are relative to I unless prefixed with docs. The 50 service scenarios expand to 66 cases. Four further scenarios prepare the desktop fixtures. The architecture, migration, process-termination and additional provider checks are reported separately.

| Scenario | Status | Method | Evidence |
| --- | --- | --- | --- |
| `RC3 installed payload matches manifest` | PASSED | SHA256 | manifest.json |
| `Private_review_replacement_preserves_conflicting_observations_and_files_across_restart` | PASSED | service | service.trx |
| `Publication_names_require_opt_in_but_reviewed_free_text_is_literal` | PASSED | service | service.trx |
| `Confirmed_name_in_general_text_search_matches_dedicated_people_filter` | PASSED | service | service.trx |
| `Name_search_deduplicates_faces_and_excludes_rejected_and_stale_decisions` | PASSED | service | service.trx |
| `Png_gamma_metadata_triggers_rendering_gate_independent_of_size` | PASSED | service | service.trx |
| `Jpeg_icc_marker_triggers_rendering_gate` | PASSED | service | service.trx |
| `Explicit_sidecar_publication_verifies_backup_original_and_round_trip_and_refuses_existing_companion` | PASSED | service | service.trx |
| `Field_selection_and_explicit_conflict_replacements_protect_unselected_metadata` | PASSED | service | service.trx |
| `Existing_companion_merge_preserves_unrelated_fields_languages_backup_and_restart_recovery` | PASSED | service + simulated fault | service.trx |
| `Existing_companion_interrupted_merge_can_restore_exact_original_without_overwriting_collision` | PASSED | service + simulated fault | service.trx |
| `Changed_original_missing_companion_and_failed_backup_preserve_sources_and_block_publication` | PASSED | service | service.trx |
| `Embedded_copy_grows_a_qualified_unpadded_packet_with_exact_jpeg_segments` | PASSED | service | service.trx |
| `Resized_embedded_copy_roundtrips_real_provider_and_preserves_extended_graph` | PASSED | service | service.trx |
| `Embedded_profile_refuses_corrupt_missing_conflicting_and_unpadded_packets` | PASSED | service | service.trx |
| `Embedded_copy_rejects_changed_review_and_existing_companion` | PASSED | service | service.trx |
| `Original_packet_update_recovers_and_restores_same_occurrence` | PASSED | service + simulated fault | service.trx |
| `Original_extended_packet_reindexes_real_metadata_and_retains_pixels_and_identity` | PASSED | service | service.trx |
| `Original_packet_refuses_external_changes_and_recovers_a_simulated_torn_packet_after_write_intent` | PASSED | service + simulated fault | service.trx |
| `Original_operations_reject_alternate_streams_hard_links_stale_review_and_destination_collision` | PASSED | service | service.trx |
| `Original_packet_stage_capacity_failure_keeps_the_verified_backup_and_original` | PASSED | service + simulated fault | service.trx |
| `Relocation_recovers_companions_and_preserves_catalogue_occurrence` | PASSED | service + simulated fault | service.trx |
| `Same_volume_cross_source_relocation_fences_both_archives_and_recovers_companions` | PASSED | service + simulated fault | service.trx |
| `Cross_archive_relocation_refuses_different_current_binding_generations` | PASSED | service | service.trx |
| `Cross_source_relocation_retains_confirmed_people_events_saved_places_and_albums` | PASSED | service | service.trx |
| `Batch_preview_refuses_duplicate_proposed_destinations_before_second_plan` | PASSED | service | service.trx |
| `Organisation_template_preserves_extension_and_rejects_unsafe_names` | PASSED | service | service.trx |
| `Copy_only_coordinates_companions_and_recovers_after_completed_backup_and_destination_collision` | PASSED | service | service.trx |
| `Interrupted_stage_and_rename_before_journal_reconcile_without_replacing_files` | PASSED | service + simulated fault | service.trx |
| `Unified_lexical_filters_and_events_keep_suggestions_distinct_from_human_review` | PASSED | service | service.trx |
| `Human_identity_group_confirmation_correction_merge_archive_search_and_stale_fencing` | PASSED | service | service.trx |
| `Manual_no_gps_bulk_scope_reuse_invalidation_and_restart_preserve_decisions` | PASSED | service | service.trx |
| `Indexed_clusters_pages_dates_places_and_ineligible_gps_are_consistent` | PASSED | service | service.trx |
| `Browsing_and_private_place_saves_preserve_original_and_companion_without_jobs` | PASSED | service | service.trx |
| `Groups_span_names_directories_and_sources_and_keep_historical_members_visible` | PASSED | service | service.trx |
| `Windows_jobs_keep_exact_visual_binary_and_context_independent` | PASSED | service | service.trx |
| `Temporal_evaluation_preserves_partial_dates_conflicts_and_timezone_uncertainty` | PASSED | service | service.trx |
| `Projection_preserves_unknowns_conflicts_and_optional_evidence` | PASSED | service | service.trx |
| `Output_and_fullframe_preparation_are_bounded` | PASSED | service | service.trx |
| `Completion_with_failures_is_explicit` | PASSED | service | service.trx |
| `Metadata_feedback_distinguishes_missing_information_from_failed_processing` | PASSED | service | service.trx |
| `Real_sidecar_discovery_handles_collisions_full_name_and_independent_edits` | PASSED | service | service.trx |
| `Offline_reconnect_drive_change_and_replacement_require_correct_identity` | PASSED | service + simulated fault | service.trx |
| `Overlapping_roots_workspace_and_unsafe_entries_are_rejected` | PASSED | service | service.trx |
| `Conflicting_dimensions_and_capture_precision_preserve_evidence_but_resolve_projection` | PASSED | service | service.trx |
| `Only_agreed_calendar_precision_is_projected` | PASSED | service | service.trx |
| `Camera_jpeg_scales_before_allocation_and_keeps_orientation_for_browsing_and_ocr` | PASSED | service | service.trx |
| `Large_camera_jpeg_ocr_recognises_scaled_text` | PASSED | service + installed OCR host | service.trx |
| `Workflow_preserves_earlier_warnings_and_stops_eta_outside_running` | PASSED | service | service.trx |
| `Host_timeout_cancellation_exit_output_limit_and_start_failure_are_contained` | PASSED | service | service.trx |
| `Ocr_source_decoding_rejects_excessive_edge_before_downsampling` | PASSED | service | service.trx |
| `Prepare_desktop_fixture` | PASSED | service | setup.trx |
| `Prepare_diagnostic_desktop_fixture` | PASSED | service | setup.trx |
| `Prepare_interrupted_desktop_fixture` | PASSED | service + simulated fault | setup.trx |
| `Prepare_mixed_job_feedback` | PASSED | service | setup.trx |
| `Clear registration error after valid edit` | PASSED | UI | registration-corrected.png |
| `Register and discover source` | PASSED | UI + SHA256 | registered.png |
| `Registration approval and folder change` | PASSED | UI | registration-approval.png |
| `Private review and explicit replacement` | PASSED | UI + SHA256 | private.png, fixture/baseline.json |
| `Review and backup preference persist` | PASSED | UI | preview.png |
| `XMP preview and approval gate` | PASSED | UI + files | preview.png, preview.txt |
| `Create approved XMP companion` | PASSED | UI | publication.png |
| `Published packet matches preview and all seven fields` | PASSED | independent XML + SHA256 | hashes.json, preview.txt |
| `Resume interrupted original update` | PASSED | UI + simulated fault | interrupted.png, resumed.png |
| `Restore original after restart` | PASSED | UI + simulated fault | restored.png, recovery/baseline.json |
| `Tagged image previews` | PASSED | UI | gallery.png, inspector.png |
| `Confirmed person filter and clear filters` | PASSED | UI | people-filter.png |
| `Search confirmed name in general text` | PASSED | UI | name-search.png, people-filter.png |
| `Visual search from Named people` | PASSED | UI | direct.png, named-model.png |
| `Clear preview when switching to empty event` | PASSED | UI | event-first.png, event-second.png |
| `Rapid event switching` | PASSED | UI | event-third.png |
| `Visual search from Events` | PASSED | UI | direct.png, event-model.png |
| `Visual search from Albums` | PASSED | Installed UI, isolated retry | album-retry.csv, direct.png, album-model.png |
| `Recurring confirmation counters` | PASSED | UI | confirmed.png, rejected.png |
| `Keep current member after confirmation` | PASSED | UI | recurring-after.png |
| `Earlier failure visible after later scan` | PASSED | UI | feedback.png |
| `Settings persist after restart` | PASSED | UI | settings.png, settings-reopened.png |
| `Verify_installed_catalogue_after_publication` | PASSED | installed application + read-only SQLite | catalogue.trx |
| `Verify_installed_registration_and_discovery` | PASSED | installed application + read-only SQLite | catalogue.trx |
| `Diagnostic source integrity` | PASSED | SHA256 | diagnostics/baseline.json |
| `Capacity-limited volume and cross-volume refusal` | BLOCKED | physical storage | docs/release.md section 8 |
| `Device interruption and reconnect` | BLOCKED | physical storage | docs/release.md section 8 |
| `Usability, accessibility and final product acceptance` | DEFERRED | human | docs/release.md section 8 |
| `Atomic replacement, expanded original packet, cross-volume and unequal-binding moves` | DEFERRED | programme | docs/programme.md |
| `Event review stays with selected membership` | PASSED | UI | event-rejected.png, event-confirmed.png |
| `Refresh and individual human confirmation` | PASSED | UI | individual-review.png |
| `Completed workflow counters and ETA` | PASSED | UI | workflow-complete.png |
