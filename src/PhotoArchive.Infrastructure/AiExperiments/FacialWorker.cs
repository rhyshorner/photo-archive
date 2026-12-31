using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class FacialWorker(SqliteCatalogue store,WindowsArchiveFileSystem archives,WindowsBinaryFiles files,IFacialProvider? provider) : IFacialWorker
{
    public async Task ProcessAsync(ScanLease lease,CancellationToken cancellation)
    {
        if(provider is null)throw new ArchiveReadException("FacialProviderUnavailable");var decoder=SkiaImageDecoder.ForAnalysis(store.VisualPolicy);
        while(true){
            cancellation.ThrowIfCancellationRequested();var probe=InventoryService.Assess(lease.Source,archives.Probe(lease.Source.BoundPath));if(probe.Availability!=SourceAvailability.Available||probe.Evidence is not{} root){store.Wait(lease,probe.Error??"SourceUnavailable",TimeSpan.FromSeconds(10),probe);return;}
            if(!store.ConfirmOnline(lease,root))return;var(scope,profile,target)=store.NextFacial(lease);if(profile!=provider.Profile)throw new ArchiveReadException("FacialConfigurationChanged");archives.InspectDirectory(root,scope.Folder);if(target is null){store.Finish(lease,false,null);return;}
            var detection=store.ReadFace(target.OccurrenceId);var run=detection?.Run??0;
            if(detection is null||!detection.Current||detection.Profile.Digest!=profile.DetectorDigest||detection.Result.Status is not(FaceStatus.Complete or FaceStatus.NoFaces)){
                if(!store.SaveFacial(lease,target,profile,run,FacialStatus.MissingDetections,[],"FacialDetectionsMissingOrIncompatible",0))return;continue;
            }
            try{
                using var handle=files.OpenVisual(root,target.RelativePath);var stamp=handle.Observe();if(stamp.Size!=target.Size||stamp.ModifiedTicks!=target.ModifiedTicks||stamp.CreatedTicks!=target.CreatedTicks||stamp.Attributes!=target.Attributes)throw new ArchiveReadException("FacialInputChanged",true);
                var results=new List<FacialResult>();var reused=0;var image=detection.Result.Faces.Count>0?handle.Decode(decoder,cancellation):null;
                if(image is not null&&detection.Result.Transform is{} transform&&(transform.Width!=(image.Orientation>=5?image.Height:image.Width)||transform.Height!=(image.Orientation>=5?image.Width:image.Height)))throw new ArchiveReadException("FacialDetectionsChanged",true);
                foreach(var face in detection.Result.Faces){cancellation.ThrowIfCancellationRequested();try{var input=provider.Prepare(image!,face,cancellation);var cached=scope.Force?null:store.ReusableFacial(profile,input.Identity);var vector=cached??await provider.EmbedAsync(input,cancellation).ConfigureAwait(false);FacialSimilarity.ValidateVector(vector,profile.Dimensions);if(cached is not null)reused++;results.Add(new(face.Id,FacialStatus.Complete,input.Identity,null,input.AlignmentError,input.Coverage,vector));}
                    catch(UnsuitableFaceException e){results.Add(new(face.Id,FacialStatus.Unsuitable,"",e.Category));}
                    catch(Exception e)when(e is ArgumentException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException){results.Add(new(face.Id,FacialStatus.Failed,"","FacialOutputOrRuntimeFailure"));}
                }
                if(handle.Observe()!=stamp||!handle.StillBound()||InventoryService.Assess(lease.Source,archives.Probe(lease.Source.BoundPath)).Availability!=SourceAvailability.Available)throw new ArchiveReadException("FacialInputChanged",true);
                var status=results.Count==0?FacialStatus.NoFaces:results.Any(r=>r.Status==FacialStatus.Complete)?FacialStatus.Complete:results.Any(r=>r.Status==FacialStatus.Failed)?FacialStatus.Failed:FacialStatus.Unsuitable;
                if(!store.SaveFacial(lease,target,profile,run,status,results,results.FirstOrDefault(r=>r.Issue is not null)?.Issue,reused))return;
            }catch(DecodeException e){if(!store.SaveFacial(lease,target,profile,run,FacialStatus.Unsupported,[],e.Category,0))return;}
        }
    }
}
