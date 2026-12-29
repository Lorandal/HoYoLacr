using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal static class PullExchange
{
    private const int MaxRecords=150000,MaxAccounts=100;
    internal static bool WithinLimits(PullBook[] library)=>
        library.Length<=MaxAccounts&&library.Sum(b=>(long)b.Rows.Length)<=MaxRecords;
    internal const int MaxImportBytes=48*1024*1024;
    internal const string TimeFormat="yyyy-MM-dd HH:mm:ss";
    private static readonly string[] Version4=["4.0","4.1","4.2"];
    private static readonly string[] Languages="zh-cn zh-tw de-de en-us es-es fr-fr id-id it-it ja-jp ko-kr pt-pt ru-ru th-th tr-tr vi-vn".Split(' ');
    private static readonly (string Key,string FolderName)[] Tools=
    [
        ("hk4e","Genshin-Wish-Export"),
        ("hkrpg","StarRailWarpExport"),
        ("nap","ZzzSignalSearchExport"),
        ("beyond","千星奇域祈愿")
    ];
    internal static string[] Formats(string game)=>game switch
    {
        "hk4e"=>["42","41","40","30","22","local"],
        "hkrpg"=>["42","41","40","sr","local"],
        "nap"=>["42","41","40","local"],
        "beyond"=>["42","local"],
        _=>["local"]
    };

    internal static bool IsFolder(string folder)
    {
        for(var d=new DirectoryInfo(folder);d!=null;d=d.Parent)
            if(!d.Exists||d.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }

    private static void RequireStandaloneArchive(string path)
    {
        // Only inspect companion metadata. The parser receives a snapshot of
        // the selected file alone, never a journal or a live database handle.
        foreach(string suffix in new[]{"-wal","-journal"})
        {
            var file=new FileInfo(path+suffix);
            var attributes=file.Attributes;
            if(attributes==(FileAttributes)(-1))continue; // Missing file.
            if((attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0||file.Length!=0)
                throw new InvalidDataException();
        }
    }

    internal static byte[] ReadLocal(string path,int max=MaxImportBytes)
    {
        var file=new FileInfo(path);
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!IsFolder(file.DirectoryName!)
            ||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||file.Length<=0||file.Length>max)
            throw new InvalidDataException("请选择本地磁盘中的有效记录文件。");
        bool archive=Path.GetExtension(path).Equals(".sqlite",StringComparison.OrdinalIgnoreCase);
        if(archive)RequireStandaloneArchive(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>max)throw new InvalidDataException("文件过大。");
        byte[] bytes=new byte[stream.Length];
        try
        {
            stream.ReadExactly(bytes);
            if(archive)RequireStandaloneArchive(path);
            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    // Read only the files explicitly chosen in this dialog. Keep the same validation
    // as a single import, but bound the whole operation and never expose file paths.
    internal sealed record FileReport(int number,string[] keys,int accounts,int rows,int skipped,bool failed,string label,int? bytes);
    private static readonly string[] KnownStems=["UIGF-4.2","UIGF-4.1","UIGF-4.0","UIGF-3.0","UIGF-2.2",
        "SRGF-1.0","LACR","UIGF","SRGF","GIGF","gacha-list"];
    private static string FileLabel(string path)
    {
        // A custom filename may itself be a nickname, account or phone number.
        // Render only canonical constants; never return a fragment of user text.
        string extension=Path.GetExtension(path).ToLowerInvariant();
        if(extension==".sqlite")return "….sqlite";
        if(extension is not (".json" or ".uigf" or ".srgf" or ".gigf"))return "";
        string name=Path.GetFileNameWithoutExtension(path);
        foreach(var prefix in KnownStems)
        {
            if(!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
            if(name.Length==prefix.Length)return prefix+extension;
            if(name[prefix.Length] is '-' or '_' or ' ' or '(' or '.')return prefix+"…"+extension;
        }
        return "…"+extension;
    }
    internal sealed class UnsupportedUigf : IOException { }

    internal static (PullBatch Batch,FileReport[] Reports) ReadSelection(string[] paths,string hint,CancellationToken ct,
        Func<byte[],CancellationToken,PullBatch>? planetArchive=null,bool genshinUigfOnly=false)
    {
        if(genshinUigfOnly&&hint!="hk4e")throw new UnsupportedUigf();
        if(paths.Length is <1 or >100)throw new InvalidDataException();
        var batch=new PullBatch();
        var reports=new List<FileReport>();
        int budget=96*1024*1024;
        foreach(var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            PullBatch file;
            var label=FileLabel(path);
            bool archive=Path.GetExtension(path).Equals(".sqlite",StringComparison.OrdinalIgnoreCase);
            byte[]? bytes=null;
            int? size=null;
            try
            {
                if(genshinUigfOnly&&Path.GetExtension(path).ToLowerInvariant() is not (".json" or ".uigf"))
                    throw new UnsupportedUigf();
                if(archive&&(hint!="hyg"||planetArchive==null))throw new InvalidDataException();
                bytes=ReadLocal(path);
                size=bytes.Length;
                budget-=bytes.Length;
                if(budget<0)throw new InvalidDataException();
                ct.ThrowIfCancellationRequested();
                file=archive?planetArchive!(bytes,ct):Parse(bytes,hint,genshinUigfOnly:genshinUigfOnly);
            }
            catch(Exception e) when(paths.Length>1&&budget>=0&&Rejected(e))
            {
                batch.RejectedFiles++;
                reports.Add(new(reports.Count+1,[],0,0,0,true,label,size));
                continue;
            }
            finally
            {
                if((archive||genshinUigfOnly)&&bytes!=null)CryptographicOperations.ZeroMemory(bytes);
            }
            ct.ThrowIfCancellationRequested();
            // A combined account/record limit is fatal for this selection. Never
            // continue after partially merging a file which exceeded that limit.
            batch.Include(file);
            reports.Add(new(reports.Count+1,file.Games,file.Accounts,file.Count,file.Skipped,false,label,size));
        }
        return (batch,reports.ToArray());
    }

    // Only the explicit tool-import command reaches these locations. Probe
    // exact installation and portable paths, never enumerate the roots.
    private static IEnumerable<string> ToolRoots()
    {
        static string Known(Environment.SpecialFolder id)=>
            Environment.GetFolderPath(id,Environment.SpecialFolderOption.DoNotVerify);
        var app=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string[] roots=[app,Path.GetDirectoryName(app)??"",
            Known(Environment.SpecialFolder.ProgramFiles),Known(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Known(Environment.SpecialFolder.LocalApplicationData),"Programs")];
        foreach(var root in roots.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(root.Length<=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\')continue;
            try
            {
                if(new DriveInfo(root[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))continue;
            }
            catch(Exception e) when(Rejected(e)){continue;}
            yield return root;
        }
    }

    internal static PullBatch Scan(string filter)
    {
        var set=new PullBatch();
        var selected=Tools.Where(t=>filter=="all"||t.Key==filter).ToArray();
        if(selected.Length==0)return set;
        var roots=ToolRoots().ToArray();
        foreach(var (game,name) in selected)
        {
            int remaining=100;
            foreach(var root in roots)
            {
                if(remaining==0)break;
                try
                {
                    var install=Path.Combine(root,name);
                    if(!IsFolder(install))continue;
                    var folder=Path.Combine(install,"userData");
                    if(!IsFolder(folder))continue;
                    foreach(var path in Directory.EnumerateFiles(folder,"gacha-list-*.json").Take(remaining))
                    {
                        remaining--;
                        if(!Regex.IsMatch(Path.GetFileName(path),@"\Agacha-list-[0-9]{7,11}\.json\z"))continue;
                        var id=Path.GetFileNameWithoutExtension(path)[11..];
                        if(!PullCatalog.Official(game,id))continue;
                        try{set.Include(Parse(ReadLocal(path),game,id));}
                        catch(Exception e) when(Rejected(e)){set.RejectedFiles++;}
                    }
                }
                catch(Exception e) when(Rejected(e)){set.RejectedFiles++;}
            }
        }
        return set;
    }

    internal static bool Rejected(Exception e)=>e is JsonException or IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or OverflowException
        or FormatException or NotSupportedException or System.Security.Cryptography.CryptographicException;

    internal static string Field(JsonElement e,string key)
    {
        if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty(key,out var v))return "";
        return Scalar(v);
    }
    private static string Scalar(JsonElement v)=>v.ValueKind switch
    {
        JsonValueKind.String=>v.GetString()?.Trim()??"",
        JsonValueKind.Number=>v.GetRawText(),
        _=>""
    };
    private static bool Numeric(string s,int max=19)=>s.Length>0&&s.Length<=max&&s.All(char.IsAsciiDigit);
    private static bool Safe(string s,int max)=>s.Length<=max&&!s.Any(c=>char.IsControl(c)||c is '\u202e' or '\u202d');
    private static string GameName(string code)=>code=="beyond"?"hk4e_ugc":code;
    internal static bool SupplyRegion(string region)=>region is "android01" or "ios01" or "pc01" or "hun01" or "bh3_cn";

    internal static bool RegionOk(JsonElement obj,string game)
    {
        string region=Field(obj,"region");
        string business=Field(obj,"game_biz");
        if(game=="bh3"&&obj.ValueKind==JsonValueKind.Object&&
            (obj.TryGetProperty("region",out var r)&&r.ValueKind!=JsonValueKind.String||
             obj.TryGetProperty("game_biz",out var b)&&b.ValueKind!=JsonValueKind.String))return false;
        string cn=game=="beyond"?"hk4e":game;
        return (business==""||business==cn+"_cn")&&(region==""||cn switch
        {
            "hk4e"=>region=="cn_gf01",
            "bh3"=>SupplyRegion(region),
            _=>region=="prod_gf_cn"
        });
    }

    private static int Zone(JsonElement header)
    {
        string s=Field(header,"timezone");
        if(s=="")s=Field(header,"region_time_zone");
        if(s=="")return 8;
        if(!int.TryParse(s,CultureInfo.InvariantCulture,out int h)||h< -12||h>14)throw new InvalidDataException();
        return h;
    }

    // Never pass 19-digit record IDs through a double or JavaScript Number.
    private static Pull? Normalize(string game,Pull p,int zone)
    {
        if(!PullCatalog.Supports(game,p.Pool)||(!Numeric(p.Id,32)&&p.Id!="")
           ||!Safe(p.Name,140)||!Safe(p.Category,60)|| (p.Item!=""&&!Numeric(p.Item,32))
           ||(p.Schedule!=""&&!Numeric(p.Schedule,32))||(p.Name==""&&p.Item=="")
           ||(p.Rank!=""&&!Numeric(p.Rank,2))||!Numeric(p.Quantity,6)
           ||!DateTime.TryParseExact(p.Time,TimeFormat,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
           ||time.Year<2016||time.Year>2100)return null;
        if(game is "hyg" or "bh3"&&p.Quantity[0]=='0')
        {
            string count=p.Quantity.TrimStart('0');
            if(count=="")return null;
            p=p with {Quantity=count};
        }
        if(zone!=8)p=p with {Time=time.AddHours(8-zone).ToString(TimeFormat,CultureInfo.InvariantCulture)};
        return PullCatalog.Shared.Complete(game,p);
    }

    internal static Pull? ObjectRow(JsonElement row,string game,string uid,int zone,string region="",string? validatedPool=null)
    {
        if(row.ValueKind!=JsonValueKind.Object||!RegionOk(row,game))return null;
        string Value(string k)=>Field(row,k);
        if(Value("uid") is string check&&check!=""&&check!=uid)return null;
        bool ugc=game=="beyond";
        bool? target=row.TryGetProperty("target",out var t)&&t.ValueKind is JsonValueKind.True or JsonValueKind.False?t.GetBoolean():null;
        if(game=="bh3")
        {
            var server=Value("region");
            if(server!=""&&region!=""&&server!=region||row.TryGetProperty("uid",out _)&&Value("uid")!=uid)return null;
            // Old exports require an explicit flag. Only domestic self-service
            // rows identify the supply menu and can legitimately omit it.
            if(target==null)
            {
                if(t.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))return null;
                if(!row.TryGetProperty("gacha_id",out var menu)||menu.ValueKind!=JsonValueKind.String||!Numeric(menu.GetString()!,10))return null;
                if(!SupplyRegion(region)&&!SupplyRegion(server)&&Value("game_biz")!="bh3_cn")return null;
            }
        }
        string count=Value("count");
        if(game is "hyg" or "bh3"&&count==""&&row.TryGetProperty("count",out _))return null;
        var p=new Pull(Value("id"),Value("time"),validatedPool??Value(ugc?"op_gacha_type":"gacha_type"),Value("rank_type"),
            Value(ugc?"item_name":"name"),Value("item_id"),Value("item_type"),Value(ugc?"schedule_id":"gacha_id"),
            count==""?"1":count,game=="bh3"?target:null);
        return Normalize(game,p,zone);
    }

    // A normal picker accepts multi-game backups. This picker only accepts a
    // Genshin UIGF envelope, even if a different tool's export uses a known UID.
    private static bool GenshinUigf(JsonElement root)
    {
        if(!root.TryGetProperty("info",out var info)||info.ValueKind!=JsonValueKind.Object||
            info.TryGetProperty("srgf_version",out _))return false;
        static string VersionOf(string value)=>value is ['v' or 'V',..]?value[1..]:value;
        bool modern=Version4.Contains(VersionOf(Field(info,"version")));
        bool legacy=VersionOf(Field(info,"uigf_version")) is "2.0" or "2.1" or "2.2" or "2.3" or "3.0";
        string section=modern?"hk4e":"list";
        if(modern==legacy||info.TryGetProperty(modern?"uigf_version":"version",out _)||
            !root.TryGetProperty(section,out var accounts)||accounts.ValueKind!=JsonValueKind.Array)
            return false;
        foreach(var field in root.EnumerateObject())
        {
            if(field.Name=="info"||field.Name==section)continue;
            if(modern&&field.Name is ("hkrpg" or "nap" or "hk4e_ugc")&&
                field.Value.ValueKind==JsonValueKind.Array&&field.Value.GetArrayLength()==0)continue;
            return false;
        }
        return true;
    }

    // Optional ownership fields may be absent, but a malformed field is not
    // evidence that the enclosing UID or game can safely be substituted.
    private static void RequireGenshinOwner(JsonElement node,string uid)
    {
        foreach(var field in node.EnumerateObject())
        {
            bool mismatch=field.Name switch
            {
                "uid"=>Scalar(field.Value)!=uid,
                "region"=>Scalar(field.Value)!="cn_gf01",
                "game_biz"=>Scalar(field.Value)!="hk4e_cn",
                "hk4e" or "hk4e_ugc" or "beyond" or "hkrpg" or "nap" or "hyg" or "bh3" or
                    "srgf_version" or "op_gacha_type"=>true,
                _=>false
            };
            if(mismatch)throw new UnsupportedUigf();
        }
    }

    private static void RequireGenshinDraw(JsonElement row,string uid,Pull? pull)
    {
        // The general backup reader preserves unnumbered rewards. They cannot
        // be deduplicated against a later official Genshin history download.
        if(pull==null||!Numeric(pull.Id)||pull.Id[0]=='0'||
            row.TryGetProperty("count",out var count)&&Scalar(count)!="1")
            throw new UnsupportedUigf();
        RequireGenshinOwner(row,uid);
        if(row.TryGetProperty("uigf_gacha_type",out var pool)&&
            Scalar(pool)!=(pull.Pool=="400"?"301":pull.Pool))throw new UnsupportedUigf();
    }

    internal static PullBatch Parse(ReadOnlyMemory<byte> bytes,string? hint=null,string? expectedId=null,bool genshinUigfOnly=false)
    {
        if(bytes.Span.StartsWith("\uFEFF"u8))bytes=bytes[3..];
        using var json=JsonDocument.Parse(bytes,new(){MaxDepth=24,AllowDuplicateProperties=!genshinUigfOnly});
        var root=json.RootElement;
        var batch=new PullBatch();
        if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
        if(genshinUigfOnly&&(hint!="hk4e"||!GenshinUigf(root)))throw new UnsupportedUigf();
        if(root.TryGetProperty("result",out var result))
        {
            if(result.ValueKind!=JsonValueKind.Array||hint==null||!Tools.Any(t=>t.Key==hint))throw new InvalidDataException();
            string id=Field(root,"uid");
            if(expectedId!=null&&expectedId!=id||!PullCatalog.Official(hint,id)||!RegionOk(root,hint))throw new InvalidDataException();
            foreach(var pair in result.EnumerateArray())
            {
                if(pair.ValueKind!=JsonValueKind.Array||pair.GetArrayLength()!=2||pair[1].ValueKind!=JsonValueKind.Array)
                    throw new InvalidDataException();
                foreach(var entry in pair[1].EnumerateArray())
                {
                    string key=hint;
                    Pull? pull=null;
                    if(hint is "hk4e" or "beyond"&&entry.ValueKind==JsonValueKind.Array&&entry.GetArrayLength()>=6)
                    {
                        string At(int i)=>entry.GetArrayLength()>i?Scalar(entry[i]):"";
                        var type=At(4);if(type=="")type=Scalar(pair[0]);
                        key=PullCatalog.Supports("beyond",type)?"beyond":"hk4e";
                        if(expectedId!=null&&key!=hint)continue;
                        pull=Normalize(key,new(At(5),At(0),type,At(3),At(1),At(7),At(2),At(6)),8);
                    }
                    else if(entry.ValueKind==JsonValueKind.Object)pull=ObjectRow(entry,key,id,8);
                    batch.Add(key,id,Field(root,"lang"),pull);
                }
            }
            return batch;
        }

        if(!root.TryGetProperty("info",out var info)||info.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
        var version=Field(info,"version").TrimStart('v','V');
        var old=Field(info,"uigf_version").TrimStart('v','V');
        var sr=Field(info,"srgf_version").TrimStart('v','V');
        bool local=version=="lacr-1";
        void ReadList(string game,JsonElement account,JsonElement list)
        {
            if(list.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
            var uid=Field(account,"uid");
            if(genshinUigfOnly)
            {
                if(game!="hk4e"||!PullCatalog.Official(game,uid))throw new UnsupportedUigf();
                RequireGenshinOwner(info,uid);
                if(Version4.Contains(version))RequireGenshinOwner(account,uid);
            }
            // Automatic imports bind even an interchange document to the
            // selected tool and file UID. A manually picked backup may span games.
            if(expectedId!=null&&(game!=hint||uid!=expectedId))throw new InvalidDataException();
            var region=Field(account,"region");
            if(game=="bh3")
            {
                var headerRegion=Field(info,"region");
                if(headerRegion!=""&&region!=""&&headerRegion!=region){batch.Skipped+=list.GetArrayLength();return;}
                if(region=="")region=headerRegion;
                if(region==""&&(Field(account,"game_biz")=="bh3_cn"||Field(info,"game_biz")=="bh3_cn"))region="bh3_cn";
            }
            if(!PullCatalog.Official(game,uid)||!RegionOk(info,game)||!RegionOk(account,game)
              ||(game is "bh3" or "hyg"&&(region==""||!local)))
            {batch.Skipped+=list.GetArrayLength();return;}
            int zone=Zone(account);
            var language=Field(account,"lang");
            batch.BeginRewardList();
            foreach(var row in list.EnumerateArray())
            {
                var pull=ObjectRow(row,game,uid,zone,region);
                if(genshinUigfOnly)RequireGenshinDraw(row,uid,pull);
                batch.Add(game,uid,language,pull,region);
            }
        }
        if(local||Version4.Contains(version))
        {
            foreach(var game in PullCatalog.Pools.Keys)
            {
                if(!root.TryGetProperty(GameName(game),out var accounts))continue;
                if(accounts.ValueKind!=JsonValueKind.Array||accounts.GetArrayLength()>100)throw new InvalidDataException();
                foreach(var account in accounts.EnumerateArray())
                {
                    if(account.ValueKind!=JsonValueKind.Object||!account.TryGetProperty("list",out var rows))throw new InvalidDataException();
                    ReadList(game,account,rows);
                }
            }
        }
        else if(root.TryGetProperty("list",out var list))
        {
            string legacy=sr=="1.0"?"hkrpg":old is "2.0" or "2.1" or "2.2" or "2.3" or "3.0"?"hk4e":"";
            if(legacy=="")throw new InvalidDataException();
            ReadList(legacy,info,list);
        }
        else throw new InvalidDataException();
        return batch;
    }

    internal static bool CanExport(string game,string format,Pull p)
    {
        if(format=="local")return true;
        if(!Numeric(p.Id)||game is "hyg" or "bh3"||(!Numeric(p.Item,32)&&format!="22"))return false;
        return game switch
        {
            "nap"=>p.Pool is not ("102" or "103"),
            "hkrpg"=>p.Schedule!=""&&(!(format is "sr" or "40")||p.Pool is not ("21" or "22")),
            "beyond"=>format=="42"&&p.Quantity=="1"&&p.Schedule!=""&&p.Rank!=""&&p.Category!=""&&p.Name!="",
            "hk4e"=>format!="22"||p.Pool!="500"&&p.Name!="",
            _=>false
        };
    }

    private static Dictionary<string,object> ToRow(Pull p,string game,bool local)
    {
        var item=new Dictionary<string,object>{{"id",p.Id},{"time",p.Time},{"item_id",p.Item}};
        bool ugc=game=="beyond";
        item[ugc?"op_gacha_type":"gacha_type"]=p.Pool;
        if(game=="hk4e")item["uigf_gacha_type"]=p.Pool=="400"?"301":p.Pool;
        if(ugc||p.Name!="")item[ugc?"item_name":"name"]=p.Name;
        if(ugc||p.Category!="")item["item_type"]=p.Category;
        if(ugc||p.Rank!="")item["rank_type"]=p.Rank;
        if(ugc||p.Schedule!=""&&(local||game is "hkrpg" or "nap"))item[ugc?"schedule_id":"gacha_id"]=p.Schedule;
        if(!ugc||local)item["count"]=p.Quantity;
        if(local&&p.Target.HasValue)item["target"]=p.Target.Value;
        return item;
    }

    internal static byte[] Export(PullBook[] books,string format)
    {
        if(books.Length==0)throw new InvalidDataException();
        bool legacy=format is "sr" or "30" or "22",local=format=="local";
        if(legacy&&books.Length>1)throw new InvalidDataException();
        var now=DateTimeOffset.UtcNow;
        var info=new Dictionary<string,object>
        {
            ["export_timestamp"]=now.ToUnixTimeSeconds(),["export_app"]="HOYO LACR+",["export_app_version"]=BuildInfo.Version
        };
        var result=new Dictionary<string,object>{{"info",info}};
        int included=0;
        if(!legacy)info["version"]=format switch {"local"=>"lacr-1","40"=>"v4.0","41"=>"v4.1","42"=>"v4.2",_=>throw new InvalidDataException()};
        foreach(var b in books)
        {
            if(!Formats(b.Game).Contains(format))continue;
            var list=b.Rows.Where(p=>CanExport(b.Game,format,p)).Select(p=>ToRow(p,b.Game,local)).ToArray();
            if(list.Length==0)continue;
            included+=list.Length;
            string lang=Languages.Contains(b.Language)?b.Language:"zh-cn";
            if(legacy)
            {
                info["uid"]=b.Uid;info["lang"]=lang;info["region_time_zone"]=8;
                info[format=="sr"?"srgf_version":"uigf_version"]=format switch {"sr"=>"v1.0","30"=>"v3.0",_=>"v2.2"};
                if(format!="sr")info["export_time"]=now.ToOffset(TimeSpan.FromHours(8)).ToString(TimeFormat,CultureInfo.InvariantCulture);
                result["list"]=list;
                continue;
            }
            var account=new Dictionary<string,object>{{"uid",b.Uid},{"timezone",8},{"lang",lang},{"list",list}};
            if(local&&b.Region!="")account["region"]=b.Region;
            var field=GameName(b.Game);
            if(!result.TryGetValue(field,out var group))result[field]=group=new List<object>();
            ((List<object>)group).Add(account);
        }
        if(included==0)throw new InvalidDataException();
        return JsonSerializer.SerializeToUtf8Bytes(result,new JsonSerializerOptions{Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    }

    // Use the same reader as a later restore, including its import ceiling.
    // The dialog may deliberately filter rows for a legacy format. Everything it
    // promised must survive, with the same owner, server and multiplicity.
    internal static string? ExportIssue(PullBook[] selected,string format,ReadOnlyMemory<byte> bytes)
    {
        if(bytes.Length>MaxImportBytes)return "exportLimit";
        bool local=format=="local";
        if(local&&selected.Any(b=>b.Game is "bh3" or "hyg"&&string.IsNullOrEmpty(b.Region)))return "exportRegion";
        const string mismatch="exportMismatch";
        try
        {
            var read=Parse(bytes);
            if(read.Count==0||read.Skipped!=0||read.Duplicates!=0||read.Conflicts!=0||read.Filled!=0)
                return mismatch;
            var actual=read.Books().ToDictionary(b=>(b.Game,b.Uid));
            foreach(var b in selected)
            {
                if(!Formats(b.Game).Contains(format))continue;
                var rows=new Dictionary<Pull,int>();
                foreach(var p in b.Rows)
                {
                    if(!CanExport(b.Game,format,p))continue;
                    var expected=PullCatalog.Shared.Complete(b.Game,p);
                    if(!local&&b.Game=="hk4e")expected=expected with{Schedule=""};
                    rows[expected]=rows.GetValueOrDefault(expected)+1;
                }
                if(rows.Count==0)continue;
                if(!actual.Remove((b.Game,b.Uid),out var restored)||
                    restored.Language!=(Languages.Contains(b.Language)?b.Language:"zh-cn")||
                    local&&restored.Region!=b.Region)return mismatch;
                foreach(var p in restored.Rows)
                {
                    if(!rows.TryGetValue(p,out int n))return mismatch;
                    if(n==1)rows.Remove(p);else rows[p]=n-1;
                }
                if(rows.Count!=0)return mismatch;
            }
            return actual.Count==0?null:mismatch;
        }
        catch(Exception e) when(Rejected(e)){return mismatch;}
    }

    internal sealed class PullBatch
    {
        private readonly Dictionary<(string Game,string Uid),Dictionary<string,Pull>> data=new();
        private readonly Dictionary<(string,string),(string Lang,string Region)> details=new();
        private readonly Dictionary<(string Game,string Uid,string Key),int> occurrences=new();
        // One account may have several localized backup sections. Only keep
        // overrides for cursors whose source language differs from the book.
        private readonly Dictionary<(string Uid,string Key),string> planetLanguages=new();
        internal void BeginRewardList()=>occurrences.Clear();
        internal int Count {get;private set;}
        internal int Skipped,Duplicates,Conflicts,RejectedFiles,Filled;
        internal int Accounts=>data.Count;
        internal string[] Games=>data.Keys.Select(k=>k.Game).Distinct().ToArray();
        // The page reader and the preview must agree on what counts as a
        // duplicate. An imported row with missing fields can still be improved.
        internal static Pull? Combine(Pull before,Pull p,bool sameLanguage=true)
        {
            if(p.Pool!=before.Pool||p.Time!=before.Time||p.Item!=""&&before.Item!=""&&p.Item!=before.Item
                ||p.Quantity!=before.Quantity
                ||p.Schedule!=""&&before.Schedule!=""&&p.Schedule!=before.Schedule
                ||PullCatalog.Supports("bh3",p.Pool)&&(p.Schedule!=before.Schedule
                    ||p.Name!=""&&before.Name!=""&&p.Name!=before.Name
                    ||p.Target.HasValue&&before.Target.HasValue&&p.Target!=before.Target)
                ||p.Rank!=""&&before.Rank!=""&&p.Rank!=before.Rank)return null;
            if(PullCatalog.Supports("hyg",p.Pool))
            {
                // Matching item IDs survive label translations. Without both
                // IDs, never attach an item to a contradictory same-language name.
                if(sameLanguage&&(p.Item==""||before.Item=="")&&
                   (p.Name!=""&&before.Name!=""&&p.Name!=before.Name||
                    p.Category!=""&&before.Category!=""&&p.Category!=before.Category))return null;
            }
            return before with
            {
                Name=before.Name==""?p.Name:before.Name,
                Category=before.Category==""?p.Category:before.Category,
                Rank=before.Rank==""?p.Rank:before.Rank,
                Item=before.Item==""?p.Item:before.Item,
                Schedule=before.Schedule==""?p.Schedule:before.Schedule,
                Target=before.Target??p.Target
            };
        }

        internal void Add(string game,string id,string lang,Pull? p,string region="")
        {
            if(p==null||game=="bh3"&&p.Target==null&&(!SupplyRegion(region)||!Numeric(p.Schedule,10))){Skipped++;return;}
            if(game=="hyg"&&!Languages.Contains(lang))lang="zh-cn";
            if(!data.TryGetValue((game,id),out var rows))
            {
                if(Accounts>=MaxAccounts)throw new InvalidDataException();
                data[(game,id)]=rows=new(StringComparer.Ordinal);
                details[(game,id)]=(Languages.Contains(lang)?lang:"zh-cn",region);
            }
            else if(details[(game,id)].Region is string stored&&stored!=region&&(game is "bh3" or "hyg"||region!=""&&stored!=""))
            {
                // The local book has a single region. Do not attach rows from
                // another official server to it when several backups overlap.
                Conflicts++;
                return;
            }
            string key=p.Id;
            if(key!=""&&(game is "bh3" or "hyg"))
            {
                // Supply menus and Planet activities have independent cursors.
                key=(game=="bh3"?p.Schedule:p.Pool)+"\u001f"+key;
            }
            else if(key=="")
            {
                // Without a stable ID, preserve the frequency of each reward
                // in a single snapshot. A second snapshot starts at occurrence 1.
                // Supply rows can gain their item number and target flag later.
                var reward=game=="bh3"
                    ?string.Join('\u001f',"local",p.Schedule,p.Pool,p.Time,p.Name,p.Name==""?p.Item:"",p.Category,p.Quantity)
                    :string.Join('\u001f',"local",p.Pool,p.Time,p.Name,p.Item,p.Rank,p.Schedule,p.Category,p.Quantity);
                var occurrence=occurrences[(game,id,reward)]=occurrences.GetValueOrDefault((game,id,reward))+1;
                key=reward+"\u001f"+occurrence;
            }
            if(rows.TryGetValue(key,out var before))
            {
                bool sameLanguage=game!="hyg"||planetLanguages.GetValueOrDefault((id,key),details[(game,id)].Lang)==lang;
                var merged=Combine(before,p,sameLanguage);
                if(merged==null)Conflicts++;
                else if(merged==before)Duplicates++;
                else {rows[key]=merged;Filled++;}
                return;
            }
            if(++Count>MaxRecords)throw new InvalidDataException();
            if(game=="hyg"&&p.Id!=""&&lang!=details[(game,id)].Lang)planetLanguages[(id,key)]=lang;
            rows[key]=p;
        }

        internal void Include(PullBatch batch)
        {
            if(Count+batch.Count>MaxRecords)throw new InvalidDataException();
            Merge(batch.Books());
            Skipped+=batch.Skipped;Duplicates+=batch.Duplicates;Conflicts+=batch.Conflicts;RejectedFiles+=batch.RejectedFiles;
        }

        internal void Merge(IEnumerable<PullBook> books)
        {
            foreach(var book in books)
            {
                BeginRewardList();
                foreach(var p in book.Rows)Add(book.Game,book.Uid,book.Language,p,book.Region);
            }
        }

        internal PullBook[] Books()=>data.Select(kv=>{
            var (g,uid)=kv.Key;
            var (lang,region)=details[kv.Key];
            var ordered=kv.Value.Values.OrderBy(p=>p.Time,StringComparer.Ordinal).ThenBy(p=>p.Id.Length).ThenBy(p=>p.Id,StringComparer.Ordinal).ToArray();
            return new PullBook(g,uid,lang,ordered,region);
        }).ToArray();
    }
}
