using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Infrastructure.Inventory;

public sealed partial class ArchiveOperationService
{
    private const FileAttributes OrdinaryFile = FileAttributes.Archive | FileAttributes.Normal | FileAttributes.NotContentIndexed;

    private static FileStamp MutationStamp(SafeFileHandle handle, string absolute, string relative)
    {
        var info = WindowsDirectoryHandles.Information(handle);
        if (info.Links != 1 || ((FileAttributes)info.Attributes & ~OrdinaryFile) != 0 ||
            !WindowsDirectoryHandles.HasOnlyDefaultStream(handle) ||
            !string.Equals(WindowsArchiveFileSystem.ReadDosPath(handle), absolute, StringComparison.Ordinal))
            throw new InventoryPolicyException("Original-file operations require an ordinary, singly linked NTFS file with no alternate streams and exact path spelling.");
        return new(relative, WindowsDirectoryHandles.Identity(handle, info), info.Size, DateTime.FromFileTimeUtc(info.Modified).Ticks,
            DateTime.FromFileTimeUtc(info.Created).Ticks, (FileAttributes)info.Attributes);
    }

    private static void ValidateReplacementProfile(OperationRoot root, FileStamp stamp)
    {
        var path = ArchivePaths.Resolve(root.Path, stamp.Path);
        using var handle = WindowsDirectoryHandles.OpenRead(path);
        if (MutationStamp(handle, path, stamp.Path) != stamp || string.IsNullOrEmpty(stamp.Identity))
            throw new InventoryPolicyException("The original-file storage profile or stamp changed.");
    }

    private RelocationEvidence PreviewRelocation(OperationRoot root, OperationRoot destination, MetadataTarget target, string output, MetadataInputs inputs, DirectoryPins pins)
    {
        var sameRoot = StringComparer.OrdinalIgnoreCase.Equals(root.Path, destination.Path);
        if (sameRoot && target.RelativePath == output) throw new InventoryPolicyException("Choose a different relative pathname for relocation.");
        var originalDirectory = Parent(target.RelativePath);
        var destinationDirectory = Parent(output);
        var originalAbsolute = ArchivePaths.Resolve(root.Path, originalDirectory);
        var destinationAbsolute = ArchivePaths.Resolve(destination.Path, destinationDirectory);
        if (!Directory.Exists(destinationAbsolute)) throw new InventoryPolicyException("For original-file relocation choose an existing directory inside the destination registered archive.");
        pins.Pin(destinationAbsolute, false);
        using var first = WindowsDirectoryHandles.Open(originalAbsolute);
        using var second = WindowsDirectoryHandles.Open(destinationAbsolute);
        if (WindowsDirectoryHandles.Information(first).Volume != WindowsDirectoryHandles.Information(second).Volume ||
            WindowsArchiveFileSystem.ReadDosPath(second) != destinationAbsolute)
            throw new InventoryPolicyException("Relocation requires the same NTFS volume and the exact existing destination folder spelling.");
        var stamps = new[] { inputs.Image }.Concat(inputs.Companions.Select(c => c.Stamp!)).ToArray();
        foreach (var stamp in stamps) ValidateReplacementProfile(root, stamp);
        CheckRelocationCompanions(root, target.RelativePath, stamps.Select(s => s.Path));
        CheckRelocationCompanions(destination, output, sameRoot ? stamps.Select(s => s.Path) : []);
        return new(RelocationKey(root, target.RelativePath), RelocationKey(destination, output), archives.InspectDirectory(root.Evidence, originalDirectory).Identity,
            archives.InspectDirectory(destination.Evidence, destinationDirectory).Identity);
    }

    private string RelocationKey(OperationRoot root, string relative)
    {
        var directory = "";
        foreach (var part in relative.Split('/'))
        {
            if (archives.InspectDirectory(root.Evidence, directory).CaseSensitive)
                throw new InventoryPolicyException("Original-file relocation is restricted to case-insensitive directory trees.");
            directory = ArchivePaths.Append(directory, part);
        }
        return relative.ToUpperInvariant();
    }

