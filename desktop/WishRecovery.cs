namespace Lacr;

// The WebView gets an opaque, one-use handle, never the owner, role or permission.
// Changing the app identity invalidates the offer and any preview made with it.
internal readonly record struct WishIdentity(string? Account,int Revision,int Session,bool Reuse,string? Role=null)
{
    public override string ToString()=>"记录读取";
}

internal sealed class WishRecovery(Func<string,WishIdentity?> identity,WishRecovery.Reader read,TimeProvider? clock=null,
    Func<Task>? restoring=null)
{
    internal delegate Task<PullExchange.PullBatch> Reader(WishIdentity expected,bool useAccount,
        OfficialHistory history,Action check,CancellationToken ct);

    internal sealed class Choice(string key,bool manual,WishIdentity owner,bool readAll,bool account,Func<string,WishIdentity?> current)
    {
        internal string Key=>key;
        internal bool Manual=>manual;
        internal WishIdentity Owner=>owner;
        internal bool ReadAll=>readAll;
        internal bool Account=>account;
        internal bool Current()=>current(key)==owner;
        internal void Check()
        {
            if(!Current())throw new HistoryIssue("wishDifferentRole");
        }
    }

    private sealed record Offer(string Id,string Key,WishIdentity Owner,bool ReadAll,bool Account,long Start);
    private Offer? pending,menu;
    // A failed grant must not sign the user out or keep recommending the
    // same expired session. Newly authorised sessions have a new identity.
    private readonly Dictionary<string,WishIdentity> expired=new();
    internal void Expire(Choice choice)
    {
        if(choice.Account&&choice.Current())expired[choice.Key]=choice.Owner;
    }
    private long menuGeneration;
    private readonly TimeProvider time=clock??TimeProvider.System;
    internal static bool Supports(string key)=>key is "hk4e" or "beyond" or "nap";
    internal static bool Allowed(string[] parts,HistoryIssue error)=>
        parts is ["ledger","update","hk4e"] or ["ledger","update","hk4e","all"] &&
        (error.Reason is "noInstall" or "noPage" or "pageNotUpdated" or "pageBusy" ||
         error is {Reason:"oldPage",FirstPage:true});

    private async Task<WishIdentity?> Resolve(string key,CancellationToken ct)
    {
        // A restore already in progress can turn a guest into a signed-in
        // owner. Don't ask them to scan while their saved account is loading.
        if(restoring?.Invoke() is {IsCompleted:false} task)
        {
            try{await task.WaitAsync(TimeSpan.FromSeconds(4),ct);}
            catch(TimeoutException){return null;}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){return null;}
        }
        return ct.IsCancellationRequested?null:identity(key);
    }

    private Offer Create(string key,WishIdentity owner,bool readAll=false,bool qrOnly=false)
    {
        if(expired.TryGetValue(key,out var previous)&&previous!=owner)expired.Remove(key);
        bool reuse=!qrOnly&&owner.Account!=null&&owner.Reuse&&!expired.ContainsKey(key);
        return new(Guid.NewGuid().ToString("N"),key,owner,readAll,reuse,time.GetTimestamp());
    }

    internal async Task<object?> Open(bool readAll,bool qrOnly,CancellationToken ct)
    {
        Clear();
        if(await Resolve("hk4e",ct) is not {} owner)return null;
        pending=Create("hk4e",owner,readAll,qrOnly);
        return new{id=pending.Id,account=pending.Account};
    }

    // Opening the import drawer never starts sign-in, reads the clipboard or
    // queries a game. Only the matching single-use selection can do that.
    internal async Task<object?> Import(string key,int serial,CancellationToken ct)
    {
        Clear();
        long issued=menuGeneration;
        var owner=Supports(key)?await Resolve(key,ct):null;
        if(issued!=menuGeneration||ct.IsCancellationRequested)return null;
        if(owner!=null)menu=Create(key,owner.Value);
        return new{type="wishImport",key,serial,qr=menu!=null,account=menu?.Account==true,id=menu?.Id??""};
    }

    internal void CloseImport(){menuGeneration++;menu=null;}
    internal void EndRecovery()=>pending=null;
    internal void Clear(){EndRecovery();CloseImport();}

    internal Choice Take(string[] parts)
    {
        bool manual=menu!=null&&parts.Length>=3&&menu.Id==parts[2];
        var offer=manual?menu:pending;
        Clear();
        if(offer==null||parts is not ["ledger","wishAccount" or "wishQr",var id,..]||
           parts.Length!=3&&!(manual&&parts is [_,_,_,"all"])||
           offer.Id!=id||parts[1]=="wishAccount"&&!offer.Account||
           time.GetElapsedTime(offer.Start)>TimeSpan.FromMinutes(5))
            throw new HistoryIssue("wishUnavailable");
        var choice=new Choice(offer.Key,manual,offer.Owner,manual?parts.Length==4:offer.ReadAll,parts[1]=="wishAccount",identity);
        choice.Check();
        return choice;
    }

    internal async Task<PullExchange.PullBatch> Read(Choice choice,OfficialHistory history,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(choice.Key!=history.RecordKey)throw new HistoryIssue("wishUnavailable");
        choice.Check();
        var batch=await read(choice.Owner,choice.Account,history,choice.Check,ct);
        ct.ThrowIfCancellationRequested();
        choice.Check();
        return batch;
    }
}
