using System.Security.Cryptography;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public static class SFaceAlignment
{
    // Official OpenCV SFace template, same image-left to image-right ordering as YuNet.
    public const string Identity="sface-similarity112-bilinear-rgb255-eye6-box16-rms8-coverage80-v1";
    private static readonly FacePoint[] Template=[new(38.2946,51.6963),new(73.5318,51.5014),new(56.0252,71.7366),new(41.5493,92.3655),new(70.7299,92.2041)];
    public static FacialInput Prepare(DecodedImage image,DetectedFace face,CancellationToken cancellation=default)
    {
        FaceValidation.Validate(new(FaceStatus.Complete,[face]));
        var width=image.Orientation>=5?image.Height:image.Width;var height=image.Orientation>=5?image.Width:image.Height;
        if(image.Width<1||image.Height<1||image.Rgba.Length!=(long)image.Width*image.Height*4||image.Orientation is <1 or >8)throw new UnsuitableFaceException("FacialImageInvalid");
        if(face.Landmarks.Count!=5||face.Width*width<16||face.Height*height<16)throw new UnsuitableFaceException("FacialLandmarksOrSizeUnsuitable");
        if(face.Landmarks.Any(p=>p.X<face.X-face.Width*.1||p.X>face.X+face.Width*1.1||p.Y<face.Y-face.Height*.1||p.Y>face.Y+face.Height*1.1))throw new UnsuitableFaceException("FacialLandmarkGeometryUnsuitable");
        var points=face.Landmarks.Select(p=>new FacePoint(p.X*width,p.Y*height)).ToArray();
        var ex=points[1].X-points[0].X;var ey=points[1].Y-points[0].Y;var eye=Math.Sqrt(ex*ex+ey*ey);
        if(eye<6||ex/eye<.5)throw new UnsuitableFaceException("FacialEyeGeometryUnsuitable");
        var noseDepth=((points[2].X-points[0].X)*-ey+(points[2].Y-points[0].Y)*ex)/eye;
        var mouthDepth=(((points[3].X+points[4].X)/2-points[0].X)*-ey+((points[3].Y+points[4].Y)/2-points[0].Y)*ex)/eye;
        if(noseDepth<=eye*.05||mouthDepth<=noseDepth||mouthDepth>eye*2.5||points[3].X>=points[4].X)throw new UnsuitableFaceException("FacialLandmarkGeometryUnsuitable");
        var sx=points.Average(p=>p.X);var sy=points.Average(p=>p.Y);var tx=Template.Average(p=>p.X);var ty=Template.Average(p=>p.Y);
        double numeratorA=0,numeratorB=0,denominator=0;
        for(var n=0;n<5;n++){var x=points[n].X-sx;var y=points[n].Y-sy;var u=Template[n].X-tx;var v=Template[n].Y-ty;numeratorA+=x*u+y*v;numeratorB+=x*v-y*u;denominator+=x*x+y*y;}
        if(denominator<1e-12)throw new UnsuitableFaceException("FacialLandmarkGeometryUnsuitable");
        var a=numeratorA/denominator;var b=numeratorB/denominator;var dx=tx-a*sx+b*sy;var dy=ty-b*sx-a*sy;var determinant=a*a+b*b;
        var residual=Math.Sqrt(points.Select((p,n)=>Math.Pow(a*p.X-b*p.Y+dx-Template[n].X,2)+Math.Pow(b*p.X+a*p.Y+dy-Template[n].Y,2)).Average());
        if(!double.IsFinite(residual)||residual>8||determinant<1e-12)throw new UnsuitableFaceException("FacialAlignmentUnsuitable");
        var pixels=new float[3*112*112];var inside=0;
        double Channel(int x,int y,int channel){if(x<0||y<0||x>=width||y>=height)return 0;var(px,py)=CanonicalPixels.SourceCoordinates(image,x,y);var offset=(py*image.Width+px)*4;return (image.Rgba[offset+channel]*image.Rgba[offset+3]+127d*(255-image.Rgba[offset+3]))/255;}
        for(var y=0;y<112;y++){cancellation.ThrowIfCancellationRequested();for(var x=0;x<112;x++){
            var u=x-dx;var v=y-dy;var px=(a*u+b*v)/determinant;var py=(-b*u+a*v)/determinant;
            if(px>=0&&py>=0&&px<=width-1&&py<=height-1)inside++;
            var left=(int)Math.Floor(px);var top=(int)Math.Floor(py);var fx=px-left;var fy=py-top;
            for(var channel=0;channel<3;channel++)pixels[channel*112*112+y*112+x]=(float)((1-fy)*((1-fx)*Channel(left,top,channel)+fx*Channel(left+1,top,channel))+fy*((1-fx)*Channel(left,top+1,channel)+fx*Channel(left+1,top+1,channel)));
        }}
        var coverage=inside/(112d*112);if(coverage<.8)throw new UnsuitableFaceException("FacialCropCoverageUnsuitable");
        return new(pixels,Convert.ToHexStringLower(SHA256.HashData(SemanticVectors.Encode(pixels))),residual,coverage);
    }
}
