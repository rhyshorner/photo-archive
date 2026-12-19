using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
namespace PhotoArchive.Desktop;

internal sealed class FaceOverlay : Control
{
    public Bitmap? Photograph {get;set;}
    public IReadOnlyList<DetectedFace> Faces {get;set;}=[];
    public string? Selected {get;set;}
    public event Action<DetectedFace>? SelectedFace;
    private FaceDisplayRect? Frame=>Photograph is not null&&Bounds.Width>0&&Bounds.Height>0?FaceGeometry.Fit(Photograph.PixelSize.Width,Photograph.PixelSize.Height,Bounds.Width,Bounds.Height):null;
    public FaceOverlay(){MinHeight=180;ClipToBounds=true;Avalonia.Automation.AutomationProperties.SetName(this,"Photograph face bounding boxes");}
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer()=>new Avalonia.Automation.Peers.ControlAutomationPeer(this);
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black,new Rect(Bounds.Size));if(Photograph is null||Frame is not { } image)return;
        context.DrawImage(Photograph,new Rect(image.X,image.Y,image.Width,image.Height));
        foreach(var face in Faces){var box=FaceGeometry.Box(face,image);context.DrawRectangle(null,new Pen(face.Id==Selected?Brushes.Yellow:Brushes.LimeGreen,2),new Rect(box.X,box.Y,box.Width,box.Height));}
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);if(Frame is not { } image)return;var p=e.GetPosition(this);
        var face=Faces.Where(f=>{var box=FaceGeometry.Box(f,image);return p.X>=box.X&&p.Y>=box.Y&&p.X<=box.X+box.Width&&p.Y<=box.Y+box.Height;}).OrderBy(f=>f.Width*f.Height).FirstOrDefault();
        if(face is not null)SelectedFace?.Invoke(face);
    }
}
