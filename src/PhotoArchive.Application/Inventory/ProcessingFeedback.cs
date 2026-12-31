namespace PhotoArchive.Application.Inventory;

public static class ProcessingFeedback
{
    public static string OperationTime(DateTimeOffset? instant, TimeZoneInfo? zone = null) =>
        instant is null ? "—" : TimeZoneInfo.ConvertTime(instant.Value, zone ?? TimeZoneInfo.Local)
            .ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);

    public static bool RetryCandidate(ScanJob stage)
    {
        if ((stage.Kind is JobKind.Visual or JobKind.Description or JobKind.Semantic or JobKind.Ocr
            or JobKind.FaceDetection or JobKind.FacialEmbeddings) &&
            (stage.Unsupported > 0 || stage.LastError is "VisualResourceLimit" or "OcrDecodeLimit"
                or "UnqualifiedJpegTrailer" or "UnqualifiedRenderingMetadata" or "UnqualifiedJpegEncoding"))
            return true;
        if (stage.State != JobState.Failed && stage.Errors == 0) return false;
        // A single last issue cannot classify every failure in a mixed batch.
        if (stage.Errors > 1 || stage.Unsupported > 0) return true;
        return stage.LastError is not ("UnsupportedHardware" or "UnsupportedCapability" or "UnsupportedFormat"
            or "UnqualifiedImageFormat" or "UnqualifiedRenderingMetadata" or "UnqualifiedJpegEncoding"
            or "VisualResourceLimit" or "ModelInputResourceLimit" or "OcrDecodeLimit" or "MalformedImage");
    }

    public static ScanJob Summary(IReadOnlyList<ScanJob> stages)
    {
        var current = stages.FirstOrDefault(stage => stage.State < JobState.Completed)
            ?? stages.FirstOrDefault(stage => stage.State == JobState.Failed)
            ?? stages.FirstOrDefault(stage => stage.State == JobState.Cancelled) ?? stages[^1];
        var blocked = stages.Any(stage => stage.State == JobState.Failed) && current.State < JobState.Completed;
        return stages[0] with
        {
            State = blocked ? JobState.Waiting : current.State,
            Candidates = stages.Sum(stage => stage.Candidates),
            Skipped = stages.Sum(stage => stage.Skipped),
            Errors = stages.Sum(stage => stage.Errors),
            Unsupported = stages.Sum(stage => stage.Unsupported),
            Partial = stages.Any(stage => stage.Partial),
            Retries = stages.Sum(stage => stage.Retries),
            EndedAt = current.State >= JobState.Completed ? stages.Max(stage => stage.EndedAt) : null,
            LastError = stages.LastOrDefault(stage => stage.LastError is not null)?.LastError
        };
    }

    public static string Workflow(IReadOnlyList<ScanJob> stages, long eligible)
    {
        var summary = Summary(stages);
        var text = $"{Outcome(summary)} · {summary.Candidates} processed · {summary.Skipped} reused/skipped · {summary.Errors} failed · {summary.Unsupported} unsupported across stages";
        var active = stages.FirstOrDefault(s => s.State == JobState.Running);
        if (active is not null && active.Kind is not (JobKind.Inventory or JobKind.RecurringPeople or JobKind.EventDiscovery))
        {
            var processed = active.Candidates + active.Skipped + active.Errors + active.Unsupported;
            if (eligible > processed && processed > 0 && active.Elapsed.TotalSeconds >= 1)
                text += $"\n{active.Kind}: approximately {TimeSpan.FromSeconds((eligible - processed) * active.Elapsed.TotalSeconds / processed):g} remaining";
        }
        return text + "\n" + string.Join("\n", stages.Select(Stage));
    }

    public static string MetadataInformation(PhotoArchive.Application.Metadata.MetadataStatus status) => status switch
    {
        PhotoArchive.Application.Metadata.MetadataStatus.Pending => "Information not yet processed. Choose Read photograph information in Process photographs.",
        PhotoArchive.Application.Metadata.MetadataStatus.Complete => "Metadata processing completed. Dates and locations may be absent from the photograph.",
        PhotoArchive.Application.Metadata.MetadataStatus.Partial => "Metadata processing completed with limited information. Review the extraction warnings.",
        PhotoArchive.Application.Metadata.MetadataStatus.Failed => "Metadata processing failed. Check Jobs before retrying extraction.",
        PhotoArchive.Application.Metadata.MetadataStatus.Stale => "Information needs updating. Run Read photograph information again.",
        _ => "Information status is unavailable. Check Jobs."
    };
    public static string Outcome(ScanJob job) => job.State == JobState.Completed
        ? job.Errors > 0 ? "Completed with errors" : job.Partial || job.Unsupported > 0
            ? "Completed with warnings" : "Completed successfully"
        : job.State.ToString();

    public static string WorkflowOutcome(IReadOnlyList<ScanJob> stages)
    {
        var summary = Summary(stages);
        if (stages.Any(s => s.State == JobState.Failed))
            return summary.State == JobState.Waiting ? "Awaiting attention" : "Interrupted";
        return summary.State switch
        {
            JobState.Waiting => "Waiting to retry",
            JobState.Running => "Processing",
            _ => Outcome(summary)
        };
    }

    public static string Photographs(long count) => count == 1 ? "1 photograph" : $"{count:N0} photographs";

    public static string Results(ScanJob job)
    {
        var count = job.Candidates.ToString("N0");
        var photos = Photographs(job.Candidates);
        var result = job.Kind switch
        {
            JobKind.Inventory => $"{photos} found",
            JobKind.Metadata => $"{photos} examined for information",
            JobKind.Binary => $"{photos} checked for identical files",
            JobKind.Visual => job.Candidates == 1 ? "1 visual result" : $"{count} visual results",
            JobKind.Description => job.Candidates == 1 ? "1 private description generated" : $"{count} private descriptions generated",
            JobKind.Semantic => $"{photos} indexed for visual search",
            JobKind.Ocr => $"{photos} checked for text",
            JobKind.GeographicEnrichment => job.Candidates == 1 ? "1 place result" : $"{count} place results",
            JobKind.SavedPlaces => $"{photos} checked against saved places",
            JobKind.TemporalLocation => job.Candidates == 1 ? "1 location assessment" : $"{count} location assessments",
            JobKind.FaceDetection => $"{photos} checked for faces",
            JobKind.FacialEmbeddings => $"{photos} with completed comparison checks",
            JobKind.RecurringPeople when job.State == JobState.Completed => $"{count} face instances assessed",
            JobKind.RecurringPeople => $"{count} face instances processed",
            JobKind.EventDiscovery => job.Candidates == 1 ? "1 suggested event" : $"{count} suggested events",
            _ => count
        };
        if (job.Skipped > 0)
            result += job.Kind switch
            {
                JobKind.Inventory => job.Skipped == 1 ? " · 1 entry skipped" : $" · {job.Skipped:N0} entries skipped",
                JobKind.RecurringPeople => $" · {job.Skipped:N0} cached face instances reused",
                JobKind.Visual => $" · {job.Skipped:N0} reused (includes shared results above)",
                _ => $" · {job.Skipped:N0} reused or unchanged"
            };
        if (job.Unsupported > 0)
            result += $" · {job.Unsupported:N0} " + (job.Kind is JobKind.GeographicEnrichment or JobKind.TemporalLocation
                ? "without suitable evidence" : job.Kind == JobKind.FacialEmbeddings ? "excluded from comparison" : "unsupported or deferred");
        if (job.Errors > 0) result += $" · {job.Errors:N0} failed";
        if (job.Partial && job.Errors == 0) result += " · partial results";
        return result;
    }

    public static string Stage(ScanJob job) =>
        $"{job.Kind}: {Outcome(job)} — {job.Candidates} processed, {job.Skipped} reused/skipped, " +
        $"{job.Errors} failed, {job.Unsupported} unsupported" +
        (job.LastError is null ? "" : "\n" + Explain(job.LastError));

    public static string Explain(string issue) => issue switch
    {
        "Offline" or "Inaccessible" or "SourceUnavailable" or "ReviewRequired" or "SourceOffline" or "StorageUnavailable" => "Check the folder connection and verify its location in Folders. Waiting jobs can resume after reconnection.",
        "EntryUnavailable" or "AccessDenied" => "Check that the folder and photographs are accessible. Review the affected folder before trying again.",
        "IdentityMismatch" or "IdentityUnavailable" => "The folder identity could not be verified. Check the registered location in Folders.",
        "ReparsePoint" or "UnsafeBinaryPath" => "A redirected or offline entry was skipped. Check the folder and file availability.",
        "BinaryReadFailure" or "FileUnavailable" or "FileNotFound" or "Missing" => "A photograph could not be read. Check that it is still in the registered folder and that you can open it.",
        "StaleInput" or "VisualInputChanged" or "DirectoryChangedDuringReplay" => "Files changed during processing. Check the folder and run discovery again.",
        "MalformedOrUnreadableImage" => "The photograph could not be read. Check its format and open it in the inspector.",
        "UnsupportedFormat" or "UnqualifiedImageFormat" => "This format could not be processed. Check the affected photograph in the inspector.",
        "ProcessingFailure" => "Processing stopped unexpectedly. Check the folder and available storage, then review a retry plan.",
        "UnsupportedXmpStructure" => "The companion file has an unsupported structure. Review the photograph information and the original sidecar.",
        "TransientRead" => "Reading the folder was interrupted. Check the connection and retry.",
        "VisualDeadline" => "The photograph took too long to decode. Try again with fewer concurrent workloads.",
        "ProviderUnavailable" or "ModelUnavailable" => "Check the local description service and approved model in Components.",
        "GeographicPackUnavailable" or "GeographicPackChanged" => "Check the offline geographic pack in Components and retry with the current pack.",
        "GeographicLookupFailed" => "The offline lookup failed for recorded coordinates. Check the geographic pack and retry.",
        "ResourceExhausted" or "InsufficientStorage" => "Check free space and available memory before trying again.",
        "UnsupportedHardware" or "UnsupportedCapability" => "This computer or model cannot perform this operation. Check Components.",
        "UnsupportedInput" or "InvalidInput" => "The photograph could not be decoded for this operation. Check its format in the inspector.",
        "Timeout" or "ProviderFailure" or "InvalidOutput" => "The local description service could not finish this photograph. Check the service and retry.",
        "EventInputsChanged" => "Evidence changed during event discovery. Check the dates and retry the selected folder.",
        "PeopleConfigurationChanged" => "The saved clustering profile changed. Cancel this job and explicitly rebuild with the current experimental profile.",
        "PeopleInputChanged" => "Cached face evidence changed during discovery. The durable job will retry; rebuild stale results explicitly if needed.",
        "PeopleWorkerUnavailable" => "Local recurring-person discovery is unavailable in this host.",
        "FacialProviderUnavailable" => "Configure the approved local SFace embedding model with PHOTOARCHIVE_FACIAL_MODEL and restart. Other operations remain available.",
        "FacialConfigurationChanged" => "The embedding profile changed. Cancel this job and explicitly start a compatible workflow.",
        "FacialDetectionsMissingOrIncompatible" => "Current compatible face detections are required. Explicitly select Detect faces if detection is intended.",
        "FacialInputChanged" or "FacialDetectionsChanged" => "The photograph or face detections changed. Refresh and explicitly reprocess before comparison.",
        "FacialOutputOrRuntimeFailure" => "Local embedding inference failed or returned invalid output. No vector from that attempt was accepted.",
        "FacialLandmarksOrSizeUnsuitable" or "FacialEyeGeometryUnsuitable" or "FacialLandmarkGeometryUnsuitable" or "FacialAlignmentUnsuitable" or "FacialCropCoverageUnsuitable" => "This face lacks suitable size, landmarks or image coverage for qualified alignment. No unaligned fallback was used.",
        "FaceProviderUnavailable" or "FaceWorkerUnavailable" => "Configure the owner-approved local face model with PHOTOARCHIVE_FACE_MODEL and restart; other processing operations remain available.",
        "FaceConfigurationChanged" => "The configured face model or policy differs from the saved job. Cancel that job and explicitly start a compatible workflow.",
        "FaceInputChanged" => "The photograph or source changed during face processing; refresh the inventory and retry without using stale coordinates.",
        "FaceRuntimeFailure" => "Local face inference failed. Check the approved model/runtime and inspect private provenance before retrying.",
        "FaceOutputMalformed" or "FaceOutputBoxInvalid" or "FaceOutputScoreInvalid" => "The detector returned invalid tensors or coordinates. No face detections from that attempt were accepted.",
        "SavedPlaceInputChanged" => "Cached evidence or place definitions changed during matching. The durable job will retry; review and recalculate stale associations.",
        "OcrProviderUnavailable" or "OcrHostUnavailable" or "OcrNativeRuntimeUnavailable" => "Check the bundled local OCR runtime, configure PHOTOARCHIVE_OCR_DATA with the approved English data and restart PhotoArchive.",
        "OcrHostRejectedInputOrModel" => "The OCR host rejected the prepared input or English data. Check the approved data checksum and image decoding limits.",
        "OcrConfigurationChanged" or "OcrEngineVersionChanged" => "The OCR engine or profile differs from the saved job. Cancel it and start a new workflow with the qualified runtime.",
        "OcrTimeout" => "OCR exceeded its 30-second deadline and the child process was stopped. Retry with fewer concurrent workloads or a smaller supported image.",
        "OcrDecodeLimit" => "OCR could not safely prepare this image within its source or scaled decoding limits. Use a smaller supported copy.",
        "OcrProviderFailure" or "OcrInvalidResponse" => "The isolated OCR process failed or returned invalid output. Retry the image and check the bundled native runtime if this persists.",
        "SemanticModelUnavailable" => "Configure PHOTOARCHIVE_CLIP_MODEL with the approved local model files and restart PhotoArchive.",
        "SemanticConfigurationChanged" => "The configured semantic model differs from the saved job. Cancel the job and start a new workflow with the intended model.",
        "SemanticTimeout" => "Local embedding inference exceeded its time limit. Retry after reducing concurrent system workloads.",
        "MalformedImage" => "Image decoding failed. Earlier decoder versions also rejected JPEG trailing data. Retry visual and AI processing with the current decoder; if it persists, inspect the image format.",
        "UnqualifiedJpegTrailer" => "Extra JPEG data could not be identified as padding or a supported motion video. Check the original or use a single-image export.",
        "UnqualifiedJpegAdditionalImage" => "The JPEG contains an additional-image directory. Use a single-image export for analysis.",
        "UnqualifiedJpegColourOrDepth" => "Analysis supports 8-bit greyscale or three-channel JPEG images.",
        "ProviderWarning" => "ExifTool returned metadata warnings. Available information was saved. Review the inspector.",
        "VisualResourceLimit" or "ModelInputResourceLimit" => "Image exceeds configured decoding limits. Review dimensions and resource settings.",
        "UnqualifiedJpegEncoding" => "JPEG encoding is outside the qualified decoder subset. Use a baseline JPEG export.",
        "UnqualifiedRenderingMetadata" => "This colour or rendering metadata is outside the qualified analysis profile. Ordinary previews use separate browsing rules.",
        "SuspiciousOutput" => "AI output was held for human review because it contained suspicious instructions.",
        _ => $"{issue}. Check the image inspector and local dependency availability before retrying."
    };
}