    private static void CheckRelocationCompanions(OperationRoot root, string image, IEnumerable<string> allowed)
    {
        var allowedPaths = allowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parent = Parent(image);
        var name = Name(image);
        var stem = Path.GetFileNameWithoutExtension(name);
        foreach (var entry in Directory.EnumerateFileSystemEntries(ArchivePaths.Resolve(root.Path, parent)))
        {
            var candidate = Path.GetFileName(entry);
            if (allowedPaths.Contains(ArchivePaths.Append(parent, candidate))) continue;
            var candidateStem = Path.GetFileNameWithoutExtension(candidate);
            if (candidate.Equals(name + ".xmp", StringComparison.OrdinalIgnoreCase) ||
                candidateStem.Equals(stem, StringComparison.OrdinalIgnoreCase) &&
                (Path.GetExtension(candidate).Equals(".xmp", StringComparison.OrdinalIgnoreCase) ||
                 CandidateFormats.Recognize(new("", ""), candidate, new(candidate, 0, null, DateTimeOffset.UnixEpoch, FileAttributes.Normal)) is not null))
                throw new InventoryPolicyException("An existing photograph or companion would make the new name ambiguous.");
        }
    }

    private static bool ExactFile(string path)
    {
        if (!File.Exists(path)) return false;
        return Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            .Any(entry => Path.GetFileName(entry) == Path.GetFileName(path));
    }

    private void VerifyMutationRoots(ArchiveOperationPlan plan, DirectoryPins pins)
    {
        CheckRoot(plan.Original); CheckRoot(plan.Backup); CheckRoot(plan.Destination); ExternalRoot(plan.Backup);
        pins.Pin(ArchivePaths.Resolve(plan.Original.Path, Parent(plan.Files[0].Source.Path)), false);
        pins.Pin(plan.Backup.Path, false);
        if (plan.Relocation is { } relocation)
        {
            var destination = Parent(plan.Files[0].Destination!);
            pins.Pin(ArchivePaths.Resolve(plan.Destination.Path, destination), false);
            if (archives.InspectDirectory(plan.Original.Evidence, Parent(plan.Files[0].Source.Path)).Identity != relocation.OriginalDirectory ||
                archives.InspectDirectory(plan.Destination.Evidence, destination).Identity != relocation.DestinationDirectory ||
                RelocationKey(plan.Original, plan.Files[0].Source.Path) != relocation.OriginalKey ||
                RelocationKey(plan.Destination, plan.Files[0].Destination!) != relocation.DestinationKey)
                throw new InventoryPolicyException("A planned relocation directory has changed.");
        }
        CheckRoot(plan.Original); CheckRoot(plan.Backup); CheckRoot(plan.Destination);
    }

    private void PublishMutationBackups(ArchiveOperationPlan plan, CancellationToken token, Action<int>? progress, Action<ArchiveOperationBoundary, int>? checkpoint)
    {
        foreach (var step in store.OperationSteps(plan.Id).Where(s => s.Role == "backup"))
        {
            token.ThrowIfCancellationRequested();
            var absolute = ArchivePaths.Resolve(plan.Backup.Path, step.Destination);
            using var pins = new DirectoryPins(); pins.Pin(ArchivePaths.Resolve(plan.Backup.Path, Parent(step.Destination)), true);
            if (!VerifiedOutput(plan.Backup, step, token))
            {
                if (step.Complete || Exists(absolute)) throw new InventoryPolicyException("A planned independent backup is missing, changed or occupied.");
                var stage = PrepareStage(plan, plan.Backup, step, token, checkpoint);
                var stageAbsolute = ArchivePaths.Resolve(plan.Backup.Path, stage);
                using var handle = WindowsDirectoryHandles.OpenForPublication(stageAbsolute);
                var info = WindowsDirectoryHandles.Information(handle);
                var identity = WindowsDirectoryHandles.Identity(handle, info);
                using var read = new FileStream(handle, FileAccess.Read);
                if (identity.Length == 0 || ((FileAttributes)info.Attributes & (Unsafe | FileAttributes.Directory)) != 0 || Hash(read, token) != step.Digest || WindowsArchiveFileSystem.ReadDosPath(handle) != stageAbsolute)
                    throw new InventoryPolicyException("Backup staging verification failed.");
                store.JournalReady(plan.Id, step.Index, identity);
                checkpoint?.Invoke(ArchiveOperationBoundary.StageReady, step.Index);
                store.PublishOperationFile(plan, () => WindowsDirectoryHandles.PublishNewFile(handle, absolute));
                checkpoint?.Invoke(ArchiveOperationBoundary.FileRenamed, step.Index);
            }
            if (!VerifiedOutput(plan.Backup, store.OperationSteps(plan.Id)[step.Index], token)) throw new InventoryPolicyException("Independent backup verification failed.");
            store.JournalVerified(plan.Id, step.Index); progress?.Invoke(step.Index + 1);
        }
    }

