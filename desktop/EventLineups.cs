using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    private sealed record EventPool(string Type,DateTime Start,DateTime End,EventUnit[] Units);
    private static readonly Lazy<Dictionary<string,EventPool[]>> EventPools=new(ReadEventPools);

    private static string? UnitKind(string game,string type,int item)=>(game,type) switch
    {
        ("hk4e","301" or "400") or ("hkrpg","11" or "21")=>"角色",
        ("hk4e","302")=>"武器",
        ("hk4e","500")=>item>=10000000?"角色":"武器",
        ("hkrpg","12" or "22")=>"光锥",
        ("nap","2" or "102")=>"代理人",
        ("nap","3" or "103")=>"音擎",
        _=>null
    };

    // This catalogue contains public schedules only. A host without the
    // embedded resource can still display the original announcements.
    private static Dictionary<string,EventPool[]> ReadEventPools()
    {
        Dictionary<string,EventPool[]> result=new(StringComparer.Ordinal);
        try
        {
            using var stream=typeof(PublicContent).Assembly.GetManifestResourceStream("app.banners");
            if(stream==null)return result;
            using var doc=JsonDocument.Parse(stream);
            foreach(var key in new[]{"hk4e","hkrpg","nap"})
            {
                var game=doc.RootElement.At(key);
                var items=game.At("items");
                List<EventPool> pools=[];
                foreach(var banner in game.ArrayOf("banners"))
                {
                    string type=banner.Str("type");
                    if(Date(banner.Str("begin"),false) is not DateTime from||
                        Date(banner.Str("end"),true) is not DateTime to||from>=to)continue;
                    List<EventUnit> units=[];
                    foreach(var raw in banner.ArrayOf("ups"))
                    {
                        if(raw.ValueKind!=JsonValueKind.Number||!raw.TryGetInt32(out int signed)||signed is 0 or int.MinValue)continue;
                        int number=Math.Abs(signed); // Reruns use a negative catalogue ID.
                        string id=number.ToString(CultureInfo.InvariantCulture);
                        var entry=items.At(id);
                        if(UnitKind(key,type,number) is not string kind||entry.ValueKind!=JsonValueKind.Array||
                            entry.GetArrayLength()<2||entry[1].ValueKind!=JsonValueKind.String)continue;
                        string name=Plain(entry[1].GetString()!);
                        if(name.Length is >0 and <=128)units.Add(new(id,name,kind,null));
                    }
                    if(units.Count!=0)pools.Add(new(type,from,to,units.ToArray()));
                }
                result[key]=pools.ToArray();
            }
        }
        catch(Exception e) when(e is IOException or JsonException or RegexMatchTimeoutException){return [];}
        return result;
    }

    private static DateTime? EventMoment(string value)=>
        DateTimeOffset.TryParseExact(value,"yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var stamp)?stamp.UtcDateTime.AddHours(8):null;

    private static string UnitName(string name)=>name.Trim().Replace('•','·').Replace('・','·');
    private static readonly Regex WishRewards=new(
        @"(?:(?:5|五)\s*星\s*(?<kind>角色|武器)|祈愿\s*[：:])\s*(?:「(?<name>[^「」]{1,64})」[、\s]*){1,10}",RegexOptions.None,Rx);

    private static IEnumerable<(string Kind,string Name)> AnnouncedUnits(string key,EventInfo row)
    {
        if(key!="hk4e")
        {
            // The website parser retains the names for one specific interval,
            // even when another group in the same article ends on a different day.
            string[] title=row.title.Split(" · ",2);
            if(title.Length==2&&BannerTitle.IsMatch(title[0]))
                foreach(string name in title[1].Split('、'))yield return (key=="nap"?"代理人":"角色",name);
            string kind=key=="nap"?"音擎":"光锥";
            if(row.text.StartsWith(kind+" · ",StringComparison.Ordinal))
                foreach(string name in row.text[(kind.Length+3)..].Split('、'))yield return (kind,name);
            if(row.feed=="banners")yield break;
        }
        var names=key switch{"hk4e"=>WishRewards,"hkrpg"=>WarpNames,_=>SignalNames};
        foreach(string part in new[]{row.title,row.text})
        foreach(Match group in names.Matches(part))
        foreach(Capture value in group.Groups["name"].Captures)
        {
            string name=value.Value.Split(['(','（'],2)[0].Trim();
            if(key=="hk4e")name=name[(UnitName(name).LastIndexOf('·')+1)..];
            string kind=group.Groups["kind"].Value;
            if(key=="hk4e"&&kind==""&&row.title.StartsWith("「神铸赋形」祈愿",StringComparison.Ordinal))kind="武器";
            yield return (kind,name);
        }
    }

    // A date alone cannot identify a banner. Only an explicit pool label may
    // supply unnamed items, and only when both ends of its interval agree.
    private static string? LabelledPool(string key,string title)=>(key,title) switch
    {
        ("hk4e","角色活动祈愿" or "角色活动祈愿Ⅰ")=>"301",
        ("hk4e","角色活动祈愿-2" or "角色活动祈愿Ⅱ")=>"400",
        ("hk4e","武器活动祈愿" or "「神铸赋形」祈愿")=>"302",
        ("hk4e","集录祈愿")=>"500",
        ("hkrpg","角色活动跃迁")=>"11",
        ("hkrpg","光锥活动跃迁")=>"12",
        ("nap","独家频段")=>"2",
        ("nap","音擎频段")=>"3",
        _=>null
    };

    internal static List<EventInfo> WithLineups(string key,IEnumerable<EventInfo> events,
        Func<string,string,string,string,string?>? lookup=null)
    {
        string category=key switch{"hk4e"=>"祈愿","hkrpg"=>"跃迁","nap"=>"调频",_=>""};
        if(category==""||!EventPools.Value.TryGetValue(key,out var pools))return events.ToList();
        EventInfo Map(EventInfo row)
        {
            if(row.outside||row.feed is not ("game" or "banners")||row.category!=category||
                EventMoment(row.start) is not DateTime start||EventMoment(row.end) is not DateTime end||start>=end)return row;
            bool update=start.TimeOfDay==TimeSpan.Zero&&row.startNote?.EndsWith("版本更新后",StringComparison.Ordinal)==true;
            string? type=LabelledPool(key,row.title);
            // The wiki can give the actual opening after the maintenance
            // start on the same day. Only use that overlap for named items.
            var windows=pools.Where(p=>(type==null||type==p.Type)&&p.Start.Date==start.Date&&
                p.Start<end&&start<p.End&&(start>=p.Start||update)).ToArray();
            if(windows.Length==0)return row;
            var candidates=windows.SelectMany(p=>p.Units).DistinctBy(u=>u.item).ToArray();
            EventUnit? Match(string kind,string name)
            {
                var same=candidates.Where(u=>(kind==""||u.category==kind)&&
                    UnitName(name)==UnitName(u.name)).Take(2).ToArray();
                return same.Length==1?same[0]:null;
            }
            EventUnit Art(EventUnit unit)
            {
                if(unit.art!=null||lookup==null)return unit;
                try{return unit with {art=lookup(key,unit.item,unit.name,unit.category)};}
                catch(Exception e) when(e is IOException or InvalidDataException or JsonException){return unit;}
            }
            // Never borrow another group's equipment. An explicit name can
            // still be matched when a notice extends only that group's end.
            var named=AnnouncedUnits(key,row).ToArray();
            var supplied=row.lineup??[];
            var found=named.Length!=0?named.Select(n=>Match(n.Kind,n.Name)).OfType<EventUnit>():
                windows.Where(p=>supplied.Length==0&&type!=null&&(p.Start==start||update)&&p.End==end).SelectMany(p=>p.Units);
            var lineup=found.Concat(supplied)
                .GroupBy(u=>(u.category,UnitName(u.name)))
                .Select(group=>{
                    // The article gives the full list. The wiki can have just
                    // one of its portraits, with different dot punctuation.
                    var unit=group.FirstOrDefault(u=>!string.IsNullOrEmpty(u.art))??group.Last();
                    if(Match(unit.category,unit.name) is not {} match||unit.item!=""&&unit.item!=match.item)return unit;
                    return string.IsNullOrEmpty(unit.art)?Art(match):unit with {item=match.item};
                }).ToArray();
            return lineup.Length==0?row:row with {lineup=lineup};
        }
        return events.Select(Map).ToList();
    }
}
