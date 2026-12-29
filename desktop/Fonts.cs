using System.IO;
using System.Windows.Media;

namespace Lacr;

// The resource loader owns verification and the lifetime of the files. Snapshot
// both faces together. No cache path or font bytes are sent through the bridge.
internal static class Fonts
{
    private sealed record Faces(string? Vf,string? L3);
    private static volatile Faces current=new(null,null);

    internal static void SetVerified(string? vfPath,string? l3Path) =>
        current=new(LocalUri(vfPath),LocalUri(l3Path));

    private static string? LocalUri(string? path)
    {
        if(string.IsNullOrEmpty(path)||!Path.IsPathFullyQualified(path)||
            !Uri.TryCreate(path,UriKind.Absolute,out var uri)||!uri.IsFile||uri.IsUnc||!File.Exists(path))
            return null;
        // A literal comma separates families in WPF, even inside a file URI.
        return uri.AbsoluteUri.Replace(",","%2C");
    }

    internal static FontFamily InterfaceFont
    {
        get
        {
            var faces=current;
            // Use individual verified files, never a cache folder. A full build
            // can also provide either family as a pack resource.
            return new(new Uri("pack://application:,,,/"),
                $"./Fonts/#Inter, {faces.Vf??"./Fonts/"}#MiSans VF, {faces.L3??"./Fonts/"}#MiSans L3, "+
                "MiSans, Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
        }
    }

    // Leave the original descriptors (including L3's unicode-range) in the
    // stylesheet. An unused family makes no HTTP request on a cold start.
    internal static string StyleSheet(string css)
    {
        var faces=current;
        if(faces.Vf==null)css=css.Replace("@font-face{font-family:MiUI;","@font-face{font-family:PendingMiUI;");
        if(faces.L3==null)css=css.Replace("@font-face{font-family:MiRare;","@font-face{font-family:PendingMiRare;");
        return css;
    }

    internal static string RefreshScript
    {
        get
        {
            var faces=current;
            return $$"""
                (()=>{
                  if(location.origin!=='https://lacr.invalid')return;
                  const refresh=()=>{
                    const use=(name,file,ready)=>{
                      const pending='Pending'+name,target=ready?name:pending;
                      for(const face of [...document.fonts]){
                        if(face.family!==name&&face.family!==pending)continue;
                        if(ready&&face.status==='error'){
                          // A failed FontFace cannot be loaded again. Retry only on a new verification.
                          const retry=new FontFace(name,'url("assets/'+file+'")',{
                            display:face.display,weight:face.weight,unicodeRange:face.unicodeRange
                          });
                          if(!document.fonts.delete(face))face.family='Failed'+name;
                          document.fonts.add(retry);
                        }else if(face.family!==target)face.family=target;
                      }
                    };
                    use('MiUI','MiSansVF.ttf',{{(faces.Vf==null?"false":"true")}});
                    use('MiRare','MiSansL3.otf',{{(faces.L3==null?"false":"true")}});
                  };
                  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',refresh,{once:true});
                  else refresh();
                })()
                """;
        }
    }
}
