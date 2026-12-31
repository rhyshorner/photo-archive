using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class GeographicMapWindow : Window
{
    public GeographicMapWindow(SqliteCatalogue store,IOfflineReverseGeocoder? geocoder)
    {
        Title="Offline geographic map";Width=1240;Height=860;MinWidth=850;MinHeight=620;
        var map=new GeographicMapCanvas();var status=new TextBlock {Text="Loading local catalogue and basemap…",TextWrapping=TextWrapping.Wrap};var attribution=new TextBlock {Text="Offline coordinate grid",TextWrapping=TextWrapping.Wrap};
        var credits=new SelectableTextBlock {TextWrapping=TextWrapping.Wrap};var creditPanel=new Expander {Header="Offline geographic data attribution",Content=new ScrollViewer {MaxHeight=120,Content=credits}};
        TextBox Field(string label,int width) {var box=new TextBox {PlaceholderText=label,Width=width};Avalonia.Automation.AutomationProperties.SetName(box,label);return box;}
        var folder=Field("Map relative folder",155);var from=Field("Capture from YYYY-MM-DD",160);var through=Field("Capture through YYYY-MM-DD",175);var name=Field("Geographic name",160);
        var source=new ComboBox {Width=170};var places=new ComboBox {Width=200};var evidence=new ComboBox {Width=230,ItemsSource=new[]{"Observed GPS markers","Confirmed place associations (list)","Contextual suggestions (unlocated)","Conflicting evidence (list)","Stale evidence (list)","Insufficient evidence (list)"},SelectedIndex=0};
        Avalonia.Automation.AutomationProperties.SetName(source,"Map source");Avalonia.Automation.AutomationProperties.SetName(places,"Map saved place");Avalonia.Automation.AutomationProperties.SetName(evidence,"Map evidence");
        var recursive=new CheckBox {Content="Include subfolders",IsChecked=false};
        Button Button(string label) => new() {Content=label};
        var apply=Button("Apply map filters");var reset=Button("Reset world");var fit=Button("Fit results");var plus=Button("Zoom in");var minus=Button("Zoom out");
        var next=Button("Next map page");next.IsEnabled=false;var previous=Button("First map page");var inspect=Button("Inspect map photograph");inspect.IsEnabled=false;
        var create=Button("Create place at selected position");create.IsEnabled=false;var edit=Button("Edit selected map place");var browsePlace=Button("Browse selected place photographs");var manage=Button("Manage / archive saved places");
        var list=new ListBox {SelectionMode=SelectionMode.Multiple};Avalonia.Automation.AutomationProperties.SetName(list,"Map photographs");
        var selected=new TextBlock {Text="0 selected",TextWrapping=TextWrapping.Wrap};
        var thumbnails=new MapThumbnails(store);CancellationTokenSource pending=new();CancellationTokenSource preview=new();var lifetime=new CancellationTokenSource();var borders=new CancellationTokenSource();var boundaryGeneration=0;var requests=new SemaphoreSlim(1);var generation=0;var ready=false;var closed=false;long? after=null;
        IReadOnlyList<StorageSource> registered=[];IReadOnlyList<SavedPlace> choices=[];IReadOnlyList<MapCluster> lastClusters=[];GeographicQuery? query=null;GeographicBox? group=null;
        // Templates load only realised rows; two safe decodes at a time, bounded byte cache and per-page cancellation.
        list.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<MapListItem>((item,_)=>{
            var image=new Image {Width=72,Height=60,Stretch=Stretch.Uniform};Bitmap? bitmap=null;var attached=0;
            image.AttachedToVisualTree+=async(_,_)=>{
                if(item is null)return;var token=preview.Token;var own=++attached;
                try {var bytes=await thumbnails.Read(item,token);if(token.IsCancellationRequested||closed||own!=attached)return;using var stream=new MemoryStream(bytes);bitmap=new(stream);image.Source=bitmap;}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException){ToolTip.SetTip(image,"Thumbnail unavailable; cached evidence can still be inspected.");}
            };
            image.DetachedFromVisualTree+=(_,_)=>{attached++;image.Source=null;bitmap?.Dispose();bitmap=null;};
            return new StackPanel {Orientation=Orientation.Horizontal,Spacing=8,Children={image,new TextBlock {MaxWidth=270,TextWrapping=TextWrapping.Wrap,Text=item is null?"":$"{item.Name}\n{item.Path}\n{item.Evidence}"}}};
        });
        static DateOnly? Date(TextBox box)=>string.IsNullOrWhiteSpace(box.Text)?null:DateOnly.ParseExact(box.Text.Trim(),"yyyy-MM-dd",CultureInfo.InvariantCulture);
        async Task Boundaries()
        {
            if(!ready||closed)return;var own=++boundaryGeneration;borders.Cancel();borders=new();var token=borders.Token;var box=map.View.Box;
            try {await Task.Delay(140,token);var found=await Task.Run(()=>store.MapPlaces(box,cancellation:token),token);if(own==boundaryGeneration&&!closed){map.Places=found;map.InvalidateVisual();}}
            catch(OperationCanceledException) { }
            catch(Microsoft.Data.Sqlite.SqliteException){if(!closed)status.Text="Saved-place boundaries unavailable; retry Apply map filters.";}
        }
        async Task Load(bool following=false,bool delay=false)
        {
            if(!ready||closed)return;var own=++generation;pending.Cancel();pending=new();var token=pending.Token;
            preview.Cancel();preview=new();thumbnails.Clear();next.IsEnabled=false;
            try
            {
                if(delay)await Task.Delay(140,token);
                var mode=(MapEvidence)evidence.SelectedIndex;
                var pack=mode==MapEvidence.Observed && string.IsNullOrWhiteSpace(name.Text)?null:await Task.Run(()=>geocoder?.Availability.Identity,token);
                var filter=new MapBrowseFilter(Date(from),Date(through),name.Text?.Trim()??"",places.SelectedIndex>0?choices[places.SelectedIndex-1].Id:null,pack);
                query=new(Box:group??map.View.Box,Source:source.SelectedIndex>0?registered[source.SelectedIndex-1].Id:null,Folder:folder.Text?.Trim()??"",Recursive:recursive.IsChecked==true,After:following?after??0:0,Browse:filter);
                var request=query;
                await requests.WaitAsync(token);
                (IReadOnlyList<MapCluster> clusters,MapListPage? rows,GeographicPage? observed) result;
                try { result=await Task.Run(()=>{
                    var clusters=mode==MapEvidence.Observed?store.MapClusters(request,token):[];
                    var rows=mode==MapEvidence.Observed?null:store.MapUnlocated(request,mode,token);
                    var observed=mode==MapEvidence.Observed?store.SearchGeography(request,token):null;
                    return (clusters,rows,observed);
                },token); } finally { requests.Release(); }
                if(own!=generation||closed)return;
                map.Clusters=lastClusters=result.clusters;map.InvalidateVisual();_ = Boundaries();
                if(result.observed is { } page) {list.ItemsSource=page.Items.Select(p=>new MapListItem(p.Row,p.Occurrence,p.SourceId,p.Name,p.Path,"Observed eligible GPS")).ToArray();after=page.Next;}
                else {list.ItemsSource=result.rows!.Items;after=result.rows.Next;}
                next.IsEnabled=after.HasValue;
                status.Text=mode==MapEvidence.Observed?$"{result.clusters.Sum(x=>x.Count)} observed photographs · {result.clusters.Count} marker groups · page up to 50. Select a cluster to zoom and browse its group.":"Unlocated evidence list: source/folder/date/name/place scope; viewport is not an asserted photograph position.";
                if(filter.Place.HasValue)status.Text+=" Place filter uses current confirmed associations, not automatic membership.";
                if (mode == MapEvidence.Observed && result.clusters.Count == 0)
                    status.Text = "No plottable GPS here. Zoom out or clear filters. In Places, check unsupported references, conflicts and photographs awaiting processing.";
                status.Text += WorkspacePreferences.Active.Mode == ExperienceMode.Simple ? " Blue markers show camera locations; orange circles show your saved places. The map is approximate. Missing locations remain unknown." : " Blue = observed GPS; orange = saved-place boundaries. Up to 256 boundaries. Plate-carree projection; polar/area distortion, not a distance ruler.";
            }
            catch(OperationCanceledException) { }
            catch(Exception error)when(error is ArgumentException or FormatException or OverflowException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException){if(own==generation)status.Text="Map query unavailable. Check relative folder, date range and catalogue evidence. Retry with Apply map filters. ("+error.GetType().Name+")";}
        }
        async Task RefreshPlaces()
        {
            var id=places.SelectedIndex>0&&places.SelectedIndex<=choices.Count?choices[places.SelectedIndex-1].Id:(Guid?)null;
            var term=name.Text?.Trim()??"";choices=await Task.Run(()=>{
                var found=store.MapPlaces(new(-90,-180,90,180),term).ToList();
                if(id.HasValue&&!found.Any(p=>p.Id==id.Value)&&store.ReadPlace(id.Value) is { Archived:false } selected)found.Insert(0,selected);
                return (IReadOnlyList<SavedPlace>)found.Take(256).ToArray();});
            places.ItemsSource=new[]{"All saved places"}.Concat(choices.Select(p=>p.ToString())).ToArray();places.SelectedIndex=id.HasValue?Math.Max(0,choices.ToList().FindIndex(p=>p.Id==id)+1):0;
        }
        apply.Click+=async(_,_)=>{group=null;await RefreshPlaces();await Load();};next.Click+=async(_,_)=>await Load(true);previous.Click+=async(_,_)=>await Load();
        reset.Click+=(_,_)=>{group=null;map.SetView(new());};plus.Click+=(_,_)=>{group=null;map.SetView(map.View.Scale(2));};minus.Click+=(_,_)=>{group=null;map.SetView(map.View.Scale(.5));};
        fit.Click+=(_,_)=>{
            if(lastClusters.Count==0)return;
            group=null;map.SetView(MapView.FitPoints(lastClusters.SelectMany(c=>new[]{new MapCoordinate(c.Box.South,c.Box.West),new MapCoordinate(c.Box.North,c.Box.East)})));
        };
        map.ViewChanged+=()=>{group=null;if(evidence.SelectedIndex==0)_ = Load(delay:true);else _ = Boundaries();};
        map.Selected+=async cluster=>{
            if(cluster.Count>1){map.SetView(MapView.Fit(cluster.Box));group=cluster.Box;await Load();}
            else {group=cluster.Box;await Load();list.SelectedItem=(list.ItemsSource as IEnumerable<MapListItem>)?.FirstOrDefault(p=>p.Occurrence==cluster.Representative);}
        };
        map.PositionChosen+=p=>{create.IsEnabled=true;status.Text=FormattableString.Invariant($"Selected map position {p.Latitude:F6}, {p.Longitude:F6}. Create or edit a place, then explicitly save. No photograph position is assigned.");};
        async Task Edit(bool existing)
        {
            var place=existing&&places.SelectedIndex>0?choices[places.SelectedIndex-1]:null;if(existing&&place is null)return;
            var proposed=map.Position is { } p?new PlaceDefinition(p.Latitude,p.Longitude,place?.Definition.RadiusMetres??100):null;
            var saved=await new SavedPlaceEditor(store,place,null,proposed).ShowDialog<SavedPlace?>(this);
            if(saved is not null){await RefreshPlaces();await Load();status.Text="Place explicitly saved. No photograph matching or membership confirmation was started.";}
        }
        create.Click+=async(_,_)=>await Edit(false);edit.Click+=async(_,_)=>await Edit(true);
        manage.Click+=async(_,_)=>{await new SavedPlacesWindow(store).ShowDialog(this);await RefreshPlaces();await Load();};
        browsePlace.Click+=async(_,_)=>{if(places.SelectedIndex<=0)return;evidence.SelectedIndex=(int)MapEvidence.ConfirmedPlace;await Load();};
        places.SelectionChanged+=(_,_)=>{if(places.SelectedIndex>0&&places.SelectedIndex<=choices.Count){map.ClearPosition();create.IsEnabled=false;var p=choices[places.SelectedIndex-1];map.SetView(MapView.Fit(GeographicMath.RadiusBox(p.Definition.Latitude,p.Definition.Longitude,p.Definition.RadiusMetres)));}};
        list.SelectionChanged+=(_,_)=>{inspect.IsEnabled=list.SelectedItem is MapListItem;selected.Text=$"{list.SelectedItems?.Count??0} selected photograph(s); inspection opens the primary selection.";};
        inspect.Click+=async(_,_)=>{
            if(list.SelectedItem is not MapListItem item)return;
            try {
                var data=await Task.Run(()=>{var pack=geocoder?.Availability.Identity;return (Metadata:store.ReadMetadata(item.Occurrence),Description:store.ReadDescription(item.Occurrence),Ocr:store.ReadOcr(item.Occurrence),Gps:store.ReadGeography(item.Occurrence),Enrichment:store.ReadEnrichment(item.Occurrence,pack),Inference:store.ReadTemporalLocation(item.Occurrence,pack));});
                var row=new InventoryRow(item.Occurrence,item.Name,item.Path,"Map selection","","","","",data.Metadata?.Status??MetadataStatus.Pending,item.Evidence);
                await new MetadataInspector(row,data.Metadata,data.Description,data.Ocr,data.Gps,data.Enrichment,data.Inference,store,()=>geocoder?.Availability.Identity).ShowDialog(this);
            }catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException or IOException){status.Text="Cached inspection unavailable ("+error.GetType().Name+"). Refresh the catalogue and retry.";}
        };
        var filters=new WrapPanel {Orientation=Orientation.Horizontal};foreach(var c in new Control[]{source,folder,recursive,from,through,name,places,evidence,apply}){c.Margin=new Thickness(3);filters.Children.Add(c);}
        var commands=new WrapPanel();foreach(var c in new[]{plus,minus,fit,reset,create,edit,browsePlace,manage}){c.Margin=new Thickness(3);commands.Children.Add(c);}
        var header=new StackPanel {Spacing=4,Children={filters,commands,status,attribution,creditPanel}};
        var side=new Grid {RowDefinitions=new("Auto,*,Auto,Auto"),Margin=new Thickness(8,0,0,0)};side.Children.Add(new TextBlock{Text="Photographs on this page",FontWeight=FontWeight.SemiBold});Grid.SetRow(list,1);side.Children.Add(list);
        var paging=new WrapPanel {Children={previous,next,inspect}};Grid.SetRow(paging,2);side.Children.Add(paging);Grid.SetRow(selected,3);side.Children.Add(selected);
        var body=new Grid {ColumnDefinitions=new("*,360")};body.Children.Add(map);Grid.SetColumn(side,1);body.Children.Add(side);
        var root=new Grid {Margin=new Thickness(12),RowDefinitions=new("Auto,*")};root.Children.Add(header);Grid.SetRow(body,1);root.Children.Add(body);Content = SetupHelp.WithBack(this, root);
        Opened+=async(_,_)=>{
            try {registered=await Task.Run(()=>store.Sources());source.ItemsSource=new[]{"All sources"}.Concat(registered.Select(s=>s.Name)).ToArray();source.SelectedIndex=0;await RefreshPlaces();
                ready=true;_ = Load();
                var baseMap=await Task.Run(()=>geocoder is IOfflineBasemap basemap?basemap.ReadBasemap(lifetime.Token):new MapBasemap([],"Offline coordinate grid; no basemap installed."));
                if(closed)return;map.SetBasemap(baseMap);attribution.Text=baseMap.Attribution;
                credits.Text=await Task.Run(()=>geocoder?.Availability.Attribution??"No geographic pack installed; coordinate grid and private catalogue only.");}
            catch(Exception error)when(error is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or OperationCanceledException){if(!closed){ready=true;attribution.Text="Offline grid; basemap unavailable.";await Load();}}
        };
        Closed+=(_,_)=>{closed=true;++generation;pending.Cancel();preview.Cancel();borders.Cancel();lifetime.Cancel();thumbnails.Clear();};
    }
}