    private List<FileStream> PinMutationBackups(ArchiveOperationPlan plan, CancellationToken token)
    {
        var pins = new List<FileStream>();
        try
        {
            foreach (var step in store.OperationSteps(plan.Id).Where(s => s.Role == "backup"))
            {
                var path = ArchivePaths.Resolve(plan.Backup.Path, step.Destination);
                if (!step.Complete || !VerifiedOutput(plan.Backup, step, token)) throw new InventoryPolicyException("Every independent backup must be verified before original-file changes.");
                var handle = WindowsDirectoryHandles.OpenRead(path);
                var read = new FileStream(handle, FileAccess.Read); pins.Add(read);
                if (WindowsDirectoryHandles.Identity(handle, WindowsDirectoryHandles.Information(handle)) != step.StagingIdentity || Hash(read, token) != step.Digest)
                    throw new InventoryPolicyException("Independent backup changed before original-file changes.");
                read.Position = 0;
            }
            return pins;
        }
        catch { foreach (var pin in pins) pin.Dispose(); throw; }
    }

    private void ExecuteMutation(ArchiveOperationRecord record, CancellationToken token, Action<int>? progress, Action<ArchiveOperationBoundary, int>? checkpoint)
    {
        var plan = record.Plan;
        store.BeginMutation(plan, false);
        try
        {
            using var directories = new DirectoryPins(); VerifyMutationRoots(plan, directories);
            PublishMutationBackups(plan, token, progress, checkpoint);
            RunOriginalMutation(plan, false, token, progress, checkpoint);
        }
        catch (Exception error)
        {
            store.ChangeOperation(plan.Id, ArchiveOperationState.Attention,
                error is InventoryPolicyException ? error.Message : "Original-file operation interrupted; inspect the verified backup and resume or restore.", ArchiveOperationState.Running);
            throw;
        }
    }

    public void RestoreOriginal(Guid operation, CancellationToken token = default, Action<ArchiveOperationBoundary, int>? checkpoint = null)
    {
        using var workspace = new DirectoryPins(); workspace.Pin(store.WorkspacePath, false);
        var lockPath = Path.Combine(store.WorkspacePath, "archive-operation.lock");
        if (Exists(lockPath) && (File.GetAttributes(lockPath) & Unsafe) != 0) throw new InventoryPolicyException("Unsafe operation lock path.");
        using var executionLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var record = store.ReadOperation(operation);
        if (record.State == ArchiveOperationState.RolledBack) return;
        if (record.Plan.Kind is not (ArchiveOperationKind.EmbeddedJpegReplace or ArchiveOperationKind.Relocate)) throw new InventoryPolicyException("Select an original-file operation for restoration.");
        store.BeginMutation(record.Plan, true);
        try
        {
            using var directories = new DirectoryPins(); VerifyMutationRoots(record.Plan, directories);
            RunOriginalMutation(record.Plan, true, token, null, checkpoint);
        }
        catch (Exception error)
        {
            store.ChangeOperation(operation, ArchiveOperationState.Restoring,
                error is InventoryPolicyException ? error.Message : "Restoration interrupted; inspect the verified backup and resume restoration.", ArchiveOperationState.Restoring);
            throw;
        }
    }

