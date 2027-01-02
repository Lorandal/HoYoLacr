using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    // An outfit announcement may have a second timer for its pass or shop.
    // Only the labelled wish table belongs to the picture at the top.
    private static readonly Regex OutfitWishTitle=new(
        @"\A「奇域秘藏[·•][^「」<>]{1,48}」\s*奇偶装扮",RegexOptions.None,Rx);
    private static readonly Regex OutfitWishTable=new(
        @"〓\s*活动颂愿介绍\s*〓\s*颂愿时间\s*[：:]?\s*(?:限定传说[（(]5星[）)]装扮\s*卓越[（(]4星[）)]装扮\s*)?",
        RegexOptions.None,Rx);
    private static readonly Regex OutfitPass=new(
        @"〓\s*(?<name>[^〓<>]{1,32}纪游)\s*〓\s*●?\s*活动时间\s*[：:]?\s*",RegexOptions.None,Rx);

    private bool TryGenshinWish(string title,string content,JsonElement entry,
        Dictionary<string,DateTime> releases,DateTime today,List<EventInfo> events)
    {
        if(!OutfitWishTitle.IsMatch(title)||!content.Contains("活动颂愿介绍",StringComparison.Ordinal))return false;
        var table=OutfitWishTable.Match(content);
        if(table.Success&&!table.NextMatch().Success)Add(table,title,"祈愿",entry.Str("banner"));
        foreach(Match pass in OutfitPass.Matches(content).Take(4))
            Add(pass,pass.Groups["name"].Value.Trim(),"限时活动","");
        return true;

        void Add(Match header,string name,string category,string image)
        {
            int first=header.Index+header.Length;
            int last=content.IndexOf('〓',first);
            var section=content[first..(last<0?content.Length:last)];
            var period=Times.Match(section);
            if(!period.Success||period.Index!=0||period.NextMatch().Success||!Eligible(name))return;
            string? note=null;
            DateTime? start=Date(period.Groups["begin"].Value,false);
            if(period.Groups["version"].Success)
            {
                if(!releases.TryGetValue(period.Groups["version"].Value,out var release))return;
                start=release;
                note=period.Groups["begin"].Value;
            }
            if(start is not {} from||Date(period.Groups["end"].Value,true) is not {} to||!Visible(from,to,today))return;
            string excerpt=section[..Math.Min(section.Length,period.Length+156)];
            if(Exclude.IsMatch(excerpt)||excerpt.Contains("测试"))return;
            if(Image(image))allowed[image]=1;else image="";
            events.Add(new(name,category,Stamp(from),Stamp(to),excerpt,image.Length==0?null:image,startNote:note));
        }
    }
}
