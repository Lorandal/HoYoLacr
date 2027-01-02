using System.IO;
using System.Text.Json;

namespace Lacr;

internal sealed partial class GiftCodes
{
    internal const string RailAssistantUrl="https://starrailassistant.top/api/v1/redeemCodes.json";

    internal static async Task<List<GiftCode>> RailAssistant(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        if(game!="hkrpg")return [];
        string body=await get(RailAssistantUrl,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(body.Length>64*1024)throw new InvalidDataException();
        try
        {
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false});
            var root=doc.RootElement;
            var cn=root.At("cn");
            var stamp=root.At("expiredAt");
            // An empty cn list withdraws the previous batch only inside a valid response.
            // The global array can belong to a different livestream.
            if(cn.ValueKind!=JsonValueKind.Array||cn.GetArrayLength()>32||
                root.EnumerateObject().Any(p=>p.Name is not ("cn" or "global" or "expiredAt"))||
                stamp.ValueKind!=JsonValueKind.String||stamp.GetString() is not {} text||
                !(text.Length==20&&text.EndsWith('Z')||text.Length==25&&text[19] is '+' or '-'&&text[22]==':')||
                !stamp.TryGetDateTimeOffset(out var end))throw new InvalidDataException();

            List<GiftCode> rows=[];
            foreach(var entry in cn.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(entry.ValueKind!=JsonValueKind.String)throw new InvalidDataException();
                rows.Add(new(Feeds.Code(entry.GetString()),"StarRailAssistant",end,uncertain:true));
            }
            return DistinctCodes(rows,now,retainEnds);
        }
        catch(JsonException ex){throw new InvalidDataException(null,ex);}
    }
}
