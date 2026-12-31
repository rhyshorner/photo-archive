using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;

namespace PhotoArchive.Desktop;

internal sealed partial class MetadataInspector
{
    private sealed record FaceCandidateView(SimilarFace Candidate,Bitmap? Preview);
    private void ConfigureFacial(InventoryRow row,SqliteCatalogue? store)
    {
        if(store is null){FacialSummary.Text="Embedding catalogue unavailable.";return;}
        var cancel=new CancellationTokenSource();var token=cancel.Token;FacialRecord? record=null;long? selected=null;var sequence=0;var previews=new List<Bitmap>();
        SimilarFaces.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<FaceCandidateView>((view,_)=>new StackPanel {Spacing=3,Children={new Image {Source=view?.Preview,Height=56},new TextBlock {Text=view is null?"":$"{view.Candidate.Name} · score {view.Candidate.Score:F3}",TextWrapping=Avalonia.Media.TextWrapping.Wrap}}});
        Opened+=async(_,_)=>{try{record=await Task.Run(()=>store.ReadFacial(row.Id),token);FacialSummary.Text=record is null?"Facial embeddings: not processed.":$"Facial embeddings: {record.Status} · {(record.Current?"current":"stale/incompatible")}\n{record.Faces.Count(f=>f.Status==FacialStatus.Complete)} available · {record.Faces.Count(f=>f.Status==FacialStatus.Unsuitable)} unsuitable";
            if(record?.Issue is {} issue)FacialSummary.Text+="\n"+ProcessingFeedback.Explain(issue);
            if(record is not null&&DataContext is InspectorView view)DataContext=view with {Sections=[..view.Sections,new("Private facial embedding provenance",JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true}))]};
        }catch(OperationCanceledException){}catch(Exception e)when(e is Microsoft.Data.Sqlite.SqliteException or JsonException){FacialSummary.Text="Embedding evidence could not be read ("+e.GetType().Name+").";}};
        FaceChoices.SelectionChanged+=async(_,_)=>{var request=++sequence;selected=null;FindSimilarFaces.IsEnabled=false;SimilarFaces.ItemsSource=null;InspectSimilarFace.IsEnabled=false;foreach(var p in previews)p.Dispose();previews.Clear();if(FaceChoices.SelectedItem is not DetectedFace face)return;
            try{var id=await Task.Run(()=>store.FacialReference(row.Id,face.Id),token);if(id is null)return;await store.EligibleFaceAsync(id.Value,token);if(request!=sequence)return;selected=id;FindSimilarFaces.IsEnabled=true;}
            catch(OperationCanceledException){}catch(Exception e)when(e is InventoryPolicyException or ArgumentException or Microsoft.Data.Sqlite.SqliteException){if(request==sequence)FacialSummary.Text+="\nSelected face has no current compatible embedding. Process explicitly; unsuitable faces are not compared.";}
        };
        FindSimilarFaces.Click+=async(_,_)=>{
            if(selected is not{} face)return;var request=++sequence;FindSimilarFaces.IsEnabled=false;SimilarFaces.ItemsSource=null;InspectSimilarFace.IsEnabled=false;foreach(var p in previews)p.Dispose();previews.Clear();FacialSummary.Text="Finding similar-face candidates locally...";
            try{var matches=await Task.Run(()=>new FacialSimilarity(store).FindAsync(face,10,cancellation:token),token);var views=new List<FaceCandidateView>();
                foreach(var match in matches.Where(m => !store.SimilarityRejected(face,m.Face))){token.ThrowIfCancellationRequested();Bitmap? preview=null;try{var bytes=await Task.Run(()=>CandidatePreview(store,match,token),token);if(request!=sequence)return;using var stream=new MemoryStream(bytes);preview=new(stream);previews.Add(preview);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or InventoryPolicyException){}
                    views.Add(new(match,preview));}
                if(request!=sequence)return;SimilarFaces.ItemsSource=views;FacialSummary.Text=$"{views.Count} similar-face candidates. Ranked evidence only; identity is unconfirmed.";
            }catch(OperationCanceledException){}catch(Exception e)when(e is ArgumentException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException){FacialSummary.Text="Similarity unavailable: "+e.GetType().Name+". Refresh current compatible embeddings.";}
            finally{if(request==sequence&&!cancel.IsCancellationRequested)FindSimilarFaces.IsEnabled=true;}
        };
        SimilarFaces.SelectionChanged+=(_,_)=>RejectSimilarFace.IsEnabled=InspectSimilarFace.IsEnabled=SimilarFaces.SelectedItem is FaceCandidateView;
        RejectSimilarFace.Click+=async(_,_)=>{if(selected is not {} first || SimilarFaces.SelectedItem is not FaceCandidateView view)return;await Task.Run(()=>store.RejectSimilarity(first,view.Candidate.Face),token);SimilarFaces.ItemsSource=(SimilarFaces.ItemsSource as IEnumerable<FaceCandidateView>)?.Where(v=>v.Candidate.Face!=view.Candidate.Face).ToArray();};
        InspectSimilarFace.Click+=async(_,_)=>{if(SimilarFaces.SelectedItem is not FaceCandidateView view)return;var match=view.Candidate;var metadata=store.ReadMetadata(match.Occurrence);var candidate=new InventoryRow(match.Occurrence,match.Name,match.Folder,match.Source,"","","","",metadata?.Status??MetadataStatus.Pending,"Similar-face candidate; identity unconfirmed");await new MetadataInspector(candidate,metadata,store.ReadDescription(match.Occurrence),store.ReadOcr(match.Occurrence),store.ReadGeography(match.Occurrence),catalogue:store).ShowDialog(this);};
        Closed+=(_,_)=>{sequence++;cancel.Cancel();foreach(var p in previews)p.Dispose();cancel.Dispose();};
    }
    internal static byte[] CandidatePreview(SqliteCatalogue store,SimilarFace match,CancellationToken cancellation)
    {
        var vector=store.EligibleFaceAsync(match.Face,cancellation).GetAwaiter().GetResult();if(vector.Occurrence!=match.Occurrence)throw new InventoryPolicyException("Candidate changed.");
        var evidence=store.ReadFace(match.Occurrence);if(evidence is not{Current:true})throw new InventoryPolicyException("Candidate detections stale.");
        var target=store.FacePreviewTarget(match.Occurrence);var source=store.Source(target.Source);var archives=new WindowsArchiveFileSystem();var probe=InventoryService.Assess(source,archives.Probe(source.BoundPath));if(probe.Availability!=SourceAvailability.Available||probe.Evidence is not{} root)throw new ArchiveReadException("FacePreviewUnavailable");
        var reference=store.CurrentDetection(match.Face)??throw new InventoryPolicyException("Candidate changed.");
        using var handle=new WindowsBinaryFiles(archives).OpenVisual(root,target.Path);var stamp=handle.Observe();if(stamp.Size!=target.Size||stamp.ModifiedTicks!=target.Modified||stamp.CreatedTicks!=target.Created||stamp.Attributes!=target.Attributes||target.Revision!=evidence.Revision)throw new ArchiveReadException("FacePreviewChanged");
        var decoder=SkiaImageDecoder.ForAnalysis(store.VisualPolicy);var image=new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder,cancellation),1024,cancellation).Png.ToArray();if(handle.Observe()!=stamp||!handle.StillBound())throw new ArchiveReadException("FacePreviewChanged");
        using var full=SKBitmap.Decode(image);var left=Math.Clamp((int)(reference.X*full.Width),0,full.Width-1);var top=Math.Clamp((int)(reference.Y*full.Height),0,full.Height-1);var right=Math.Clamp((int)Math.Ceiling((reference.X+reference.Width)*full.Width),left+1,full.Width);var bottom=Math.Clamp((int)Math.Ceiling((reference.Y+reference.Height)*full.Height),top+1,full.Height);
        using var crop=new SKBitmap(right-left,bottom-top);if(!full.ExtractSubset(crop,new(left,top,right,bottom)))throw new ArchiveReadException("FacePreviewUnavailable");using var encoded=crop.Encode(SKEncodedImageFormat.Png,100);if(store.ReadFace(match.Occurrence) is not {Current:true} current||current.Run!=evidence.Run)throw new InventoryPolicyException("Candidate changed.");return encoded.ToArray();
    }
}
