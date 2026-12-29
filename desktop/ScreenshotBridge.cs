using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Lacr;

internal sealed partial class LaunchWindow
{
    private CancellationTokenSource? screenshotWork;
    private Action? notifyExportBusy;
    private string screenshotGame="";
    private bool screenshotCustom,screenshotDialog;
    private int latestScreenshotRequest,screenshotEpoch;

    private void GuardScreenshotExport(object? sender,CancelEventArgs e)
    {
        if(notifyExportBusy is not {} notify)return;
        e.Cancel=true;
        notify();
    }

    private void CloseScreenshots(string? refreshing=null)
    {
        screenshotWork?.Cancel();
        screenshotWork=null;
        screenshotGame="";
        screenshotCustom=false;
        latestScreenshotRequest=0;
        screenshotEpoch++;
        screenshots.Reset(refreshing);
    }

    private string? PickImageFolder(string title)
    {
        if(screenshotDialog||closed||!ready||failed)return null;
        screenshotDialog=true;
        try
        {
            var dialog=new OpenFolderDialog {Title=title,Multiselect=false,AddToRecent=false,DereferenceLinks=false};
            return dialog.ShowDialog(this)==true?dialog.FolderName:null;
        }
        finally{screenshotDialog=false;}
    }

    private async Task<object> ScanScreenshots(ScreenshotRequest msg,CancellationToken token)
    {
        string key=msg.Game;
        string? selected=await Task.Run(()=>ScreenshotPreferences.Read(preferencesRoot,key),token);
        token.ThrowIfCancellationRequested();
        screenshotCustom=selected!=null;
        if(selected!=null)
            return await Task.Run(()=>screenshots.ScanFolder(key,selected,ct:token),token);
        string path="";
        if(GameScreenshots.RelativeFolder(key)!=null)
        {
            try{path=await games.VerifiedScreenshotLocation(key,token);}
            catch(HistoryIssue){/* No verified local release. The native picker remains available. */}
        }
        token.ThrowIfCancellationRequested();
        return await Task.Run(()=>screenshots.Scan(key,path,ct:token),token);
    }

    // The caller only routes messages from the app's own document. Parse again
    // here to reject extra fields, arbitrary paths, unknown actions and IDs.
    private async void HandleScreenshots(string raw)
    {
        if(closed||!ready||failed)return;
        int epoch=screenshotEpoch;
        var msg=raw.Length>4096?await Task.Run(()=>ScreenshotRequest.Parse(raw)):ScreenshotRequest.Parse(raw);
        if(msg==null||epoch!=screenshotEpoch||closed||failed||!ready||notifyExportBusy!=null)return;
        var (request,action,game,ids)=msg;
        if(request<=latestScreenshotRequest)return;
        if(action=="close")
        {
            if(screenshotGame==game)CloseScreenshots();
            return;
        }
        if(action=="scan")
        {
            if(screenshotDialog)return;
            CloseScreenshots(game);
            screenshotGame=game;
        }
        else if(screenshotWork!=null||screenshotGame!=game)return;
        latestScreenshotRequest=request;
        using var current=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        screenshotWork=current;
        var token=current.Token;
        int count=0;
        bool[] copied=action=="export"?new bool[ids.Length]:[];
        void Send(object payload)
        {
            if(screenshotWork==current&&!token.IsCancellationRequested)
                Reply(new{type="galleryReply",request,payload,custom=screenshotCustom});
        }
        void Result(string state)
        {
            int[] retry=state=="error"?Enumerable.Range(0,copied.Length).Where(i=>!copied[i]).ToArray():[];
            Send(new{type="galleryAction",action,game,state,count,retry});
        }
        try
        {
            if(action=="export")notifyExportBusy=()=>Send(new{type="galleryAction",action,game,state="busy"});
            if(action=="scan")
            {
                var payload=await ScanScreenshots(msg,token);
                token.ThrowIfCancellationRequested();
                var envelope=new{type="galleryReply",request,payload,custom=screenshotCustom};
                string json=await Task.Run(()=>JsonSerializer.Serialize(envelope),token);
                if(screenshotWork==current&&!token.IsCancellationRequested)ReplyScreenshot(json);
                return;
            }
            if(ids.Length>0&&!await Task.Run(()=>screenshots.ContainsAll(game,ids),token))
            {Result("error");return;}
            token.ThrowIfCancellationRequested();
            switch(action)
            {
                case "choose":
                case "reset":
                {
                    string? selected=null;
                    if(action=="choose")
                    {
                        selected=PickImageFolder($"选择{Product.Find(game)!.Title}正式服的截图文件夹（仅读取本层图片）");
                        token.ThrowIfCancellationRequested();
                        if(selected==null){Result("cancel");return;}
                        if(!await Task.Run(()=>screenshots.CanSelectFolder(selected),token)){Result("denied");return;}
                    }
                    else if(!screenshotCustom){Result("cancel");return;}
                    // Finish saving the user's explicit choice before acknowledging.
                    token.ThrowIfCancellationRequested();
                    await Task.Run(()=>ScreenshotPreferences.Write(preferencesRoot,game,selected),token);
                    token.ThrowIfCancellationRequested();
                    screenshots.Reset();
                    screenshotCustom=selected!=null;
                    break;
                }
                case "folder":
                    await Task.Run(()=>screenshots.OpenFolder(game),token);
                    break;
                case "reveal":
                    await Task.Run(()=>screenshots.Reveal(ids[0]),token);
                    break;
                case "export":
                {
                    string? target=PickImageFolder($"导出 {ids.Length} 张截图的原始副本（重名时自动编号）");
                    token.ThrowIfCancellationRequested();
                    if(target==null){Result("cancel");return;}
                    await Task.Run(()=>
                    {
                        for(int i=0;i<ids.Length;i++)
                        {
                            token.ThrowIfCancellationRequested();
                            string id=ids[i];
                            if(!screenshots.Contains(game,id))throw new UnauthorizedAccessException();
                            try{screenshots.Export(id,target);copied[i]=true;count++;}
                            catch(InvalidDataException){/* Skip a broken image without losing other copies. */}
                            catch(FileNotFoundException){/* A screenshot may have moved since indexing. */}
                        }
                    },token);
                    if(count!=ids.Length){Result("error");return;}
                    break;
                }
                default:Result("error");return;
            }
            Result("ok");
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(action=="scan")
                Send(new{type="gallery",game,page=1,state=ex is UnauthorizedAccessException?"denied":"error",
                    pageSize=0,items=Array.Empty<object>(),total=0,pages=1,truncated=false});
            else Result("error");
        }
        finally
        {
            if(action=="export")notifyExportBusy=null;
            if(screenshotWork==current)screenshotWork=null;
        }
    }
}
