using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using Microsoft.Win32;

namespace Lacr;

// The resource loader owns verification and the lifetime of the files. Snapshot
// both faces together. No cache path or font bytes are sent through the bridge.
internal static class Fonts
{
    private sealed record Faces(string? Vf,string? L3);
    private static volatile Faces current=new(null,null);

    private static bool Unreadable(Exception e)=>e is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or ArgumentException or FormatException or InvalidOperationException or
        NotSupportedException or System.Runtime.InteropServices.COMException;

    internal static bool HasCompleteSystemMiSans()
    {
        try { return CompleteMiSans(SystemMiSansFaces()); }
        catch(Exception e) when(Unreadable(e)) { return false; }
    }

    // WPF maps Normal and Regular to 400, and Demibold and Semibold to 600.
    // GetTypefaces can therefore return the same file for two distinct styles.
    // Supplement its results with registered files in actual system font folders.
    internal static IEnumerable<GlyphTypeface> SystemMiSansFaces()
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var system=Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){system};
        foreach(var name in new[]{"MiSans VF","MiSans"})
        foreach(var type in new FontFamily(name).GetTypefaces())
        {
            GlyphTypeface? face;
            try
            {
                if(type.Style!=System.Windows.FontStyles.Normal||!type.TryGetGlyphTypeface(out face)||
                    !face.FamilyNames.Values.Contains(name,StringComparer.OrdinalIgnoreCase)||
                    face.StyleSimulations!=StyleSimulations.None||!face.FontUri.IsFile||face.FontUri.IsUnc||
                    !seen.Add(face.FontUri.LocalPath))continue;
                dirs.Add(Path.GetDirectoryName(face.FontUri.LocalPath)!);
            }
            catch(Exception e) when(Unreadable(e)) { continue; }
            yield return face;
        }
        if(seen.Count==0)yield break;
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
        {
            using var key=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if(key==null)continue;
            foreach(var name in key.GetValueNames())
            {
                if(!name.StartsWith("MiSans ",StringComparison.OrdinalIgnoreCase))continue;
                GlyphTypeface face;
                try
                {
                    if(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)continue;
                    if(Path.GetFileName(path)==path)path=Path.Combine(system,path);
                    if(!Path.IsPathFullyQualified(path)||!dirs.Contains(Path.GetDirectoryName(path)!)||
                        !seen.Add(path)||Path.GetFileName(path).Contains(':')||
                        Path.GetExtension(path).ToLowerInvariant() is not (".ttf" or ".otf")||
                        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
                    face=new GlyphTypeface(new Uri(path));
                }
                catch(Exception e) when(Unreadable(e)) { continue; }
                yield return face;
            }
        }
    }

    internal static bool CompleteMiSans(IEnumerable<GlyphTypeface> faces)
    {
        var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {"Thin","ExtraLight","Light","Normal","Regular","Medium","Demibold","Semibold","Bold","Heavy"};
        foreach(var face in faces)
        {
            try
            {
                bool family(string name)=>face.FamilyNames.Values.Contains(name,StringComparer.OrdinalIgnoreCase);
                if(face.StyleSimulations!=StyleSimulations.None||face.Style!=System.Windows.FontStyles.Normal||
                    !(family("MiSans")||family("MiSans VF")))continue;
                var map=face.CharacterToGlyphMap;
                if(!"中文游戏启动器".All(c=>map.TryGetValue(c,out var glyph)&&glyph>0&&glyph<face.GlyphCount))continue;
                using var stream=face.GetFontStream();
                var coverage=WeightCoverage(stream);
                if(coverage==true)return true;
                if(coverage!=null||!family("MiSans"))continue;
                foreach(var style in face.FaceNames.Values)
                    if(missing.Remove(style))break;
                if(missing.Count==0)return true;
            }
            catch(Exception e) when(Unreadable(e)) { }
        }
        return false;
    }

    // WPF exposes named instances, not the endpoints of a variable weight axis.
    // Read just the OpenType directory and fvar records. Null denotes a static face.
    internal static bool? WeightCoverage(Stream font)
    {
        if(!font.CanSeek||font.Length<12)return false;
        Span<byte> data=stackalloc byte[20];
        font.Position=0; font.ReadExactly(data[..12]);
        if(BinaryPrimitives.ReadUInt32BigEndian(data) is not (0x00010000 or 0x4f54544f))return false;
        int count=BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if(count is <1 or >512||12+count*16>font.Length)return false;
        long start=0,size=0;
        bool outlines=false;
        for(int i=0;i<count;i++)
        {
            font.ReadExactly(data[..16]);
            long offset=BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
            long length=BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
            if(offset+length>font.Length)return false;
            if(data[..4].SequenceEqual("fvar"u8)){start=offset;size=length;}
            if(length>0&&(data[..4].SequenceEqual("gvar"u8)||data[..4].SequenceEqual("CFF2"u8)))outlines=true;
        }
        if(start==0)return outlines?false:null;
        if(!outlines||size<16)return false;
        font.Position=start; font.ReadExactly(data[..16]);
        if(BinaryPrimitives.ReadUInt32BigEndian(data)!=0x00010000)return false;
        int first=BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        int axes=BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
        int stride=BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
        if(first<16||axes is <1 or >64||stride<20||first+axes*stride>size)return false;
        for(int i=0;i<axes;i++)
        {
            font.Position=start+first+i*stride; font.ReadExactly(data);
            if(!data[..4].SequenceEqual("wght"u8))continue;
            int min=BinaryPrimitives.ReadInt32BigEndian(data[4..]);
            int normal=BinaryPrimitives.ReadInt32BigEndian(data[8..]);
            int max=BinaryPrimitives.ReadInt32BigEndian(data[12..]);
            return min>0&&min<=150<<16&&min<=normal&&normal<=max&&max>=700<<16&&max<=1000<<16;
        }
        return false;
    }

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
                "MiSans VF, MiSans, MiSans L3, Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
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
