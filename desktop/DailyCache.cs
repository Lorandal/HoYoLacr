using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal sealed class DailyCache(string root) : IDailyCache
{
    private const int SizeLimit=128*1024;
    // Only the display model crosses this boundary. Never serialize Role or the service reply.
    private sealed record Entry(long At,Daily? Note,RoleBasics? Basics);
    private sealed record Snapshot(DateOnly Day,Dictionary<string,Entry> Cards);
    private static byte[] Key(string account)=>SHA256.HashData(Encoding.UTF8.GetBytes("Lacr.Daily.v1|"+account));

    private string? SafePath()=>CommunityFiles.Local(root,"mys-daily.dat");

    // The fingerprint binds a role, while the display model must still
    // describe the resource that this particular game can return.
    private static bool Matches(Role role,Entry entry)=>role.Game switch
    {
        "hk4e"=>entry.Note?.label=="原粹树脂",
        "hkrpg"=>entry.Note?.label=="开拓力",
        "nap"=>entry.Note?.label=="电量",
        "bh3"=>entry.Note is {label:"体力",widget:false},
        "hyg"=>entry.Basics!=null,
        _=>false
    };

    private static bool Valid(Entry? entry,DateOnly today)
    {
        if(entry==null)return false;
        var start=new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        if(entry.At<start||entry.At>=start+86_400_000||entry.At>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())return false;
        if((entry.Note==null)==(entry.Basics==null))return false;
        var rows=entry.Note?.rows??entry.Basics?.rows;
        if(rows is not {Count:<=32}||rows.Any(row=>row is not [{Length:>0 and <=32},{Length:>0 and <=64}]))return false;
        if(entry.Note is not {} note)return rows.Count>0;
        return note.label is "原粹树脂" or "开拓力" or "电量" or "体力"&&
            note.current is not (<0 or >10000000)&&note.max is not (<=0 or >10000000)&&
            note.seconds is >=0 and <31536000&&(note.current!=null||note.max!=null||rows.Count>0);
    }

    private static Dictionary<string,Entry> Read(string path,byte[] key,DateOnly today)
    {
        if(!File.Exists(path))return [];
        try
        {
            byte[] protectedBytes;
            using(var stream=RegisteredInstallations.OpenFile(path,SizeLimit))
            {
                protectedBytes=new byte[stream.Length];
                stream.ReadExactly(protectedBytes);
            }
            byte[] bytes=ProtectedData.Unprotect(protectedBytes,key,DataProtectionScope.CurrentUser);
            Snapshot? saved;
            try{saved=JsonSerializer.Deserialize<Snapshot>(bytes);}
            finally{CryptographicOperations.ZeroMemory(bytes);}
            if(saved?.Day<today)File.Delete(path);
            if(saved?.Day==today&&saved.Cards is {Count:<=20}&&
                saved.Cards.All(pair=>pair.Key.Length==64&&Valid(pair.Value,today)))return saved.Cards;
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
        return [];
    }

    public void Save(string account,IReadOnlyList<Role> roles,DateOnly today)
    {
        try
        {
            if(!MysProfile.IsAccountId(account)||SafePath() is not string path)return;
            var key=Key(account);
            var cards=Read(path,key,today);
            bool changed=false;
            foreach(var role in roles)
            {
                if(!role.Selected||role.FromCache||role.NoteIssue!=""||role.NoteDay!=today)continue;
                var entry=new Entry(role.NoteTime,role.Note,role.Basics);
                if(!Valid(entry,today)||!Matches(role,entry))continue;
                string id=role.Fingerprint;
                if(cards.TryGetValue(id,out var previous)&&Matches(role,previous)&&previous.At>=entry.At)continue;
                cards[id]=entry;
                changed=true;
            }
            if(!changed)return;
            var recent=cards.OrderByDescending(pair=>pair.Value.At).Take(20).ToDictionary();
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new Snapshot(today,recent));
            byte[] encrypted;
            try{encrypted=ProtectedData.Protect(bytes,key,DataProtectionScope.CurrentUser);}
            finally{CryptographicOperations.ZeroMemory(bytes);}
            if(encrypted.Length<=SizeLimit&&SafePath()==path)ComponentFile.Write(path,encrypted,true);
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
    }

    public void Restore(string account,IReadOnlyList<Role> roles,DateOnly today)
    {
        try
        {
            if(!MysProfile.IsAccountId(account)||SafePath() is not string path)return;
            var cards=Read(path,Key(account),today);
            foreach(var role in roles)
            {
                if(!role.Selected||role.Note!=null||role.Basics!=null||role.NoteIssue!=""||role.NoteTime!=0||
                    !cards.TryGetValue(role.Fingerprint,out var entry)||!Matches(role,entry))continue;
                role.Note=entry.Note;
                role.Basics=entry.Basics;
                role.NoteTime=entry.At;
                role.NoteDay=today;
                role.FromCache=true;
            }
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
    }

    public void Clear()
    {
        try{if(SafePath() is string path)File.Delete(path);}
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
    }
}