    private void RunOriginalMutation(ArchiveOperationPlan plan, bool restore, CancellationToken token, Action<int>? progress, Action<ArchiveOperationBoundary, int>? checkpoint)
    {
        using var backupDirectories = new DirectoryPins();
        foreach (var step in store.OperationSteps(plan.Id).Where(s => s.Role == "backup"))
            backupDirectories.Pin(ArchivePaths.Resolve(plan.Backup.Path, Parent(step.Destination)), false);
        var backups = PinMutationBackups(plan, token);
        try
        {
            if (plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace) UpdateOriginalPacket(plan, backups[0], restore, token, checkpoint);
            else RelocateFiles(plan, restore, token, checkpoint);
            var path = restore || plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace ? plan.Files[0].Source.Path : plan.Files[0].Destination!;
            var finalRoot = !restore && plan.Kind == ArchiveOperationKind.Relocate ? plan.Destination : plan.Original;
            var (_, prior) = store.OperationTarget(plan.Photograph);
            var target = prior with { RelativePath = path, FileName = Name(path) };
            var current = new WindowsMetadataFiles(archives).Observe(finalRoot.Evidence, target);
            var expectedPaths = plan.Files.Skip(1).Select(f => restore ? f.Source.Path : f.Destination!).ToArray();
            if (current.Companions.Any(c => c.Binding is CompanionBinding.Ambiguous or CompanionBinding.Unsafe) || !current.Companions.Select(c => c.Path).SequenceEqual(expectedPaths))
                throw new InventoryPolicyException("Unexpected companion binding after original-file operation. Inspect and recover the saved plan.");
            var finalPins = new List<IDisposable>();
            try
            {
                foreach (var file in plan.Files)
                {
                    var relative = restore || plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace ? file.Source.Path : file.Destination!;
                    var stamp = relative == path ? current.Image : current.Companions.Single(c => c.Path == relative).Stamp!;
                    finalPins.Add(new WindowsMetadataFiles(archives).Pin(finalRoot.Evidence, stamp));
                    var digest = !restore && plan.Kind == ArchiveOperationKind.EmbeddedJpegReplace ? plan.EmbeddedJpeg!.OutputDigest : file.Digest;
                    if (stamp.Identity != file.Source.Identity || HashFile(ArchivePaths.Resolve(finalRoot.Path, relative), token) != digest)
                        throw new InventoryPolicyException("Original-file final identity or content verification failed.");
                }
                store.FinishMutation(plan, restore, current.Image);
            }
            finally { foreach (var pin in finalPins) pin.Dispose(); }
            progress?.Invoke(store.OperationSteps(plan.Id).Count);
        }
        finally { foreach (var backup in backups) backup.Dispose(); }
    }

