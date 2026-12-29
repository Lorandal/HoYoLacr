using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Lacr;

internal sealed class Ledger(Window owner,string root,GameService games,Action<object> notify,
    WishRecovery? wishes=null)
{
    private readonly string path=Path.Combine(root,"draws.dat");
    private PullBook[]? books;
    private PullBook[]? proposed;
    private WishRecovery.Choice? proposedWish;
    private DateTime proposedUntil;
    private bool busy;
    private string? cached;
    internal bool HasUnfinishedWork => busy || pending != null || proposed != null && DateTime.UtcNow < proposedUntil;

    private void Load()
    {
        if(books!=null)return;
        if(!File.Exists(path)){books=[];return;}
        var bytes=ProtectedData.Unprotect(PullExchange.ReadLocal(path,96*1024*1024),null,DataProtectionScope.CurrentUser);
        var loaded=JsonSerializer.Deserialize<PullBook[]>(bytes)??throw new InvalidDataException();
        if(loaded.Any(b=>!PullCatalog.Official(b.Game,b.Uid)||b.Rows==null))throw new InvalidDataException();
        foreach(var book in loaded)
            for(int i=0;i<book.Rows.Length;i++)
            {
                var p=book.Rows[i];
                if(p.Name==""||p.Rank==""||p.Item=="")book.Rows[i]=PullCatalog.Shared.Complete(book.Game,p);
            }
        books=loaded;
    }

    private static void AtomicWrite(string file,byte[] bytes)
    {
        string temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using(var s=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                s.Write(bytes);
                s.Flush(true);
            }
            File.Move(temp,file,true);
        }
        finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}}
    }

    private void Save(PullBook[] next)
    {
        var data=JsonSerializer.SerializeToUtf8Bytes(next,new JsonSerializerOptions
            {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        var encrypted=ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser);
        if(encrypted.Length>96*1024*1024)throw new InvalidDataException();
        Directory.CreateDirectory(root);
        AtomicWrite(path,encrypted);
        books=next;cached=null;proposed=null;proposedWish=null;
    }

    private static string Reply(string result)=>JsonSerializer.Serialize(new{type="ledger",result});
    private string Snapshot()=>cached??=JsonSerializer.Serialize(new{type="ledger",result="ok",
        accounts=books!.Select(PullCatalog.Summary).ToArray()});

    private string Preview(PullExchange.PullBatch batch,bool online=false,PullExchange.FileReport[]? files=null)
    {
        proposed=null;proposedWish=null;
        if(batch.Count==0)
        {
            if(files is not {Length:>1})return Reply(batch.Skipped+batch.RejectedFiles>0?"unsupported":"empty");
            return JsonSerializer.Serialize(new{type="ledger",result="preview",added=0,filled=0,online=false,
                keys=Array.Empty<string>(),count=0,same=0,conflict=0,skipped=batch.Skipped,bad=batch.RejectedFiles,files});
        }
        // Never reinterpret another account's rows to import this one. The
        // current reader can be stricter than the version that wrote them.
        var library=books!;
        var incoming=batch.Books();
        var owners=incoming.Select(b=>(b.Game,b.Uid)).ToHashSet();
        var affectedBooks=library.Where(b=>owners.Contains((b.Game,b.Uid))).ToArray();
        var merger=new PullExchange.PullBatch();
        merger.Merge(affectedBooks);
        int before=merger.Count;
        if(merger.Accounts!=affectedBooks.Length||before!=affectedBooks.Sum(b=>(long)b.Rows.Length))
            return Reply("libraryConflict");
        var changed=new List<PullBook>();
        foreach(var book in incoming)
        {
            var previous=(merger.Count,merger.Filled);
            try{merger.Merge([book]);}
            catch(InvalidDataException){return Reply("libraryLimit");}
            if(previous!=(merger.Count,merger.Filled))changed.Add(book);
        }
        int added=merger.Count-before;
        if(changed.Count>0)
        {
            var changedKeys=changed.Select(b=>(b.Game,b.Uid)).ToHashSet();
            var updated=merger.Books().Where(b=>changedKeys.Contains((b.Game,b.Uid))).ToDictionary(b=>(b.Game,b.Uid));
            var next=new List<PullBook>(library.Length);
            foreach(var book in library)
                next.Add(updated.Remove((book.Game,book.Uid),out var replacement)?replacement:book);
            next.AddRange(updated.Values);
            var snapshot=next.ToArray();
            if(!PullExchange.WithinLimits(snapshot))return Reply("libraryLimit");
            proposed=snapshot;
        }
        proposedUntil=DateTime.UtcNow.AddMinutes(8);
        // Bind the destination to this exact preview. Offline imports need only
        // a masked label and the index in the proposed snapshot, not a raw UID.
        var single=incoming.Length==1?incoming[0]:changed.Count==1?changed[0]:null;
        var destination=proposed??books!;
        int targetIndex=single==null?-1:
            Array.FindIndex(destination,b=>b.Game==single.Game&&b.Uid==single.Uid);
        // Save the changed account first for this game, inside the protected book.
        // A duplicate-only preview cannot change the saved order.
        if(proposed!=null&&single!=null&&targetIndex>0)
        {
            int first=Array.FindIndex(proposed,b=>b.Game==single.Game);
            if(first>=0&&first<targetIndex)
            {
                var target=proposed[targetIndex];
                Array.Copy(proposed,first,proposed,first+1,targetIndex-first);
                proposed[first]=target;
                targetIndex=first;
            }
        }
        int existingIndex=single==null?-1:
            Array.FindIndex(books!,b=>b.Game==single.Game&&b.Uid==single.Uid);
        static string Mask(string uid)=>uid[..2]+"****"+uid[6..];
        string? targetLabel=null;
        if(single!=null)
        {
            // Same ordering as the UID switcher, regardless of recent activity.
            // Compare with the proposed list so even the first import is unambiguous.
            var label=Mask(single.Uid);
            var matches=destination.Where(b=>b.Game==single.Game&&Mask(b.Uid)==label).ToArray();
            int ordinal=1+matches.Count(b=>string.CompareOrdinal(b.Uid,single.Uid)<0);
            targetLabel=matches.Length<2?label:$"{label}（账号 {ordinal}）";
        }
        return JsonSerializer.Serialize(new{type="ledger",result="preview",added,filled=merger.Filled,online,uid=online?incoming.Single().Uid:null,
            keys=batch.Games,count=batch.Accounts,affected=changed.Count,targetKey=single?.Game,existingIndex,targetIndex,targetLabel,files,
            same=batch.Duplicates+merger.Duplicates,conflict=batch.Conflicts+merger.Conflicts,skipped=batch.Skipped,bad=batch.RejectedFiles});
    }

    internal string PreviewFiles(string[] files,string key,CancellationToken ct,bool mini=false)
    {
        proposed=null;proposedWish=null;
        try
        {
            var selected=PullExchange.ReadSelection(files,key,ct,PlanetRecords.FromArchive,genshinUigfOnly:mini);
            return Preview(selected.Batch,files:selected.Reports);
        }
        catch(PullExchange.UnsupportedUigf){return Reply("unsupported");}
        catch(Exception e) when(key=="hyg"&&files.Length==1&&PullExchange.Rejected(e)&&
            Path.GetExtension(files[0]).Equals(".sqlite",StringComparison.OrdinalIgnoreCase))
        {return Reply("planetInvalid");}
    }

    private string Page(PullBook b,int pool,int page)
    {
        var pools=PullCatalog.Pools[b.Game];
        if(pool<0||pool>=pools.Length||page<0||page>10000)return Reply("invalid");
        var subset=b.Rows.Reverse().Where(p=>pools[pool].Contains(p.Pool)).ToArray();
        const int size=25;
        var records=subset.Skip(page*size).Take(size).Select(p=>new
        {
            time=p.Time,name=p.Name!=""?p.Name:"#"+p.Item,item=p.Item,category=p.Category,pool=p.Pool,rank=p.Rank,quantity=p.Quantity,
            art=Artwork.Shared.Lookup(b.Game,p,visible:false),
            up=PullCatalog.IsRare(b.Game,pool,p)&&PullCatalog.Shared.Release(b.Game,p) is "1" or "2"
        });
        return JsonSerializer.Serialize(new{type="ledger",result="detail",records,page,pages=(subset.Length+size-1)/size,total=subset.Length});
    }

    internal static string ImportFilter(string key)
        =>key=="hyg"?"星布谷地记录与备份 (*.json;*.sqlite)|*.json;*.sqlite":
            "抽卡记录 (*.json;*.uigf;*.srgf;*.gigf)|*.json;*.uigf;*.srgf;*.gigf";

    private string[]? OpenFiles(string key,bool mini)
    {
        var dialog=new OpenFileDialog
        {
            Title="选择抽卡记录文件（可多选）",Filter=mini?"抽卡记录 (*.json;*.uigf)|*.json;*.uigf":ImportFilter(key),
            Multiselect=true,CheckFileExists=true,ValidateNames=true,DereferenceLinks=false
        };
        return dialog.ShowDialog(owner)==true?dialog.FileNames:null;
    }

    private string? SaveFile(string format)
    {
        string name=format switch {"local"=>"LACR","sr"=>"SRGF-1.0",_=>"UIGF-"+format.Insert(1,".")};
        var dialog=new SaveFileDialog
        {
            Title="导出记录到本地",Filter="JSON 文档|*.json",DefaultExt=".json",AddExtension=true,ValidateNames=true,
            OverwritePrompt=true,DereferenceLinks=false,FileName=$"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if(dialog.ShowDialog(owner)!=true)return null;
        var file=dialog.FileName;
        if(file.StartsWith(@"\\")||!Path.GetExtension(file).Equals(".json",StringComparison.OrdinalIgnoreCase)
            ||Path.GetFileName(file).StartsWith("gacha-list-",StringComparison.OrdinalIgnoreCase)
            ||File.Exists(file)&&File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        return file;
    }

    private CancellationTokenSource? pending;
    private bool cancelled;
    private bool readingWish;
    internal void AccountChanging()
    {
        wishes?.Clear();
        if(readingWish)Cancel();
        if(!busy&&proposedWish!=null){proposed=null;proposedWish=null;}
    }
    internal void Cancel()
    {
        wishes?.Clear();
        if(pending==null)return;
        cancelled=true;
        pending.Cancel();
    }

    internal async Task<object?> ImportChoices(string command,CancellationToken ct)
    {
        if(command=="wishImport:cancel"){wishes?.CloseImport();return null;}
        if(command.Split(':') is not ["wishImport",var key,var counter]||!OfficialHistory.Supported(key)||
           !int.TryParse(counter,NumberStyles.None,CultureInfo.InvariantCulture,out int serial)||serial<=0)return null;
        if(!busy&&wishes!=null)
        {
            try{return await wishes.Import(key,serial,ct);}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){return null;}
            catch(Exception ex)when(ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException or System.Net.Http.HttpRequestException or InvalidDataException){}
        }
        return new{type="wishImport",key,serial,qr=false,account=false,id=""};
    }

    private async Task<string> Update(string key,string method,bool readAll,CancellationTokenSource operation,
        WishRecovery.Choice? choice)
    {
        bool pasted=method=="link";
        var ct=operation.Token;
        ct.ThrowIfCancellationRequested();
        proposed=null;proposedWish=null;
        var reporter=new Progress<object>(p=>{if(operation==pending&&!ct.IsCancellationRequested)notify(p);});
        PullExchange.PullBatch batch;
        {
            var history=new OfficialHistory(key,reporter,saved:books!,readAll:readAll);
            if(choice!=null)
                batch=await wishes!.Read(choice,history,ct);
            else if(pasted)
            {
                string text;
                ct.ThrowIfCancellationRequested();
                try{text=Clipboard.ContainsText()?Clipboard.GetText():"";}
                catch(System.Runtime.InteropServices.ExternalException){throw new HistoryIssue("wrongPage");}
                if(text.Length>16384)throw new HistoryIssue("wrongPage");
                batch=await history.FromOfficialPage(text,ct);
            }
            else
            {
                var executable=await games.VerifiedHistoryLocation(history.ProductKey,ct);
                batch=await Task.Run(()=>method=="activity"?history.FromGameActivity(executable,ct):history.FromGame(executable,ct),ct);
            }
        }
        ct.ThrowIfCancellationRequested();
        if(batch.Count==0)return Reply("historyEmpty");
        var result=await Task.Run(()=>Preview(batch,true),ct);
        ct.ThrowIfCancellationRequested();
        if(choice!=null&&proposed!=null)
        {
            choice.Check();
            proposedWish=choice;
        }
        return result;
    }

    internal async Task<string> Run(string message,CancellationToken lifetime)
    {
        var parts=message.Split(':');
        bool mini=parts is ["ledger","pickMini","hk4e"];
        if(!mini&&parts is ["ledger","pickMini",..])return Reply("unsupported");
        bool fallback=parts is ["ledger","wishQr" or "wishAccount",..];
        bool manual=parts is ["ledger","activity",_] or ["ledger","activity",_,"all"]&&
            OfficialHistory.SupportsManualActivity(parts[2]);
        bool online=fallback||manual||OfficialHistory.IsUpdate(parts);
        if(busy)return Reply("busy");
        if(!fallback)wishes?.EndRecovery();
        if(online&&!fallback)wishes?.CloseImport();
        // Stale update and pasted-link commands must not open the library, clipboard or game files.
        if(!online && parts is ["ledger","update" or "link" or "activity",..])return Reply("unsupported");
        busy=true;
        WishRecovery.Choice? choice=null;
        bool exporting=parts is ["ledger","export",_,_];
        using var operation=online||exporting?CancellationTokenSource.CreateLinkedTokenSource(lifetime):null;
        pending=operation;cancelled=false;
        try
        {
            if(online)operation!.CancelAfter(TimeSpan.FromMinutes(10));
            if(fallback)
            {
                if(wishes==null)return Reply("unsupported");
                choice=wishes.Take(parts);
                readingWish=true;
            }
            await Task.Run(Load,lifetime);
            if(online)return await Update(choice?.Key??parts[2],parts[1],
                choice?.ReadAll??parts.Length==4,operation!,choice);
            if(parts is ["ledger","read"])return await Task.Run(Snapshot);
            if(parts is ["ledger","sync" or "pick" or "pickMini",var key] && (key=="all"||PullCatalog.Pools.ContainsKey(key)))
            {
                bool sync=parts[1]=="sync";
                if(sync)
                {
                    proposed=null;
                    return await Task.Run(()=>Preview(PullExchange.Scan(key)),lifetime);
                }
                // Reopening the picker from a partial preview must not invalidate
                // that preview if the user cancels the system dialog.
                var files=OpenFiles(key,mini);
                if(files==null)return Reply("cancelled");
                return await Task.Run(()=>PreviewFiles(files,key,lifetime,mini),lifetime);
            }
            if(parts is ["ledger","commit"])
            {
                if(proposed==null||DateTime.UtcNow>proposedUntil||proposedWish?.Current()==false)
                {proposed=null;proposedWish=null;return Reply("expired");}
                return await Task.Run(()=>{Save(proposed);return Snapshot();});
            }
            if(parts is ["ledger","discard"]){proposed=null;proposedWish=null;return Reply("cancelled");}
            bool Index(string s,out int index)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out index)
                &&index>=0&&index<books!.Length;
            if(parts is ["ledger","detail",var entry,var tab,var number]&&Index(entry,out int idx)
               &&int.TryParse(tab,out int pool)&&int.TryParse(number,out int page))
                return await Task.Run(()=>Page(books![idx],pool,page));
            if(parts is ["ledger","export",var which,var format]&&format is "42" or "41" or "40" or "30" or "22" or "sr" or "local")
            {
                PullBook[] selected=which=="all"&&format is "42" or "local"?books!:
                    Index(which,out var i)?[books![i]]:[];
                if(selected.Length==0)return Reply("invalid");
                var ct=operation!.Token;
                var output=await Task.Run(()=>PullExchange.Export(selected,format),ct);
                try
                {
                    var issue=await Task.Run(()=>PullExchange.ExportIssue(selected,format,output),ct);
                    // The user may have left the panel while validation was running.
                    ct.ThrowIfCancellationRequested();
                    if(issue!=null)return Reply(issue);
                    var path=SaveFile(format);
                    if(path==null)return Reply("cancelled");
                    ct.ThrowIfCancellationRequested();
                    await Task.Run(()=>AtomicWrite(path,output));
                    return Reply("exported");
                }
                finally{CryptographicOperations.ZeroMemory(output);}
            }
            return Reply("invalid");
        }
        catch(HistoryIssue issue)
        {
            if(online){proposed=null;proposedWish=null;}
            if(operation?.IsCancellationRequested==true)
                return Reply(cancelled||lifetime.IsCancellationRequested?"cancelled":"historyTimeout");
            if(wishes!=null)
            {
                if(issue.Reason=="wishSessionExpired"&&choice!=null)wishes.Expire(choice);
                bool renew=issue.Reason=="wishSessionExpired"&&choice is {Account:true,Manual:false}&&choice.Current();
                if(renew||WishRecovery.Allowed(parts,issue))
                {
                    var wishRecovery=await wishes.Open(choice?.ReadAll??parts.Length==4,renew,operation!.Token);
                    if(operation.IsCancellationRequested)
                        return Reply(cancelled||lifetime.IsCancellationRequested?"cancelled":"historyTimeout");
                    if(wishRecovery!=null&&choice?.Current()!=false)
                        return JsonSerializer.Serialize(new{type="ledger",result=issue.Reason,wishRecovery});
                    wishes.Clear();
                }
            }
            return Reply(issue.Reason);
        }
        catch(OperationCanceledException){proposed=null;proposedWish=null;return Reply(cancelled||lifetime.IsCancellationRequested?"cancelled":"historyTimeout");}
        catch(Exception e) when(PullExchange.Rejected(e))
        {return Reply(books==null?"locked":message=="ledger:commit"?"commitError":
            message.StartsWith("ledger:export:")?"saveError":"invalid");}
        finally{pending=null;readingWish=false;busy=false;}
    }
}
