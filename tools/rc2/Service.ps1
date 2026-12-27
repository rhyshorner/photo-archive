$checks = @(
    'Private_review_replacement_preserves_conflicting_observations_and_files_across_restart'
    'Publication_names_require_opt_in_but_reviewed_free_text_is_literal'
    'Confirmed_name_in_general_text_search_matches_dedicated_people_filter'
    'Name_search_deduplicates_faces_and_excludes_rejected_and_stale_decisions'
    'Png_gamma_metadata_triggers_rendering_gate_independent_of_size'
    'Jpeg_icc_marker_triggers_rendering_gate'
    'Explicit_sidecar_publication_verifies_backup_original_and_round_trip_and_refuses_existing_companion'
    'Field_selection_and_explicit_conflict_replacements_protect_unselected_metadata'
    'Existing_companion_merge_preserves_unrelated_fields_languages_backup_and_restart_recovery'
    'Existing_companion_interrupted_merge_can_restore_exact_original_without_overwriting_collision'
    'Changed_original_missing_companion_and_failed_backup_preserve_sources_and_block_publication'
    'Embedded_copy_grows_a_qualified_unpadded_packet_with_exact_jpeg_segments'
    'Resized_embedded_copy_roundtrips_real_provider_and_preserves_extended_graph'
    'Embedded_profile_refuses_corrupt_missing_conflicting_and_unpadded_packets'
    'Embedded_copy_rejects_changed_review_and_existing_companion'
    'Original_packet_update_recovers_and_restores_same_occurrence'
    'Original_extended_packet_reindexes_real_metadata_and_retains_pixels_and_identity'
    'Original_packet_refuses_external_changes_and_recovers_a_simulated_torn_packet_after_write_intent'
    'Original_operations_reject_alternate_streams_hard_links_stale_review_and_destination_collision'
    'Original_packet_stage_capacity_failure_keeps_the_verified_backup_and_original'
    'Relocation_recovers_companions_and_preserves_catalogue_occurrence'
    'Same_volume_cross_source_relocation_fences_both_archives_and_recovers_companions'
    'Cross_archive_relocation_refuses_different_current_binding_generations'
    'Cross_source_relocation_retains_confirmed_people_events_saved_places_and_albums'
    'Batch_preview_refuses_duplicate_proposed_destinations_before_second_plan'
    'Organisation_template_preserves_extension_and_rejects_unsafe_names'
    'Copy_only_coordinates_companions_and_recovers_after_completed_backup_and_destination_collision'
    'Interrupted_stage_and_rename_before_journal_reconcile_without_replacing_files'
    'Unified_lexical_filters_and_events_keep_suggestions_distinct_from_human_review'
    'Human_identity_group_confirmation_correction_merge_archive_search_and_stale_fencing'
    'Manual_no_gps_bulk_scope_reuse_invalidation_and_restart_preserve_decisions'
    'Indexed_clusters_pages_dates_places_and_ineligible_gps_are_consistent'
    'Browsing_and_private_place_saves_preserve_original_and_companion_without_jobs'
    'Groups_span_names_directories_and_sources_and_keep_historical_members_visible'
    'Windows_jobs_keep_exact_visual_binary_and_context_independent'
    'Temporal_evaluation_preserves_partial_dates_conflicts_and_timezone_uncertainty'
    'Projection_preserves_unknowns_conflicts_and_optional_evidence'
    'Output_and_fullframe_preparation_are_bounded'
    'Completion_with_failures_is_explicit'
    'Metadata_feedback_distinguishes_missing_information_from_failed_processing'
    'Real_sidecar_discovery_handles_collisions_full_name_and_independent_edits'
    'Offline_reconnect_drive_change_and_replacement_require_correct_identity'
    'Overlapping_roots_workspace_and_unsafe_entries_are_rejected'
    'Conflicting_dimensions_and_capture_precision_preserve_evidence_but_resolve_projection'
    'Only_agreed_calendar_precision_is_projected'
    'Camera_jpeg_scales_before_allocation_and_keeps_orientation_for_browsing_and_ocr'
    'Large_camera_jpeg_ocr_recognises_scaled_text'
    'Workflow_preserves_earlier_warnings_and_stops_eta_outside_running'
    'Host_timeout_cancellation_exit_output_limit_and_start_failure_are_contained'
    'Ocr_source_decoding_rejects_excessive_edge_before_downsampling'
)
$simulated = @(
    'Existing_companion_merge_preserves_unrelated_fields_languages_backup_and_restart_recovery'
    'Existing_companion_interrupted_merge_can_restore_exact_original_without_overwriting_collision'
    'Original_packet_update_recovers_and_restores_same_occurrence'
    'Original_packet_refuses_external_changes_and_recovers_a_simulated_torn_packet_after_write_intent'
    'Original_packet_stage_capacity_failure_keeps_the_verified_backup_and_original'
    'Relocation_recovers_companions_and_preserves_catalogue_occurrence'
    'Same_volume_cross_source_relocation_fences_both_archives_and_recovers_companions'
    'Interrupted_stage_and_rename_before_journal_reconcile_without_replacing_files'
    'Offline_reconnect_drive_change_and_replacement_require_correct_identity'
)
function Run-Tests([string[]]$names, [string]$report) {
    $filter = ($names | ForEach-Object { "FullyQualifiedName~.$_" }) -join '|'
    dotnet test $project --no-build -c Release --filter $filter --results-directory $evidence --logger "trx;LogFileName=$report.trx" -v:q
    [xml]$data = Get-Content -Raw (Join-Path $evidence "$report.trx")
    $results = @($data.TestRun.Results.UnitTestResult)
    foreach ($name in $names) {
        $cases = @($results | Where-Object { $_.testName -like "*.$name" -or $_.testName -like "*.$name(*" })
        if (!$cases) { Record $name 'service' 'blocked' 'No test result' "$report.trx"; continue }
        $method = if ($name -in $simulated) { 'service + simulated fault' } else { 'service' }
        if ($name -like 'Verify_installed_*') { $method = 'installed application + read-only SQLite' }
        if ($name -eq 'Prepare_interrupted_desktop_fixture') { $method = 'service + simulated fault' }
        if ($name -eq 'Large_camera_jpeg_ocr_recognises_scaled_text') { $method = 'service + installed OCR host' }
        $failed = @($cases | Where-Object outcome -eq 'Failed')
        if ($failed) {
            $defect = if ($name -like 'Confirmed_name*') { 'Confirmed name search' } else { $name }
            Record $name $method 'failed' $failed[0].Output.ErrorInfo.Message "$report.trx" $defect
        } elseif (@($cases | Where-Object outcome -ne 'Passed').Count) {
            Record $name $method 'blocked' 'Skipped or incomplete' "$report.trx"
        } else {
            Record $name $method 'passed' "$($cases.Count) case(s) passed" "$report.trx"
        }
    }
}