    private void UpdateOriginalPacket(ArchiveOperationPlan plan, FileStream backup, bool restore, CancellationToken token, Action<ArchiveOperationBoundary, int>? checkpoint)
    {
        if (plan.Files.Count != 1 || plan.EmbeddedJpeg is null) throw new InventoryPolicyException("Unsupported original JPEG plan.");
        var file = plan.Files[0]; var absolute = ArchivePaths.Resolve(plan.Original.Path, file.Source.Path);
        var step = store.OperationSteps(plan.Id).Single(s => s.Role == "replace-image");
        var intent = store.OperationSteps(plan.Id).Single(s => s.Role == "write-intent");
        var oldBytes = JpegEmbeddedXmp.ReadSource(backup, token);
        var newBytes = JpegEmbeddedXmp.Apply(oldBytes, plan.EmbeddedJpeg.Packet, token);
        if (Convert.ToHexString(SHA256.HashData(oldBytes)) != file.Digest || Convert.ToHexString(SHA256.HashData(newBytes)) != step.Digest)
            throw new InventoryPolicyException("Approved original and replacement bytes cannot be reconstructed from the verified backup.");
        var (_, target) = store.OperationTarget(plan.Photograph);
        if (new WindowsMetadataFiles(archives).Observe(plan.Original.Evidence, target).Companions.Count != 0)
            throw new InventoryPolicyException("A companion appeared. Original-file publication requires a JPEG without companions.");
        if (!restore && step.StagingIdentity is null)
        {
            var stage = PrepareStage(plan, plan.Original, step, token, checkpoint);
            var stagePath = ArchivePaths.Resolve(plan.Original.Path, stage);
            var identity = FileIdentity(stagePath);
            if (HashFile(stagePath, token) != step.Digest) throw new InventoryPolicyException("Same-volume JPEG stage verification failed.");
            store.JournalReady(plan.Id, step.Index, identity);
            checkpoint?.Invoke(ArchiveOperationBoundary.StageReady, step.Index);
            step = store.OperationSteps(plan.Id)[step.Index];
        }
        using var stageRead = restore ? null : OpenMutationStage(plan, step, token);
        using var handle = WindowsDirectoryHandles.OpenForPacketUpdate(absolute);
        var stamp = MutationStamp(handle, absolute, file.Source.Path);
        if (stamp.Identity != file.Source.Identity || stamp.Size != file.Source.Size || stamp.CreatedTicks != file.Source.CreatedTicks || stamp.Attributes != file.Source.Attributes)
            throw new InventoryPolicyException("Original identity or file properties changed.");
        using var original = new FileStream(handle, FileAccess.ReadWrite);
        var current = JpegEmbeddedXmp.ReadSource(original, token);
        var desired = restore ? oldBytes : newBytes;
        // The same NTFS object is retained. Only bytes that differ in the qualified same-length packet are written.
        // A torn packet can be resumed only when every byte is one of the two independently verified versions.
        if (current.Length != oldBytes.Length)
            throw new InventoryPolicyException("The original contains unexpected external changes; preserve the file and inspect the backup.");
        for (var index = 0; index < current.Length; index++)
            if (current[index] != oldBytes[index] && current[index] != newBytes[index])
                throw new InventoryPolicyException("The original contains unexpected external changes; preserve the file and inspect the backup.");
        if (!intent.Complete)
        {
            if (!current.AsSpan().SequenceEqual(oldBytes) || stamp != file.Source)
                throw new InventoryPolicyException("The original changed before the journalled write intent.");
            if (!restore)
            {
                store.RecordPacketIntent(plan, intent);
                checkpoint?.Invoke(ArchiveOperationBoundary.OriginalWriteIntent, step.Index);
            }
        }
        if (restore)
        {
            var restoration = store.RestorationEvidence(plan.Id);
            if (!restoration.WriteStarted)
            {
                if (restoration.Completed && (!current.AsSpan().SequenceEqual(newBytes) || stamp.ModifiedTicks != target.ModifiedAt.UtcTicks ||
                    stamp.CreatedTicks != target.CreatedAt?.UtcTicks || stamp.Attributes != target.Attributes))
                    throw new InventoryPolicyException("The completed original publication changed before restoration. Preserve the current file and review the saved backup.");
                store.RecordRestorationIntent(plan);
            }
        }
        if (!current.AsSpan().SequenceEqual(desired))
        {
            var first = 0; while (current[first] == desired[first]) first++;
            var last = current.Length - 1; while (current[last] == desired[last]) last--;
            store.MutateOriginal(plan, restore, () =>
            {
                token.ThrowIfCancellationRequested();
                original.Position = first;
                original.Write(desired, first, last - first + 1); original.Flush(true);
            });
            checkpoint?.Invoke(ArchiveOperationBoundary.OriginalWritten, step.Index);
        }
        original.Position = 0;
        if (Hash(original, token) != (restore ? file.Digest : step.Digest)) throw new InventoryPolicyException("Original JPEG post-write verification failed.");
        if (!restore) store.JournalVerified(plan.Id, step.Index);
    }

    private static FileStream OpenMutationStage(ArchiveOperationPlan plan, ArchiveOperationStep step, CancellationToken token)
    {
        if (step.StagingIdentity is null || step.StagingPath is null) throw new InventoryPolicyException("No verified replacement stage is recorded.");
        var staged = ArchivePaths.Resolve(plan.Original.Path, step.StagingPath);
        var read = OpenVerifiedRead(staged);
        try
        {
            if (FileIdentity(staged) != step.StagingIdentity || Hash(read, token) != step.Digest)
                throw new InventoryPolicyException("The verified replacement stage is missing or changed.");
            return read;
        }
        catch { read.Dispose(); throw; }
    }

