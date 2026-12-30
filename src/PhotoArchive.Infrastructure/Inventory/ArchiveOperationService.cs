using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

/// <summary>Explicit fixed-NTFS plans with verified independent backups, journalled staging and restricted original-file mutations.</summary>
public sealed partial class ArchiveOperationService(SqliteCatalogue store, TimeProvider time)
{
    private readonly WindowsArchiveFileSystem archives = new();
    private readonly Func<string, long> availableBytes = path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    internal ArchiveOperationService(SqliteCatalogue store, TimeProvider time, Func<string, long> availableBytes) : this(store, time)
    {
        this.availableBytes = availableBytes;
    }
    private const FileAttributes Unsafe = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000;
    private OperationRoot Root(string path)
    {
        path = ArchivePaths.NormalizeRoot(path); var probe = archives.Probe(path);
        if (probe is not { Availability: SourceAvailability.Available, Evidence: { Kind: SourceKind.Fixed, FileSystem: "NTFS" } evidence })
            throw new InventoryPolicyException("Select an available fixed local NTFS directory.");
        return new(path, evidence);
    }
    private void CheckRoot(OperationRoot root)
    {
        var current = Root(root.Path);
        if (current.Evidence.Identity != root.Evidence.Identity) throw new InventoryPolicyException("A planned storage root changed. Reconcile the plan before proceeding.");
    }

    private static string Parent(string relative) => relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
    private static string Name(string relative) => relative[(relative.LastIndexOf('/') + 1)..];

    private sealed class DirectoryPins : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        public void Pin(string absolute, bool create)
        {
            var path = Path.GetPathRoot(absolute)!;
            Open(path);
            foreach (var part in absolute[path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, part);
                if (create && !Directory.Exists(path)) Directory.CreateDirectory(path);
                Open(path);
            }
        }
        private void Open(string path)
        {
            var handle = WindowsDirectoryHandles.PinDirectory(path);
            try
            {
                var attributes = (FileAttributes)WindowsDirectoryHandles.Information(handle).Attributes;
                if ((attributes & (Unsafe | FileAttributes.Directory)) != FileAttributes.Directory ||
                    !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
                    throw new InventoryPolicyException("A destination or source directory is redirected or unavailable.");
                handles.Add(handle);
            }
            catch { handle.Dispose(); throw; }
        }
        public void Dispose() { foreach (var h in handles.AsEnumerable().Reverse()) h.Dispose(); }
    }

