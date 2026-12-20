using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using SkiaSharp;

namespace PhotoArchive.Desktop;

internal sealed partial class MetadataInspector
{
    private void ConfigureFaces(InventoryRow row,SqliteCatalogue? store)
    {
        FaceSummary.Text="Face evidence is private catalogue data; local-only storage is not encrypted storage. Detection does not identify anyone.";
        if(store is null){FaceSummary.Text+=" Open this photograph from Inventory to inspect face evidence.";return;}
        ReviewIdentity.Click += async (_, _) =>
        {
            long? id = FaceChoices.SelectedItem is DetectedFace face ? store.FacialReference(row.Id, face.Id) : null;
            await new NamedPeopleWindow(store, row.Id, id).ShowDialog(this);
        };
        var cancel=new CancellationTokenSource();Bitmap? photograph=null;Bitmap? crop=null;byte[]? pixels=null;FaceRecord? record=null;var loaded=false;var hasTemporalReview=TemporalReview.IsVisible;
        Opened += async (_, _) =>
        {
            try
            {
                var evidence = await Task.Run(() => (store.ConfirmedPeople(row.Id), store.ReadIdentityDescription(row.Id)), cancel.Token);
                if (cancel.IsCancellationRequested || DataContext is not InspectorView view) return;
                var names = evidence.Item1.Count == 0 ? "No confirmed identities." : string.Join(", ", evidence.Item1.Select(p => p.Name));
                var enriched = evidence.Item2 is { } derived ? $"\n\nContext-enriched description ({(derived.Current ? "current" : "stale — review again")})\n{derived.Description.Text}" : "";
                DataContext = view with { Sections = [..view.Sections, new("Human-confirmed people", names + enriched, true)] };
            }
            catch (OperationCanceledException) { }
            catch (Microsoft.Data.Sqlite.SqliteException) { }
        };
        Opened+=async(_,_)=>{
            try {
                record=await Task.Run(()=>store.ReadFace(row.Id),cancel.Token);
                if(cancel.IsCancellationRequested)return;
                FaceSummary.Text=record is null?"Faces: not processed. Use Process folder -> Detect faces (local AI). No automatic detection is performed.":
                    $"Faces: {record.Result.Status} · {record.Result.Faces.Count} detections · {(record.Current?"current":"stale or incompatible; process explicitly to refresh")}\nDetector: {record.Profile.Model}\n"+
                    "Detection scores are not calibrated probabilities. No faces detected does not prove nobody appears. Private local catalogue; not encrypted by this feature.";
                if(record?.Result.Issue is { } issue)FaceSummary.Text+="\n"+ProcessingFeedback.Explain(issue);
                if(record is null)return;
                if(DataContext is InspectorView view)DataContext=view with {Sections=[..view.Sections,new("Private face-detection provenance",JsonSerializer.Serialize(record,new JsonSerializerOptions {WriteIndented=true}))]};
                FaceChoices.ItemsSource=record.Result.Faces;FaceChoices.IsEnabled=record.Current;
                FaceChoices.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<DetectedFace>((face,_)=>new TextBlock {Text=face is null?"":$"Face {record.Result.Faces.ToList().IndexOf(face)+1} · score {face.Score:F3}",TextWrapping=TextWrapping.Wrap});
                if(FacesTab.IsSelected)await LoadPhotograph();
            }catch(OperationCanceledException){}
            catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or JsonException){FaceSummary.Text="Face evidence unavailable ("+error.GetType().Name+"). Refresh the catalogue and retry.";}
        };
        async Task LoadPhotograph()
        {
            if(loaded||record is null||!record.Current)return;loaded=true;
            try {
                pixels=await Task.Run(()=>{
                    var target=store.FacePreviewTarget(row.Id);if(target.Revision!=record.Revision)throw new ArchiveReadException("FacePreviewChanged");
                    var source=store.Source(target.Source);var files=new WindowsArchiveFileSystem();var probe=InventoryService.Assess(source,files.Probe(source.BoundPath));
                    if(probe.Availability!=SourceAvailability.Available||probe.Evidence is null)throw new ArchiveReadException("FacePreviewUnavailable");
                    using var handle=new WindowsBinaryFiles(files).OpenVisual(probe.Evidence,target.Path);var stamp=handle.Observe();
                    if(stamp.Size!=target.Size||stamp.ModifiedTicks!=target.Modified||stamp.CreatedTicks!=target.Created||stamp.Attributes!=target.Attributes)throw new ArchiveReadException("FacePreviewChanged");
                    var decoder=new SkiaImageDecoder(store.VisualPolicy);var result=new ModelPreprocessor(decoder).Prepare(handle.Decode(decoder,cancel.Token),1024,cancel.Token).Png.ToArray();
                    if(handle.Observe()!=stamp||!handle.StillBound())throw new ArchiveReadException("FacePreviewChanged");return result;
                },cancel.Token);
                if(cancel.IsCancellationRequested)return;using var stream=new MemoryStream(pixels);photograph=new(stream);FacePhotograph.Photograph=photograph;FacePhotograph.Faces=record.Result.Faces;FacePhotograph.InvalidateVisual();
                Avalonia.Automation.AutomationProperties.SetHelpText(FacePhotograph,$"Orientation-corrected preview loaded with {record.Result.Faces.Count} face boxes; select a rectangle or a list item.");
            }catch(OperationCanceledException){}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){FaceSummary.Text+="\nPhotograph preview unavailable or changed; cached evidence remains inspectable.";}
        }
        FacesTab.PropertyChanged+=async(_,change)=>{if(change.Property!=TabItem.IsSelectedProperty)return;TemporalReview.IsVisible=hasTemporalReview&&!FacesTab.IsSelected;if(FacesTab.IsSelected)await LoadPhotograph();};
        FacePhotograph.SelectedFace+=face=>FaceChoices.SelectedItem=face;
        FaceChoices.SelectionChanged+=(_,_)=>{
            if(pixels is null||record?.Current!=true||FaceChoices.SelectedItem is not DetectedFace face)return;
            FacePhotograph.Selected=face.Id;FacePhotograph.InvalidateVisual();crop?.Dispose();crop=null;SelectedFacePreview.Source=null;
            using var full=SKBitmap.Decode(pixels);var left=Math.Clamp((int)(face.X*full.Width),0,full.Width-1);var top=Math.Clamp((int)(face.Y*full.Height),0,full.Height-1);
            var right=Math.Clamp((int)Math.Ceiling((face.X+face.Width)*full.Width),left+1,full.Width);var bottom=Math.Clamp((int)Math.Ceiling((face.Y+face.Height)*full.Height),top+1,full.Height);
            using var part=new SKBitmap(right-left,bottom-top);if(!full.ExtractSubset(part,new SKRectI(left,top,right,bottom)))return;
            using var encoded=part.Encode(SKEncodedImageFormat.Png,100);using var stream=new MemoryStream(encoded.ToArray());crop=new(stream);SelectedFacePreview.Source=crop;
            Avalonia.Automation.AutomationProperties.SetHelpText(SelectedFacePreview,"Temporary face preview loaded; no crop is saved.");
        };
        Closed+=(_,_)=>{cancel.Cancel();FacePhotograph.Photograph=null;SelectedFacePreview.Source=null;photograph?.Dispose();crop?.Dispose();pixels=null;};
    }
}