    private void RelocateFiles(ArchiveOperationPlan plan, bool restore, CancellationToken token, Action<ArchiveOperationBoundary, int>? checkpoint)
    {
        if (plan.Relocation is null) throw new InventoryPolicyException("Unsupported original relocation plan.");
        var steps = store.OperationSteps(plan.Id).Where(s => s.Role == "relocate").ToArray();
        var allowed = plan.Files.SelectMany(f => new[] { f.Source.Path, f.Destination! });
        var crossSource = plan.Relocation.DestinationSource is not null;
        CheckRelocationCompanions(plan.Original, plan.Files[0].Source.Path, crossSource ? plan.Files.Select(f => f.Source.Path) : allowed);
        CheckRelocationCompanions(plan.Destination, plan.Files[0].Destination!, crossSource ? plan.Files.Select(f => f.Destination!) : allowed);
        var opened = new List<(ArchiveOperationStep Step, OperationFile File, FileStream Stream, string Current, string Desired, string Temp, string Temporary, bool CaseOnly)>();
        try
        {
            // Fence the whole image/companion set before moving the first member.
            foreach (var step in steps)
            {
                token.ThrowIfCancellationRequested();
                var file = plan.Files[step.Index - plan.Files.Count];
                var old = ArchivePaths.Resolve(plan.Original.Path, file.Source.Path);
                var destination = ArchivePaths.Resolve(plan.Destination.Path, step.Destination);
                var caseOnly = old != destination && old.Equals(destination, StringComparison.OrdinalIgnoreCase);
                var temporary = ArchivePaths.Append(Parent(file.Source.Path), ".photoarchive-" + plan.Id.ToString("N") + "-" + step.Index + ".move");
                var temp = ArchivePaths.Resolve(plan.Original.Path, temporary);
                var desired = restore ? old : destination;
                var candidates = new[] { old, destination, temp }.Distinct(StringComparer.Ordinal).ToArray();
                if (candidates.Any(Directory.Exists)) throw new InventoryPolicyException("A relocation pathname is occupied by a directory.");
                var locations = candidates.Where(ExactFile).ToArray();
                if (locations.Length != 1) throw new InventoryPolicyException("Relocation source, destination or temporary pathname is missing or colliding.");
                var current = locations[0];
                if (current != old && step.StagingIdentity != file.Source.Identity) throw new InventoryPolicyException("An unexpected relocation destination exists.");
                var handle = WindowsDirectoryHandles.OpenForRelocation(current);
                var stream = new FileStream(handle, FileAccess.Read);
                opened.Add((step, file, stream, current, desired, temp, temporary, caseOnly));
                var stamp = MutationStamp(handle, current, file.Source.Path);
                if (stamp != file.Source || Hash(stream, token) != file.Digest) throw new InventoryPolicyException("Relocation identity, stamp or bytes changed.");
            }
            foreach (var item in opened)
            {
                token.ThrowIfCancellationRequested();
                var handle = item.Stream.SafeFileHandle;
                if (!restore && item.Step.StagingIdentity is null)
                {
                    store.JournalStage(plan.Id, item.Step.Index, item.CaseOnly ? item.Temporary : item.File.Source.Path);
                    store.JournalReady(plan.Id, item.Step.Index, item.File.Source.Identity);
                    checkpoint?.Invoke(ArchiveOperationBoundary.StageReady, item.Step.Index);
                }
                if (item.Current != item.Desired)
                {
                    if (restore && item.Step.StagingIdentity != item.File.Source.Identity) throw new InventoryPolicyException("The relocation was not journalled.");
                    if (item.CaseOnly && item.Current != item.Temp)
                    {
                        store.MutateOriginal(plan, restore, () => RenameRelocationFile(handle, item.Temp, item.File.Source));
                        checkpoint?.Invoke(ArchiveOperationBoundary.FileRenamed, item.Step.Index);
                    }
                    store.MutateOriginal(plan, restore, () => RenameRelocationFile(handle, item.Desired, item.File.Source));
                    checkpoint?.Invoke(ArchiveOperationBoundary.FileRenamed, item.Step.Index);
                }
                item.Stream.Position = 0;
                if (WindowsArchiveFileSystem.ReadDosPath(handle) != item.Desired || Hash(item.Stream, token) != item.File.Digest)
                    throw new InventoryPolicyException("Renamed file verification failed.");
                if (!restore) store.JournalVerified(plan.Id, item.Step.Index);
            }
        }
        finally { foreach (var item in opened) item.Stream.Dispose(); }
    }

    private static void RenameRelocationFile(SafeFileHandle handle, string destination, FileStamp source)
    {
        WindowsDirectoryHandles.PublishNewFile(handle, destination);
        // NTFS filename tunnelling can transfer the creation timestamp of a recently removed destination.
        // Restore the reviewed creation time on the same pinned file immediately after the rename.
        var stamp = MutationStamp(handle, destination, source.Path);
        if (stamp.CreatedTicks != source.CreatedTicks && source.CreatedTicks is long created)
            WindowsDirectoryHandles.RestoreCreationTime(handle, new DateTime(created, DateTimeKind.Utc).ToFileTimeUtc());
        if (MutationStamp(handle, destination, source.Path) != source)
            throw new InventoryPolicyException("The renamed file's verified identity or file properties changed.");
    }
}