    private static FileStream OpenVerifiedRead(string path)
    {
        var handle = WindowsDirectoryHandles.OpenRead(path);
        try
        {
            var attributes = (FileAttributes)WindowsDirectoryHandles.Information(handle).Attributes;
            if ((attributes & (Unsafe | FileAttributes.Directory)) != 0 || !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), path, StringComparison.OrdinalIgnoreCase))
                throw new InventoryPolicyException("A file is redirected, offline or unavailable.");
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static string Hash(Stream input, CancellationToken token, Stream? output = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read; while ((read = input.Read(buffer, 0, buffer.Length)) > 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); output?.Write(buffer, 0, read); }
            token.ThrowIfCancellationRequested(); return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
    private static string HashFile(string path, CancellationToken token) { using var read = OpenVerifiedRead(path); return Hash(read, token); }
    private static string FileIdentity(string path) { using var handle = WindowsDirectoryHandles.Open(path); var info=WindowsDirectoryHandles.Information(handle); if (((FileAttributes)info.Attributes & (Unsafe | FileAttributes.Directory)) != 0 || !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), path, StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Unsafe output file."); return WindowsDirectoryHandles.Identity(handle, info); }
    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private void ExternalRoot(OperationRoot root)
    {
        if (ArchivePaths.Overlaps(root.Path, store.WorkspacePath) || store.Sources().Any(s => ArchivePaths.Overlaps(root.Path, s.BoundPath)))
            throw new InventoryPolicyException("Choose backup and copy destinations separate from the workspace and registered archives.");
    }
    private MetadataInputs Observe(OperationRoot original, MetadataTarget target)
    {
        var inputs = new WindowsMetadataFiles(archives).Observe(original.Evidence, target);
        if (inputs.Image.Size != target.Size || inputs.Image.ModifiedTicks != target.ModifiedAt.UtcTicks || inputs.Image.CreatedTicks != target.CreatedAt?.UtcTicks || inputs.Image.Attributes != target.Attributes || (inputs.Image.Attributes & Unsafe) != 0)
            throw new InventoryPolicyException("Photo changed since inventory. Refresh before previewing or executing.");
        if (inputs.Companions.Any(c => c.Binding is CompanionBinding.Ambiguous or CompanionBinding.Unsafe || c.Stamp is null || (c.Stamp.Attributes & Unsafe) != 0))
            throw new InventoryPolicyException("Resolve ambiguous or unsafe companion files before proceeding.");
        return inputs;
    }

    public ArchiveOperationPlan Preview(Guid photograph, ArchiveOperationKind kind, string backupPath, string? destinationPath = null,
        OrganisationRule? rule = null, bool publishPeople = false, bool publishEvents = false, CancellationToken token = default, HashSet<string>? reservedTargets = null, PortableFields fields = PortableFields.All, PortableFields replaceFields = PortableFields.None)
        => BuildPlan(photograph, kind, backupPath, destinationPath, rule, publishPeople, publishEvents, token, reservedTargets, fields, replaceFields);

    // Rebuild without saving another draft. Read the actual target packet under the same pins and hash checks.
    public ProviderRead Revalidate(ArchiveOperationRecord record, CancellationToken token = default)
    {
        var plan = record.Plan;
        var saved = store.ReadOperation(plan.Id);
        if (record.State is not (ArchiveOperationState.Draft or ArchiveOperationState.Approved) ||
            saved.State != record.State || JsonSerializer.Serialize(saved.Plan) != JsonSerializer.Serialize(plan))
            throw new InventoryPolicyException("The saved plan changed. Inspect it again.");
        var path = plan.Files[0].Destination;
        var rule = path is null ? null : new OrganisationRule(Parent(path), Name(path));
        ProviderRead before = new([]);
        BuildPlan(plan.Photograph, plan.Kind, plan.Backup.Path, plan.Destination.Path, rule,
            plan.PublishedPeople.Count > 0, plan.PublishedEvents.Count > 0, token, null, plan.Fields, plan.ReplaceFields,
            plan, stream => before = XmpReader.Read(stream));
        if (before.Failed || before.Issue is not null) throw new InventoryPolicyException("Existing XMP could not be compared safely.");
        store.ValidatePendingOperation(record);
        return before;
    }

    private ArchiveOperationPlan BuildPlan(Guid photograph, ArchiveOperationKind kind, string backupPath, string? destinationPath,
        OrganisationRule? rule, bool publishPeople, bool publishEvents, CancellationToken token, HashSet<string>? reservedTargets,
        PortableFields fields, PortableFields replaceFields, ArchiveOperationPlan? expectedPlan = null, Action<Stream>? inspectExisting = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Unsupported archive operation.");
        const PortableFields scalarReplacements = PortableFields.Headline | PortableFields.Creators | PortableFields.Credit;
        if ((fields & ~PortableFields.All) != 0 || (replaceFields & ~scalarReplacements) != 0 || (replaceFields & ~fields) != 0)
            throw new InventoryPolicyException("Choose valid publication fields and explicit conflict replacements.");
        var (source, target) = store.OperationTarget(photograph); var original = Root(source.BoundPath);
        if (InventoryService.Assess(source, new(SourceAvailability.Available, original.Evidence)).Availability != SourceAvailability.Available) throw new InventoryPolicyException("Source binding needs reconciliation.");
        var backup = Root(backupPath); ExternalRoot(backup);
        var isCopy = kind is ArchiveOperationKind.Copy or ArchiveOperationKind.EmbeddedJpegCopy;
        var relocate = kind == ArchiveOperationKind.Relocate;
        var replace = kind == ArchiveOperationKind.EmbeddedJpegReplace;
        var destination = isCopy || relocate && !string.IsNullOrWhiteSpace(destinationPath) ? Root(destinationPath ?? "") : original;
        StorageSource? relocationSource = null;
        if (relocate && !StringComparer.OrdinalIgnoreCase.Equals(destination.Path, original.Path))
        {
            relocationSource = store.Sources().SingleOrDefault(s => StringComparer.OrdinalIgnoreCase.Equals(s.BoundPath, destination.Path));
            if (relocationSource is null || relocationSource.Binding != source.Binding ||
                InventoryService.Assess(relocationSource, new(SourceAvailability.Available, destination.Evidence)).Availability != SourceAvailability.Available ||
                BinaryIdentity.WindowsBinaryFiles.VolumeIdentity(original.Evidence) != BinaryIdentity.WindowsBinaryFiles.VolumeIdentity(destination.Evidence))
                throw new InventoryPolicyException("Relocation between archives requires a registered, available source on the same NTFS volume and matching current binding generations. Choose an organised copy for other profiles.");
            store.CheckCrossSourceRelocation(source.Id, relocationSource.Id, source.Binding);
        }
        if (isCopy) { ExternalRoot(destination); if (ArchivePaths.Overlaps(backup.Path, destination.Path)) throw new InventoryPolicyException("Backup and copy destination must be separate directories."); }
        using var pins = new DirectoryPins(); pins.Pin(ArchivePaths.Resolve(original.Path, Parent(target.RelativePath)), false); pins.Pin(backup.Path, false); pins.Pin(destination.Path, false);
        var inputs = Observe(original, target); var files = new List<OperationFile>();
        var metadataKey = store.OperationMetadataKey(photograph); var metadata = store.ReadMetadata(photograph);
        string? output = isCopy || relocate ? (rule ?? new OrganisationRule("", "{name}{ext}")).Destination(target.FileName, metadata is { Revision: var rev } && rev == target.Revision ? metadata.Projection.CaptureDate : null) : null;
        RelocationEvidence? relocation = null;
        if (relocate)
        {
            relocation = PreviewRelocation(original, destination, target, output!, inputs, pins) with
            { DestinationSource = relocationSource?.Id, DestinationBinding = relocationSource?.Binding };
            store.CheckRelocationKey(relocationSource?.Id ?? source.Id, relocationSource?.Binding ?? source.Binding, photograph, relocation.DestinationKey);
        }
        if (replace)
        {
            ValidateReplacementProfile(original, inputs.Image);
            if (!inputs.Image.Attributes.HasFlag(FileAttributes.Archive))
                throw new InventoryPolicyException("Original JPEG packet update requires an ordinary file whose archive attribute is already set.") { SuggestSidecarPreview = true };
        }
        foreach (var stamp in new[] { inputs.Image }.Concat(inputs.Companions.Select(c => c.Stamp!)))
        {
            token.ThrowIfCancellationRequested(); using var pin = new WindowsMetadataFiles(archives).Pin(original.Evidence, stamp);
            string? path = output;
            if (path is not null && stamp != inputs.Image)
            {
                var full = Name(stamp.Path).Equals(target.FileName + ".xmp", StringComparison.OrdinalIgnoreCase);
                path = ArchivePaths.Append(Parent(output!), (full ? Name(output!) : Path.GetFileNameWithoutExtension(Name(output!))) + ".xmp");
            }
            if (path is not null && Exists(ArchivePaths.Resolve(destination.Path, path)) && !(relocate && relocationSource is null && path.Equals(stamp.Path, StringComparison.OrdinalIgnoreCase))) throw new InventoryPolicyException("A proposed destination already exists. Choose another rule or destination.");
            files.Add(new(stamp, HashFile(ArchivePaths.Resolve(original.Path, stamp.Path), token), path));
        }
        if (Observe(original, target).Key != inputs.Key) throw new InventoryPolicyException("Original or companions changed during preview.");
        var id = expectedPlan?.Id ?? Guid.NewGuid();
        string? xml = null, sidecarPath = null, retainedSidecarPath = null; long? reviewVersion = null; IReadOnlyList<string> people = [], events = [];
        EmbeddedJpegPayload? embedded = null;
        if (kind is ArchiveOperationKind.Sidecar or ArchiveOperationKind.EmbeddedJpegCopy or ArchiveOperationKind.EmbeddedJpegReplace)
        {
            var expected = Path.GetExtension(target.FileName).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "JPEG",
                ".png" => "PNG",
                ".tif" or ".tiff" => "TIFF",
                ".webp" => "WEBP",
                ".dng" => "DNG",
                _ => null
            };
            if (expected is null || metadata?.DetectedFormat != expected) throw new InventoryPolicyException("XMP publication requires a detected JPEG, PNG, TIFF, WebP or DNG matching its extension on fixed NTFS.");
            if (metadataKey is null || metadata is null || metadata.Revision != target.Revision || metadata.Status is not (MetadataStatus.Complete or MetadataStatus.Partial)) throw new InventoryPolicyException("Extract current metadata before previewing publication.");
            if (!metadata.Companions.SequenceEqual(inputs.Companions)) throw new InventoryPolicyException("Companion observations changed since metadata extraction. Re-extract before previewing.");
            var review = store.ReadReviewedDescription(photograph);
            if (review is null || review.Rejected || review.Revision != target.Revision) throw new InventoryPolicyException("Confirm current description fields before publishing.");
            reviewVersion = review.Version; people = publishPeople ? store.ConfirmedPeople(photograph).Select(p => p.Name).Distinct().Order().ToArray() : [];
            events = publishEvents ? store.ConfirmedEventNames(photograph) : [];
            review = PortableSidecar.SelectFields(review, fields);
            if (people.Count == 0 && events.Count == 0 && review.Keywords.Length == 0 && (review.Creators?.Length ?? 0) == 0 &&
                new[] { review.Title, review.Description, review.Rights, review.Headline, review.Credit }.All(string.IsNullOrWhiteSpace))
                throw new InventoryPolicyException("Select at least one non-empty confirmed field for publication.");
            var keywords = metadata.Assertions.Where(a => a.Field == "keyword").SelectMany(a => a.Value.ValueKind == System.Text.Json.JsonValueKind.Array ? a.Value.EnumerateArray().ToArray() : new[] { a.Value }).Where(v => v.ValueKind == System.Text.Json.JsonValueKind.String).Select(v => v.GetString()!).ToArray();
            if (kind is ArchiveOperationKind.EmbeddedJpegCopy or ArchiveOperationKind.EmbeddedJpegReplace)
            {
                if (expected != "JPEG" || inputs.Companions.Count != 0)
                    throw new InventoryPolicyException("Embedding requires a detected JPEG without an existing companion.") { SuggestSidecarPreview = true };
                using var pin = new WindowsMetadataFiles(archives).Pin(original.Evidence, inputs.Image);
                using var read = OpenVerifiedRead(ArchivePaths.Resolve(original.Path, target.RelativePath));
                var sourceBytes = JpegEmbeddedXmp.ReadSource(read, token);
                if (Convert.ToHexString(SHA256.HashData(sourceBytes)) != files[0].Digest)
                    throw new InventoryPolicyException("JPEG content changed during preview.");
                var allowResize = kind == ArchiveOperationKind.EmbeddedJpegCopy;
                var packet = JpegEmbeddedXmp.Preview(sourceBytes, review, people, events, keywords, token, replaceFields, allowResize, inspectExisting);
                var verified = JpegEmbeddedXmp.Apply(sourceBytes, packet, token, allowResize);
                embedded = new(packet, Convert.ToHexString(SHA256.HashData(verified)), verified.LongLength, verified.Length != sourceBytes.Length);
            }
            else if (inputs.Companions.Count == 0)
            {
                xml = PortableSidecar.Create(review, people, events, keywords); sidecarPath = target.RelativePath + ".xmp";
                if (Exists(ArchivePaths.Resolve(original.Path, sidecarPath))) throw new InventoryPolicyException("The sidecar destination already exists.");
            }
            else
            {
                var companion = inputs.Companions.Single(); sidecarPath = companion.Path;
                using var pin = new WindowsMetadataFiles(archives).Pin(original.Evidence, companion.Stamp!);
                using var read = OpenVerifiedRead(ArchivePaths.Resolve(original.Path, companion.Path));
                if (Hash(read, token) != files[1].Digest) throw new InventoryPolicyException("Existing companion changed during preview.");
                read.Position = 0;
                inspectExisting?.Invoke(read);
                read.Position = 0; xml = PortableSidecar.Merge(read, review, people, events, keywords, replaceFields);
                retainedSidecarPath = ArchivePaths.Append(Parent(sidecarPath), ".photoarchive-" + id.ToString("N") + ".previous-xmp");
            }
        }
        var plan = new ArchiveOperationPlan(id, kind, photograph, target.Revision, source.Id, source.Binding, original, destination, backup, files, sidecarPath, xml, xml is null ? null : HashText(xml), reviewVersion, people, events, time.GetUtcNow(), kind is ArchiveOperationKind.Copy or ArchiveOperationKind.Relocate ? null : metadataKey, retainedSidecarPath, embedded, fields, replaceFields, relocation);
        var steps = new List<ArchiveOperationStep>();
        foreach (var file in files) steps.Add(new(steps.Count, "backup", ArchivePaths.Append(id.ToString("N"), Name(file.Source.Path)), file.Digest, null, false));
        if (isCopy || relocate) foreach (var file in files) steps.Add(new(steps.Count, relocate ? "relocate" : embedded is null ? "copy" : "embedded-copy", file.Destination!, embedded?.OutputDigest ?? file.Digest, null, false));
        else if (replace)
        {
            steps.Add(new(steps.Count, "replace-image", target.RelativePath, embedded!.OutputDigest, null, false));
            steps.Add(new(steps.Count, "write-intent", target.RelativePath, files[0].Digest, null, false));
        }
        else
        {
            if (retainedSidecarPath is not null) steps.Add(new(steps.Count, "retain", retainedSidecarPath, files[1].Digest, null, false));
            steps.Add(new(steps.Count, "sidecar", sidecarPath!, plan.SidecarDigest!, null, false));
        }
        if (reservedTargets is not null && (isCopy || relocate))
        {
            var outputs = files.Select(f => ArchivePaths.Resolve(destination.Path, f.Destination!)).ToArray();
            if (outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Length || outputs.Any(reservedTargets.Contains)) throw new InventoryPolicyException("Copy destination collides with another photograph in the same preview batch.");
            foreach(var outputPath in outputs)reservedTargets.Add(outputPath);
        }
        if (expectedPlan is null) store.SaveOperation(plan, steps);
        else if (JsonSerializer.Serialize(plan with { CreatedAt = expectedPlan.CreatedAt }) != JsonSerializer.Serialize(expectedPlan)
            || !steps.SequenceEqual(store.OperationSteps(id)))
            throw new InventoryPolicyException("The source, destination or proposed values changed. Prepare a fresh preview.");
        return plan;
    }

