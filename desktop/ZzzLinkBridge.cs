using System.Text.Json;

namespace Lacr;

internal sealed partial class LaunchWindow
{
    private readonly Dictionary<string,ZzzLink> zzzLinks = new();
    private readonly HashSet<string> zzzBusy = new();

    private async void HandleZzzLink(string command)
    {
        if (closed || failed) return;
        if (command.Split(':') is not ["zzzLink", var key, var action] || !GameService.HasZzzTool(key) ||
            action is not ("state" or "pick" or "open" or "clear")) return;
        zzzLinks.TryGetValue(key, out var link);
        void Respond(string result) => Reply(new { type = "zzzLink", command, result, path = link?.PathName });
        if (!zzzBusy.Add(key)) { Respond("busy"); return; }
        try
        {
            var token = lifetime.Token;
            if (action == "state")
            {
                if (link == null) zzzLinks[key] = link = new ZzzLink(preferencesRoot, new WindowsProgramStarter(), key);
                Respond(await Task.Run(link.Read, token));
                return;
            }
            if (link == null) { Respond("denied"); return; }
            string current = $"navigator.userActivation.isActive && state.g==='{key}' && window.lacrGames.isChina('{key}') && ";
            if (action == "open")
            {
                const string visible = """
                    panel==='zzzConsent' && !!layer.querySelector('[data-do=zzzConfirm]:disabled') &&
                    layer.querySelector('.zzzPath')?.textContent===
                    """;
                if (link.PathName is not { } path ||
                    await view.CoreWebView2.ExecuteScriptAsync(current + visible + JsonSerializer.Serialize(path)) != "true" ||
                    closed || failed) { Respond("denied"); return; }
                Respond(await games.OpenZzzTool(key, link.Open, token));
                return;
            }
            if (await view.CoreWebView2.ExecuteScriptAsync(current +
                "panel==='options' && !!layer.querySelector('[data-do=zzzPick]')") != "true" ||
                closed || failed) { Respond("denied"); return; }
            if (action == "clear") { Respond(await Task.Run(link.Clear, token)); return; }
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 " + link.PickerNames, Filter = link.PickerFilter,
                CheckFileExists = true, Multiselect = false, AddToRecent = false, DereferenceLinks = false
            };
            if (picker.ShowDialog(this) != true || closed || failed) { Respond("cancelled"); return; }
            string selected = picker.FileName;
            Respond(await Task.Run(() => link.Pick(selected), token));
        }
        catch (OperationCanceledException) when (closed || failed) { }
        catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is System.Runtime.InteropServices.COMException)
        { if (!closed && !failed) Respond("failed"); }
        finally { zzzBusy.Remove(key); }
    }
}