    public bool HasVerifiedBackups(Guid operation, CancellationToken token = default)
    {
        var plan = store.ReadOperation(operation).Plan;
        CheckRoot(plan.Backup);
        var backups = store.OperationSteps(operation).Where(s => s.Role == "backup").ToArray();
        return backups.Length == plan.Files.Count && backups.All(s => s.Complete && VerifiedOutput(plan.Backup, s, token));
    }

    private static bool VerifiedOutput(OperationRoot root, ArchiveOperationStep step, CancellationToken token)
    {
        var path = ArchivePaths.Resolve(root.Path, step.Destination);
        return step.StagingIdentity is not null && Exists(path) && FileIdentity(path) == step.StagingIdentity && HashFile(path, token) == step.Digest;
    }

    private string PrepareStage(ArchiveOperationPlan plan, OperationRoot root, ArchiveOperationStep step, CancellationToken token, Action<ArchiveOperationBoundary,int>? checkpoint)
    {
        var stageRelative = step.StagingPath;
        if (stageRelative is not null && File.Exists(ArchivePaths.Resolve(root.Path, stageRelative)) && HashFile(ArchivePaths.Resolve(root.Path, stageRelative), token) == step.Digest) return stageRelative;
        var required = step.Role == "sidecar" ? Encoding.UTF8.GetByteCount(plan.SidecarXml!) :
            step.Role == "embedded-copy" && plan.EmbeddedJpeg?.OutputSize is long size ? size : plan.Files[step.Role == "backup" ? step.Index : step.Index - plan.Files.Count].Source.Size;
        if (required > availableBytes(root.Path)) throw new InventoryPolicyException("Insufficient available space for the next verified file. Free space on the planned storage and resume.");
        stageRelative = ArchivePaths.Append(Parent(step.Destination), ".photoarchive-" + plan.Id.ToString("N") + "-" + Guid.NewGuid().ToString("N") + ".stage");
        store.JournalStage(plan.Id, step.Index, stageRelative);
        var stage = ArchivePaths.Resolve(root.Path, stageRelative);
        using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.WriteThrough))
        {
            using var input = OpenStageInput(plan, step, token);
            if (Hash(input, token, output) != step.Digest) throw new InventoryPolicyException("Staged content differs from the approved digest.");
            checkpoint?.Invoke(ArchiveOperationBoundary.StageWritten, step.Index); output.Flush(true);
        }
        if (HashFile(stage, token) != step.Digest) throw new InventoryPolicyException("Staging verification failed.");
        return stageRelative;
    }

    private static Stream OpenStageInput(ArchiveOperationPlan plan, ArchiveOperationStep step, CancellationToken token)
    {
        if (step.Role == "sidecar") return new MemoryStream(Encoding.UTF8.GetBytes(plan.SidecarXml!));
        var path = ArchivePaths.Resolve(plan.Original.Path, plan.Files[step.Role == "backup" ? step.Index : step.Index - plan.Files.Count].Source.Path);
        if (step.Role is not ("embedded-copy" or "replace-image")) return OpenVerifiedRead(path);
        using var source = OpenVerifiedRead(path);
        var bytes = JpegEmbeddedXmp.ReadSource(source, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != plan.Files[0].Digest || plan.EmbeddedJpeg is null)
            throw new InventoryPolicyException("Embedded copy source or approved packet changed.");
        return new MemoryStream(JpegEmbeddedXmp.Apply(bytes, plan.EmbeddedJpeg.Packet, token, step.Role == "embedded-copy" && plan.EmbeddedJpeg.Resized));
    }
    private void RetainCompanion(ArchiveOperationPlan plan, ArchiveOperationStep step, CancellationToken token, Action<ArchiveOperationBoundary,int>? checkpoint)
    {
        var old = plan.Files[1]; var source = ArchivePaths.Resolve(plan.Original.Path, old.Source.Path);
        var destination = ArchivePaths.Resolve(plan.Original.Path, step.Destination);
        store.JournalStage(plan.Id, step.Index, old.Source.Path);
        using (var handle = WindowsDirectoryHandles.OpenForPublication(source))
        {
            var info = WindowsDirectoryHandles.Information(handle); var identity = WindowsDirectoryHandles.Identity(handle, info);
            if (identity != old.Source.Identity || info.Size != old.Source.Size || DateTime.FromFileTimeUtc(info.Modified).Ticks != old.Source.ModifiedTicks ||
                ((FileAttributes)info.Attributes & (Unsafe | FileAttributes.Directory | FileAttributes.ReadOnly)) != 0 ||
                !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), source, StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("The existing companion changed or is read-only.");
            using var read = new FileStream(handle,FileAccess.Read);
            if (Hash(read,token) != old.Digest) throw new InventoryPolicyException("Existing companion bytes changed.");
            store.JournalReady(plan.Id,step.Index,identity); checkpoint?.Invoke(ArchiveOperationBoundary.StageReady,step.Index);
            token.ThrowIfCancellationRequested();
            store.PublishOperationFile(plan,()=>WindowsDirectoryHandles.PublishNewFile(handle,destination));
            if (!string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle),destination,StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Retained companion path is unexpected.");
        }
        checkpoint?.Invoke(ArchiveOperationBoundary.FileRenamed,step.Index);
        if (HashFile(destination,token) != old.Digest) throw new InventoryPolicyException("Retained companion verification failed.");
        store.JournalVerified(plan.Id,step.Index);
    }

    // Recovery accepts a final file only if a prior staged publication was journalled and the expected digest is verified.
    public void Execute(Guid operation, CancellationToken token = default, Action<int>? progress = null,
        Action<ArchiveOperationBoundary, int>? checkpoint = null)
    {
        var lockPath = Path.Combine(store.WorkspacePath, "archive-operation.lock");
        using var workspacePins = new DirectoryPins(); workspacePins.Pin(store.WorkspacePath, false);
        if (Exists(lockPath) && (File.GetAttributes(lockPath) & Unsafe) != 0) throw new InventoryPolicyException("Unsafe operation lock path.");
        using var executionLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var record = store.ReadOperation(operation); var plan = record.Plan;
        if (record.State == ArchiveOperationState.Complete) return;
        if (plan.Kind is ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate)
        {
            ExecuteMutation(record, token, progress, checkpoint);
            return;
        }
        if (!Enum.IsDefined(plan.Kind) || plan.Kind == ArchiveOperationKind.EmbeddedJpegCopy && (plan.EmbeddedJpeg is null || plan.Files.Count != 1))
            throw new InventoryPolicyException("The saved operation profile is unsupported.");
        store.ChangeOperation(operation, ArchiveOperationState.Running, null, ArchiveOperationState.Approved, ArchiveOperationState.Running, ArchiveOperationState.Attention);
        try
        {
            CheckRoot(plan.Original); CheckRoot(plan.Backup); CheckRoot(plan.Destination); ExternalRoot(plan.Backup); if (plan.Kind is ArchiveOperationKind.Copy or ArchiveOperationKind.EmbeddedJpegCopy) ExternalRoot(plan.Destination);
            var (source, target) = store.OperationTarget(plan.Photograph);
            if (source.Id != plan.Source || source.Binding != plan.Binding || target.Revision != plan.Revision || source.BoundPath != plan.Original.Path) throw new InventoryPolicyException("The planned photograph revision or source binding changed.");
            using var pins = new DirectoryPins(); pins.Pin(ArchivePaths.Resolve(plan.Original.Path, Parent(target.RelativePath)), false); pins.Pin(plan.Backup.Path, false); pins.Pin(plan.Destination.Path, false);
            CheckRoot(plan.Original); CheckRoot(plan.Backup); CheckRoot(plan.Destination);
            var inputs = Observe(plan.Original, target); var steps = store.OperationSteps(operation);
            // A recovered sidecar may now be visible as a companion; it must match our prior journalled output.
            var observed = new[] { inputs.Image }.Concat(inputs.Companions.Select(c => c.Stamp!)).ToArray();
            var planned = plan.Files.Select(f => f.Source).ToArray();
            var sidecarStep = steps.Last();
            var retainStep = steps.FirstOrDefault(s => s.Role == "retain");
            var retained = retainStep is not null && VerifiedOutput(plan.Original, retainStep, token);
            var published = plan.Kind == ArchiveOperationKind.Sidecar && VerifiedOutput(plan.Original, sidecarStep, token);
            if (published || retained)
            {
                if (inputs.Image != planned[0] || inputs.Companions.Count > (published ? 1 : 0) || published && (inputs.Companions.Count != 1 || inputs.Companions[0].Path != plan.SidecarPath))
                    throw new InventoryPolicyException("Unexpected companion state after interrupted publication.");
            }
            else if (!observed.SequenceEqual(planned)) throw new InventoryPolicyException("Original or companion stamps changed since preview.");
            var sourcePins = new List<IDisposable>();
            try
            {
                foreach (var file in plan.Files)
                {
                    var isOldSidecar = plan.RetainedSidecarPath is not null && file.Source.Path == plan.SidecarPath;
                    if (isOldSidecar && retained) continue;
                    if (!isOldSidecar) sourcePins.Add(new WindowsMetadataFiles(archives).Pin(plan.Original.Evidence, file.Source));
                    if (HashFile(ArchivePaths.Resolve(plan.Original.Path, file.Source.Path), token) != file.Digest) throw new InventoryPolicyException("Source content changed since preview.");
                }
                if (plan.Kind is ArchiveOperationKind.Sidecar or ArchiveOperationKind.EmbeddedJpegCopy)
                {
                    var review = store.ReadReviewedDescription(plan.Photograph);
                    if (review is null || review.Version != plan.ReviewVersion || review.Rejected || review.Revision != plan.Revision ||
                        plan.PublishedPeople.Count > 0 && !plan.PublishedPeople.SequenceEqual(store.ConfirmedPeople(plan.Photograph).Select(p => p.Name).Distinct().Order()) ||
                        plan.PublishedEvents.Count > 0 && !plan.PublishedEvents.SequenceEqual(store.ConfirmedEventNames(plan.Photograph))) throw new InventoryPolicyException("Human review changed since publication preview.");
                }
                foreach (var savedStep in steps)
                {
                    token.ThrowIfCancellationRequested(); var step = savedStep.Role == "sidecar" ? store.OperationSteps(operation).Single(s => s.Role == "sidecar") : savedStep; var root = step.Role == "backup" ? plan.Backup : plan.Destination; CheckRoot(root);
                    var absolute = ArchivePaths.Resolve(root.Path, step.Destination); using var outputPins = new DirectoryPins(); outputPins.Pin(ArchivePaths.Resolve(root.Path, Parent(step.Destination)), true);
                    if (Exists(absolute))
                    {
                        if (step.StagingIdentity is not null && FileIdentity(absolute) == step.StagingIdentity && HashFile(absolute, token) == step.Digest)
                        { if (!step.Complete) store.JournalVerified(operation, step.Index); progress?.Invoke(step.Index + 1); continue; }
                        throw new InventoryPolicyException("Destination collision or unexpected external modification. Preserve the files and inspect the journal.");
                    }
                    if (step.Complete) throw new InventoryPolicyException("A previously verified output is missing. Inspect the journal.");
                    if (step.Role != "backup") foreach (var backup in store.OperationSteps(operation).Where(s => s.Role == "backup"))
                        if (!backup.Complete || HashFile(ArchivePaths.Resolve(plan.Backup.Path, backup.Destination), token) != backup.Digest) throw new InventoryPolicyException("Backup verification failed. Publication stopped.");
                    if (step.Role == "retain")
                    {
                        // Stage and verify the replacement before removing the old companion from its bound filename.
                        PrepareStage(plan, root, store.OperationSteps(operation).Single(s => s.Role == "sidecar"), token, checkpoint);
                        RetainCompanion(plan, step, token, checkpoint);
                        progress?.Invoke(step.Index + 1); continue;
                    }
                    var stageRelative = PrepareStage(plan, root, step, token, checkpoint);

                    var stageAbsolute = ArchivePaths.Resolve(root.Path, stageRelative!);
                    using (var handle = WindowsDirectoryHandles.OpenForPublication(stageAbsolute))
                    {
                        var info = WindowsDirectoryHandles.Information(handle);
                        if (((FileAttributes)info.Attributes & (Unsafe | FileAttributes.Directory)) != 0 || !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), stageAbsolute, StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Unsafe staged file.");
                        var identity = WindowsDirectoryHandles.Identity(handle, info);
                        using var read = new FileStream(handle, FileAccess.Read);
                        if (identity.Length == 0 || Hash(read, token) != step.Digest) throw new InventoryPolicyException("Staging verification failed.");
                        store.JournalReady(operation, step.Index, identity);
                        checkpoint?.Invoke(ArchiveOperationBoundary.StageReady, step.Index);
                        token.ThrowIfCancellationRequested(); CheckRoot(root);
                        store.PublishOperationFile(plan, () => WindowsDirectoryHandles.PublishNewFile(handle, absolute));
                        if (!string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), absolute, StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Published handle path is unexpected.");
                    }
                    checkpoint?.Invoke(ArchiveOperationBoundary.FileRenamed, step.Index);
                    if (HashFile(absolute, token) != step.Digest) throw new InventoryPolicyException("Published file verification failed.");
                    store.JournalVerified(operation, step.Index); progress?.Invoke(step.Index + 1);
                }
                foreach (var file in plan.Files) if (HashFile(ArchivePaths.Resolve(plan.Original.Path, plan.RetainedSidecarPath is not null && file.Source.Path == plan.SidecarPath ? plan.RetainedSidecarPath : file.Source.Path), token) != file.Digest) throw new InventoryPolicyException("Original content changed during execution.");
                foreach (var step in store.OperationSteps(operation))
                    if (!step.Complete || HashFile(ArchivePaths.Resolve(step.Role == "backup" ? plan.Backup.Path : plan.Destination.Path, step.Destination), token) != step.Digest) throw new InventoryPolicyException("Final output or backup verification failed.");
            }
            finally { foreach (var pin in sourcePins) pin.Dispose(); }
            if(plan.Kind==ArchiveOperationKind.Sidecar)
            {
                var latest=Observe(plan.Original,target);
                if(latest.Companions.Count!=1 || latest.Companions[0].Path!=plan.SidecarPath)throw new InventoryPolicyException("Companion binding changed after publication; inspect the journal.");
            }
            store.CompleteArchiveOperation(plan);
        }
        catch (Exception error)
        {
            var issue = error is OperationCanceledException ? "Cancelled; resume the saved plan" : error is InventoryPolicyException ? error.Message : "File operation interrupted; inspect the saved journal and retry";
            store.ChangeOperation(operation, ArchiveOperationState.Attention, issue, ArchiveOperationState.Running); throw;
        }
    }

    public void RestoreRetainedCompanion(Guid operation, CancellationToken token = default)
    {
        var record = store.ReadOperation(operation); var plan = record.Plan;
        if (record.State == ArchiveOperationState.RolledBack) return;
        if (record.State is not (ArchiveOperationState.Attention or ArchiveOperationState.Running) || plan.RetainedSidecarPath is null || plan.SidecarPath is null)
            throw new InventoryPolicyException("Only an interrupted existing-sidecar merge with retained evidence supports this restoration.");
        using var workspace = new DirectoryPins(); workspace.Pin(store.WorkspacePath, false);
        var lockPath = Path.Combine(store.WorkspacePath, "archive-operation.lock");
        if (Exists(lockPath) && (File.GetAttributes(lockPath) & Unsafe) != 0) throw new InventoryPolicyException("Unsafe operation lock path.");
        using var executionLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        CheckRoot(plan.Original); CheckRoot(plan.Backup);
        using var pins = new DirectoryPins(); pins.Pin(ArchivePaths.Resolve(plan.Original.Path, Parent(plan.SidecarPath)), false); pins.Pin(plan.Backup.Path, false);
        var old = plan.Files[1]; var original = ArchivePaths.Resolve(plan.Original.Path, plan.SidecarPath); var retained = ArchivePaths.Resolve(plan.Original.Path, plan.RetainedSidecarPath);
        using var imagePin = new WindowsMetadataFiles(archives).Pin(plan.Original.Evidence, plan.Files[0].Source);
        if (HashFile(ArchivePaths.Resolve(plan.Original.Path, plan.Files[0].Source.Path), token) != plan.Files[0].Digest) throw new InventoryPolicyException("Original photograph changed.");
        foreach (var step in store.OperationSteps(operation).Where(s => s.Role == "backup"))
            if (!step.Complete || !VerifiedOutput(plan.Backup, step, token)) throw new InventoryPolicyException("Independently verified backups are required for restoration.");
        if (Exists(original))
        {
            if (!Exists(retained) && FileIdentity(original) == old.Source.Identity && HashFile(original, token) == old.Digest)
            { store.RestoreOperationCompanion(plan, () => { }); return; }
            throw new InventoryPolicyException("The original companion name is occupied. Resolve the collision without overwriting either file.");
        }
        var (_, target) = store.OperationTarget(plan.Photograph);
        if (Observe(plan.Original, target).Companions.Count != 0) throw new InventoryPolicyException("Another companion appeared. Review it before restoring the retained original.");
        using (var handle = WindowsDirectoryHandles.OpenForPublication(retained))
        {
            var info = WindowsDirectoryHandles.Information(handle);
            if (WindowsDirectoryHandles.Identity(handle, info) != old.Source.Identity || ((FileAttributes)info.Attributes & (Unsafe | FileAttributes.Directory)) != 0 || !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), retained, StringComparison.OrdinalIgnoreCase))
                throw new InventoryPolicyException("Retained companion identity is unexpected.");
            using var read = new FileStream(handle, FileAccess.Read);
            if (Hash(read, token) != old.Digest) throw new InventoryPolicyException("Retained companion bytes changed.");
            store.RestoreOperationCompanion(plan, () =>
            {
                token.ThrowIfCancellationRequested(); WindowsDirectoryHandles.PublishNewFile(handle, original);
                if (!string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), original, StringComparison.OrdinalIgnoreCase)) throw new InventoryPolicyException("Restored path is unexpected.");
                read.Position = 0;
                if (Hash(read, token) != old.Digest) throw new InventoryPolicyException("Restored companion verification failed.");
            });
        }
        if (HashFile(original, token) != old.Digest) throw new InventoryPolicyException("Restored companion verification failed.");
    }
}
