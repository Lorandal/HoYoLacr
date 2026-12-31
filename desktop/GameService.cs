using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Lacr;

internal sealed class GameService(IInstallSource source, IProgramStarter starter, bool offline = false,
    StarRailSettings? graphics = null, string? frameRoot = null, Func<long>? tickCount = null,
    Func<int, string, bool>? focusWindow = null, Func<string,int,int?>? railProbe = null,
    Func<string,int,int?>? ownerProbe = null)
{
    private readonly ProductionCatalog catalog = new();
    private readonly TouchPreferences touch = new(frameRoot);
    private readonly Dictionary<string, Install> installed = Product.All.ToDictionary(p => p.Key, _ => Install.Missing);
    // Only the selected installation drives the play button. Keep independent,
    // verified candidates so switching never rewrites a game's CN folder pin.
    private readonly Dictionary<string, Dictionary<string, Install>> channels =
        Product.All.ToDictionary(p => p.Key, _ => new Dictionary<string, Install>());
    private readonly Dictionary<string, int> tracked = new();
    // A moved registration cannot transfer an existing PID to its new path.
    // Keep observing the original owner until exit or launch timeout.
    private readonly HashSet<string> rescanAfterExit = new();
    // A running game can temporarily own the play button, never the preference.
    private readonly Dictionary<string, string> restoreChannels = new();
    private readonly Dictionary<string, string> pendingFolders = new();
    private readonly Dictionary<string, (string Path, long Until)> starting = new();
    private Install official = Install.Missing;
    private readonly SemaphoreSlim access = new(1, 1);
    private bool initialized;
    private int? lastRailFps;
    private string? railRecovery;
    private const int RailRetryLimit=3;
    private int railRetriesLeft;
    private bool PollRail => railRecovery==null ? tracked.ContainsKey("hkrpg")
        : railRetriesLeft>0 && installed["hkrpg"].Ready;
    private long Now => tickCount?.Invoke() ?? Environment.TickCount64;

    internal int TrackedGenshinPid => tracked.GetValueOrDefault("hk4e");
    internal bool CanLinkBetterGi => installed["hk4e"] is { Ready:true, Channel:"cn" } && !rescanAfterExit.Contains("hk4e");
    internal bool Tracking => rescanAfterExit.Count>0 || starting.Count>0 || PollRail || tracked.Keys.Any(key=>key!="hkrpg");

    internal static Product? FolderTarget(string message) =>
        message.Split(':') is ["chooseFolder" or "resetFolder" or "useHypFolder", var key] ? Product.Find(key) : null;

    internal string? KnownFolder(Product game)
    {
        if (!access.Wait(0)) return null;
        try
        {
            if (pendingFolders.TryGetValue(game.Key, out var selected)) return selected;
            return channels[game.Key].GetValueOrDefault("cn") is { Ready: true, Path: { } file }
                ? Path.GetDirectoryName(file) : null;
        }
        finally { access.Release(); }
    }

    private static Product? FocusTarget(string message) =>
        message.Split(':') is ["focus", var key] ? Product.Find(key) : null;

    private static (Product Game, string Channel)? ChannelTarget(string message) =>
        message.Split(':') is ["selectChannel", var key, var channel] && channel is "cn" or "bili" or "os" &&
        Product.Find(key) is { } game ? (game, channel) : null;

    internal static bool Allowed(string message) => message is "library" or "rescan" or "handoff" or "probe"
        || FolderTarget(message) != null || FocusTarget(message) != null || ChannelTarget(message) != null
        || TouchPreferences.Accepts(message) || LaunchOptions.Parse(message) != null;

    internal Task<string> VerifiedHistoryLocation(string key,CancellationToken token) =>
        key is "hk4e" or "hkrpg" or "nap" ? VerifiedLocation(key,token,true) :
            Task.FromException<string>(new HistoryIssue("noInstall"));

    internal Task<string> VerifiedScreenshotLocation(string key,CancellationToken token) =>
        VerifiedLocation(key,token,false);

    private async Task<string> VerifiedLocation(string key,CancellationToken token,bool refreshCatalog)
    {
        if(Product.Find(key) is not {} game) throw new HistoryIssue("noInstall");
        await access.WaitAsync(token);
        try
        {
            if (!initialized) throw new HistoryIssue("noInstall");
            // History and screenshots still use only the CN installation,
            // regardless of which executable is selected for ordinary play.
            if (!channels[key].TryGetValue("cn", out var expected))
            {
                if (refreshCatalog && !offline) await catalog.RefreshAsync(false, token);
                expected = await Task.Run(() =>
                {
                    using var current = source.Game(game, catalog[game]);
                    return current.Item;
                }, token);
            }
            if (!expected.Ready || expected.Channel != "cn") throw new HistoryIssue("noInstall");
            return await Task.Run(()=>
            {
                using var verified=source.Game(game,catalog[game]);
                token.ThrowIfCancellationRequested();
                if(!verified.Item.Matches(expected)||!verified.PathStillMatches ||
                    channels[key].Values.Any(x=>x.Channel!="cn" && SamePath(x,verified.Item)))
                    throw new HistoryIssue("noInstall");
                channels[key]["cn"] = verified.Item;
                if (!installed[key].Ready) installed[key] = verified.Item;
                return verified.Item.Path!;
            },token);
        }
        finally { access.Release(); }
    }

    internal async Task<string?> ExecuteAsync(string command, CancellationToken token, string? selection = null)
    {
        if (!Allowed(command) && command != "poll") return null;
        if (!access.Wait(0)) return null;
        try
        {
            var options = LaunchOptions.Parse(command);
            var folderTarget = FolderTarget(command);
            var focus = FocusTarget(command);
            var channel = ChannelTarget(command);
            string? key = options?.Game.Key ?? folderTarget?.Key ?? focus?.Key ?? channel?.Game.Key;
            string result;
            try
            {
                if (command == "poll")
                {
                    var change = await Task.Run(() => Poll(token), token);
                    await ContinuePlanetLaunch(token);
                    return change.Result == null ? null : Snapshot(change.Result, change.Key);
                }
                if (command is "library" or "rescan")
                {
                    if (!offline) await catalog.RefreshAsync(true, token, source as IChannelSource);
                    await Task.Run(() => Scan(token), token);
                    result = command;
                }
                else if (!initialized) result = "notReady";
                else if (channel is { } choice)
                    result = await Task.Run(() => SelectChannel(choice.Game, choice.Channel, token), token);
                else if (focus != null)
                    result = await Task.Run(() => FocusGame(focus, token), token);
                else if (command == "probe")
                {
                    await Task.Run(()=>RefreshRunning(RailRefresh.Passive), token);
                    result = "running";
                }
                else if (folderTarget != null)
                {
                    bool reset = command.StartsWith("resetFolder:", StringComparison.Ordinal);
                    bool hyp = command.StartsWith("useHypFolder:", StringComparison.Ordinal);
                    if (source is not IGameFolders choices || !hyp && !reset && string.IsNullOrEmpty(selection))
                        return Snapshot("cancelledFolder", key);
                    var refresh=key=="hkrpg" ? RailRefresh.Requested : RailRefresh.OtherGame;
                    await Task.Run(()=>RefreshRunning(refresh), token);
                    if (tracked.ContainsKey(key!) || starting.ContainsKey(key!)) return Snapshot("folderBusy", key);
                    if (!offline && !reset) await catalog.RefreshAsync(true, token);
                    result = await Task.Run(() => reset ? choices.Choose(folderTarget, null, catalog[folderTarget])
                        : choices.Link(folderTarget, hyp ? null : selection, catalog[folderTarget],
                            linked => RefreshFolders(folderTarget, linked, hyp, token)), token);
                    // Remember only for this session. Never replace a verified game
                    // with a folder whose channel still needs confirmation.
                    if (!hyp && !reset && result is ("folderRegistration" or "folderConfigFormat" or
                        "folderAttribution" or "folderVersionConflict" or "folderCatalog" or "folderMarker"))
                        pendingFolders[folderTarget.Key] = selection!;
                    if (result is "folderLinked" or "folderReset" or "folderHypLinked")
                    {
                        pendingFolders.Remove(folderTarget.Key);
                        await Task.Run(() =>
                        {
                            if (reset) ScanGame(folderTarget, token);
                            RefreshRunning(refresh);
                        }, token);
                    }
                }
                else if (TouchPreferences.Accepts(command))
                {
                    result = await Task.Run(() => ChangeTouch(command), token);
                }
                else if (options is { } requested && requested.Mode != Mode.Normal && installed[requested.Game.Key].Channel != "cn")
                    result = "channelUnavailable";
                else if (options is { } play && NeedsTouchConsent(play) && !touch.Load().Allows(play.Game.Key))
                    result = "touchLocked";
                else if (command == "handoff")
                    result = await Task.Run(() => OpenOfficial(token), token);
                else
                {
                    if (!offline) await catalog.RefreshAsync(false, token, source as IChannelSource);
                    result = await Task.Run(() => StartGame(options!.Value, token), token);
                }
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { result = "cancelled"; }
            catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is System.Net.Http.HttpRequestException)
            { result = command is "library" or "rescan" ? "scanFailed" :
                focus != null ? "focusUnavailable" : channel != null ? "channelUnavailable" :
                folderTarget != null ? "folderSaveFailed" : "startFailed"; }
            await ContinuePlanetLaunch(token);
            return Snapshot(result, key);
        }
        finally { access.Release(); }
    }

    private static bool NeedsTouchConsent(LaunchOptions options) =>
        options.Mode.HasFlag(Mode.Touch) || options.Game.Key == "hk4e" && options.Mode == Mode.Both;

    private string ChangeTouch(string command)
    {
        if (command.Split(':') is ["touch", var game, _] && installed[game].Channel != "cn") return "channelUnavailable";
        if (command is "touch:nap:on" or "touch:hyg:on" or "touch:hk4e:on" or "touch:hkrpg:on")
        {
            var key = command.Split(':')[1];
            if (!installed[key].Ready) return "notReady";
            if (starting.ContainsKey(key) || tracked.ContainsKey(key)) return "alreadyRunning";
        }
        var result = touch.Apply(command);
        if (result=="touchSaved" && !touch.Current.Allows("hyg")) planetLaunch=null;
        return result;
    }

    private void Scan(CancellationToken token)
    {
        touch.Load();
        using (var launcher = source.Official()) official = launcher.Item;
        foreach (var product in Product.All)
        {
            token.ThrowIfCancellationRequested();
            ScanGame(product, token);
        }
        RefreshRunning(RailRefresh.Requested);
        initialized = true;
    }

    private static bool SamePath(Install first, Install second) =>
        string.Equals(first.Path, second.Path, StringComparison.OrdinalIgnoreCase);

    private VerifiedFile OpenChannel(Product game, string channel) => channel switch
    {
        "cn" => source.Game(game, catalog[game]),
        "bili" or "os" when source is IChannelSource more => more.ChannelGame(game, channel, catalog),
        _ => new(Install.Missing)
    };

    private void ScanGame(Product game, CancellationToken token)
    {
        var key = game.Key;
        var found = new Dictionary<string, Install>();
        using var mainland = source.Game(game, catalog[game]);
        var fallback = mainland.Item.Channel == "cn" ? mainland.Item : Install.Rejected;
        if (fallback.Ready) found.Add("cn", fallback);
        string? preferred = null;
        if (source is IChannelSource more)
        {
            try
            {
                var candidates = more.AvailableChannels(game).ToHashSet(StringComparer.Ordinal);
                foreach (string channel in new[] { "bili", "os" })
                {
                    if (!candidates.Contains(channel)) continue;
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var verified = more.ChannelGame(game, channel, catalog);
                        Install item = verified.Item;
                        if (item.Ready && item.Channel == channel && verified.PathStillMatches &&
                            !found.Values.Any(other => SamePath(other, item))) found.Add(channel, item);
                    }
                    catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
                }
                if (found.Count > 1) preferred = more.PreferredChannel(game);
            }
            catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
        }
        // A rescan must not redirect a running game or a pending companion
        // request. A temporary single-channel fallback never changes preferences.
        var previous = installed[key];
        channels[key] = found;
        var selected = found.GetValueOrDefault(preferred ?? "cn") ?? found.Values.FirstOrDefault() ?? fallback;
        restoreChannels.Remove(key);
        if (source is IChannelSource && (tracked.ContainsKey(key) || starting.ContainsKey(key)))
        {
            if (!found.TryGetValue(previous.Channel, out var owner) || !owner.Matches(previous))
            {
                rescanAfterExit.Add(key);
                return;
            }
            if (selected.Channel != owner.Channel) restoreChannels[key] = selected.Channel;
            selected = owner;
        }
        rescanAfterExit.Remove(key);
        installed[key] = selected;
        if (key == "hkrpg" && installed[key].Channel != "cn") railRecovery = null;
    }

    private string RefreshFolders(Product game, string result, bool hyp, CancellationToken token)
    {
        // The folder picker and the miHoYo launcher path always refer to CN.
        // Keep the selected channel if either verification or persistence fails.
        using var verified = source.Game(game, catalog[game]);
        var item = verified.Item;
        if (!item.Ready || item.Channel != "cn" || item.Pinned == hyp || !verified.PathStillMatches ||
            channels[game.Key].Values.Any(x => x.Channel != "cn" && SamePath(x, item))) return "changed";
        token.ThrowIfCancellationRequested();
        if (source is IChannelSource more && !more.SaveChannel(game, "cn")) return "channelSaveFailed";
        installed[game.Key] = channels[game.Key]["cn"] = item;
        return result;
    }

    private string SelectChannel(Product game, string channel, CancellationToken token)
    {
        var key = game.Key;
        var found = channels[key];
        if (starting.ContainsKey(key) || tracked.ContainsKey(key)) return "channelBusy";
        if (source is not IChannelSource more || found.Count < 2 || !found.TryGetValue(channel, out var prior))
            return "channelUnavailable";
        using var verified = OpenChannel(game, channel);
        if (!verified.Item.Matches(prior) || !verified.PathStillMatches)
        {
            if (channel != installed[key].Channel) found.Remove(channel);
            return "channelUnavailable";
        }
        if (!offline && GameProcesses.Find(found.Values.Select(x => x.Path!).ToArray()).Count != 0)
            return "channelBusy";
        token.ThrowIfCancellationRequested();
        try
        {
            if (!more.SaveChannel(game, channel)) return "channelSaveFailed";
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return "channelSaveFailed"; }
        pendingFolders.Remove(key);
        installed[key] = found[channel] = verified.Item;
        if (key == "hkrpg")
        {
            if (channel != "cn") railRecovery = null;
            else RecoverGraphicsIfIdle();
        }
        return "channelChanged";
    }

    private enum RailRefresh { Requested, Passive, OtherGame }

    private void RefreshRunning(RailRefresh reason)
    {
        var paths = channels.Values.SelectMany(items=>items.Values).Select(t=>t.Path!).ToArray();
        var running = offline ? new Dictionary<string, int>() : GameProcesses.Find(paths);
        foreach (var (key, found) in channels)
        {
            if (rescanAfterExit.Contains(key)) continue;
            var entry = installed[key];
            // A game started outside the launcher owns its channel until exit.
            // Never bind a pending launch to a process from a different folder.
            if (found.Count > 1 && !tracked.ContainsKey(key) && !starting.ContainsKey(key) &&
                !running.ContainsKey(entry.Path!) && found.Values.FirstOrDefault(x => running.ContainsKey(x.Path!)) is { } active)
            {
                restoreChannels[key] = entry.Channel;
                installed[key] = entry = active;
            }
            if (starting.TryGetValue(key, out var request) &&
                (!entry.Ready || running.ContainsKey(request.Path) || !string.Equals(request.Path, entry.Path, StringComparison.OrdinalIgnoreCase)))
                starting.Remove(key);
            if (entry.Ready && running.TryGetValue(entry.Path!, out int pid))
            {
                tracked[key] = pid;
                if (key=="hkrpg") railRecovery=null; // A verified owner resumes normal tracking.
            }
            else if (key=="hkrpg" && graphics!=null && entry is { Ready:true, Channel:"cn" }) continue; // Retain the PID for the exit check.
            else if (restoreChannels.ContainsKey(key) && tracked.TryGetValue(key, out int previous))
            {
                if (OwnerExited(key, entry.Path!, previous)) tracked.Remove(key);
            }
            else if (!entry.Ready || !GameProcesses.Alive(tracked.GetValueOrDefault(key), entry.Path!)) tracked.Remove(key);
        }
        // A focus probe can observe game exit before the next timer tick.
        if (reason!=RailRefresh.OtherGame || (railRecovery==null && tracked.ContainsKey("hkrpg")))
            RecoverGraphicsIfIdle(automatic:reason!=RailRefresh.Requested);
        RestoreIdleChannels();
    }

    // A denied or incomplete query cannot authorize switching to another channel.
    private bool OwnerExited(string key, string path, int previous)
    {
        int? owner = (ownerProbe ?? GameProcesses.Probe)(path, previous);
        if (owner > 0) tracked[key] = owner.Value;
        return owner == 0;
    }

    private void RestoreIdleChannels()
    {
        if (restoreChannels.Count == 0) return;
        foreach (var (key, channel) in restoreChannels.ToArray())
        {
            if (tracked.ContainsKey(key) || starting.ContainsKey(key) || rescanAfterExit.Contains(key)) continue;
            restoreChannels.Remove(key);
            if (!channels[key].TryGetValue(channel, out var preferred)) continue;
            installed[key] = preferred;
            if (key != "hkrpg") continue;
            if (channel == "cn") RecoverGraphicsIfIdle();
            else railRecovery = null;
        }
    }

    // One exit gate for stale markers, focus changes, failed launches and normal exits.
    // Keep the old PID on an incomplete check so the next poll checks it again.
    private string? RecoverGraphicsIfIdle(bool beforeLaunch=false,bool automatic=false)
    {
        const string key="hkrpg";
        if (graphics==null || starting.ContainsKey(key) || installed[key].Channel!="cn" ||
            rescanAfterExit.Contains(key)) return null;
        // Keep the marker and last known PID after the bounded retry window.
        // Only an explicit request or a verified running game can reopen it.
        if (automatic && railRecovery!=null)
        {
            if (!PollRail) return null;
            railRetriesLeft--;
        }
        else railRetriesLeft=RailRetryLimit;
        try
        {
            if (installed[key] is not { Ready: true, Path: { } path })
            {
                // An update or missing registration requires a rescan, not a blind restore.
                railRecovery=graphics.PendingRestore ? "unknown" : null;
                return null;
            }
            int previous=tracked.GetValueOrDefault(key);
            if (!beforeLaunch && previous==0 && railRecovery==null && !graphics.PendingRestore) return null;
            int? pid;
            try { pid=(railProbe ?? GameProcesses.Probe)(path,previous); }
            catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is DllNotFoundException or EntryPointNotFoundException)
            { pid=null; }
            if (pid is null or <0)
            {
                railRecovery="unknown";
                return "railStateUnknown";
            }
            railRecovery=null;
            if (pid>0)
            {
                tracked[key]=pid.Value;
                return "alreadyRunning";
            }
            tracked.Remove(key);
            if (graphics.Restore()) return null;
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) {}
        railRecovery="failed";
        return "graphicsChanged";
    }

    private int? RailConfiguredFps()
    {
        if (graphics == null || railRecovery!=null || !tracked.ContainsKey("hkrpg") || rescanAfterExit.Contains("hkrpg") ||
            installed["hkrpg"] is not { Ready:true, Channel:"cn" }) return null;
        try { return graphics.Quality == 0 ? graphics.Current?.Fps : null; }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return null; }
    }

    // Revalidate precisely the selected channel on every start/focus. If the
    // selection disappears, show the remaining choice but never launch it here.
    private bool Recheck(string key, VerifiedFile verified)
    {
        var previous = installed[key];
        var item = verified.Item;
        var found = channels[key];
        bool valid = item.Ready && item.Channel == previous.Channel && verified.PathStillMatches &&
            !found.Values.Any(x => x.Channel != previous.Channel && SamePath(x, item));
        if (source is IChannelSource && tracked.ContainsKey(key) && (!valid || !item.Matches(previous)))
        {
            rescanAfterExit.Add(key);
            found.Remove(previous.Channel);
            return false;
        }
        if (valid)
        {
            installed[key] = found[item.Channel] = item;
            if (item.Matches(previous)) return true;
        }
        else
        {
            found.Remove(previous.Channel);
            installed[key] = found.Values.FirstOrDefault() ??
                (previous.Channel == "cn" && item.Channel == "cn" && !item.Ready ? item : Install.Missing);
        }
        tracked.Remove(key);
        return false;
    }

    private string StartGame(LaunchOptions options, CancellationToken token)
    {
        var game = options.Game;
        if (starting.ContainsKey(game.Key)) return "alreadyStarting";
        if (rescanAfterExit.Contains(game.Key) || restoreChannels.ContainsKey(game.Key)) return "alreadyRunning";
        var previous = installed[game.Key];
        if (!previous.Ready) return previous.Status == InstallStatus.Update ? "update" : "notReady";
        using var check = OpenChannel(game, previous.Channel);
        if (!Recheck(game.Key, check))
            return installed[game.Key].Status == InstallStatus.Update ? "update" : "changed";
        string path = check.Item.Path!;
        if (game.Key=="hkrpg" && graphics!=null && previous.Channel=="cn")
        {
            if (RecoverGraphicsIfIdle(beforeLaunch:true) is string blocked) return blocked;
        }
        else
        {
            if (GameProcesses.Alive(tracked.GetValueOrDefault(game.Key), path)) return "alreadyRunning";
            if (GameProcesses.Find(path).TryGetValue(path, out int existing))
            {
                tracked[game.Key] = existing;
                return "alreadyRunning";
            }
            tracked.Remove(game.Key);
        }
        token.ThrowIfCancellationRequested();
        if (!check.PathStillMatches) return "changed";
        if (options.Mode.HasFlag(Mode.Touch))
        {
            if (frameRoot == null || !touch.Load().Allows(game.Key)) return "touchLocked";
            try
            {
                bool both = game.Key=="hyg" && options.Mode==Mode.TouchFps;
                if (both && FrameTool.Planet.Conflict()) return "toolConflict";
                var args = TouchTool.Arguments(options, path, check);
                using var companion = new TouchTool(frameRoot);
                var launch = Request(companion.PathName);
                foreach (var arg in args) launch.ArgumentList.Add(arg);
                string result = StartVerified(options, check, launch, token, companion);
                if (both && result=="touchStarting")
                {
                    var pending = starting[game.Key];
                    planetLaunch = (pending.Path, pending.Until, options);
                }
                return result;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled"; }
            catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "touchFailed"; }
        }
        if (FrameTool.For(options) is { } tool)
        {
            if (frameRoot == null) return "toolMissing";
            try
            {
                if (tool.Conflict()) return "toolConflict";
                string runtime = DesktopRuntime.SystemRoot();
                if (!DesktopRuntime.HasDesktop(runtime, 10) && !DesktopRuntime.HasDesktop(runtime, 8))
                    return "toolRuntime";
                using var component = tool.Prepare(frameRoot, options, path, check);
                token.ThrowIfCancellationRequested();
                if (!check.PathStillMatches) return "changed";
                if (!WindowsTrust.SamePath(component)) return "toolChanged";
                if (tool.Conflict()) return "toolConflict";
                if (NeedsTouchConsent(options) && !touch.Load().Allows(game.Key)) return "touchLocked";
                int toolPid = starter.Start(tool.StartInfo(component.Name, runtime));
                if (toolPid <= 0) return "toolFailed";
                starting[game.Key] = (path, Now + 45000);
                return "toolStarting";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled"; }
            catch (FrameIntegrityException e) { return e.Unexpected ? "toolUnexpected" : "toolIntegrity"; }
            catch (UnauthorizedAccessException) { return "toolAccess"; }
            catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "toolFailed"; }
        }
        return StartVerified(options, check, Request(path), token);
    }

    private string StartVerified(LaunchOptions options, VerifiedFile check, ProcessStartInfo request,
        CancellationToken token, TouchTool? companion = null)
    {
        var game = options.Game;
        bool rail = game.Key == "hkrpg" && check.Item.Channel=="cn";
        bool needsFps = rail && options.Mode.HasFlag(Mode.Fps);
        bool needsProfile = needsFps || rail && options.Mode.HasFlag(Mode.Mobile);
        token.ThrowIfCancellationRequested();
        if (!check.PathStillMatches) return "changed";
        if (companion is { Unchanged: false }) return "touchChanged";
        if (companion != null && !touch.Load().Allows(game.Key)) return "touchLocked";
        StarRailProfile? profile = null;
        if (rail && graphics != null)
        {
            try
            {
                if (graphics.PendingRestore)
                {
                    railRecovery="failed";
                    return "graphicsChanged";
                }
                if (needsFps)
                {
                    if (graphics.Quality is not int preset) return "graphicsMissing";
                    if (preset != 0) return "graphicsPreset";
                }
                if (needsProfile) profile = graphics.Current;
            }
            catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "graphicsMissing"; }
        }
        if (needsProfile && profile == null) return "graphicsMissing";
        if (companion == null)
            foreach (var value in options.Arguments(profile)) request.ArgumentList.Add(value);
        bool rollback = false;
        try
        {
            if (needsFps)
            {
                rollback = true;
                try { if (!graphics!.Apply(profile!, options.FpsTarget)) return "graphicsChanged"; }
                catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "graphicsChanged"; }
            }
            token.ThrowIfCancellationRequested();
            if (!check.PathStillMatches) return "changed";
            if (companion is { Unchanged: false }) return "touchChanged";
            if (companion != null && !touch.Load().Allows(game.Key)) return "touchLocked";
            int pid = starter.Start(request);
            if (pid <= 0) return "startFailed";
            if (companion == null) tracked[game.Key] = pid;
            else starting[game.Key] = (check.Item.Path!, Now + 45000);
            rollback = false;
            return companion == null ? "started" : "touchStarting";
        }
        finally { if (rollback) RecoverGraphicsIfIdle(); }
    }

    // Only an explicit two-option launch can schedule this step. A focus probe
    // may notice the game before the periodic poll does, so use the same gate.
    private (string Path, long Until, LaunchOptions Options)? planetLaunch;
    internal event Action<string>? PlanetResult;

    private async Task ContinuePlanetLaunch(CancellationToken token)
    {
        const string key = "hyg";
        if (planetLaunch is not { } pending) return;
        if (rescanAfterExit.Contains(key)) { planetLaunch=null; PlanetResult?.Invoke("unavailable"); return; }
        if (starting.ContainsKey(key)) return;
        planetLaunch=null;
        if (Now >= pending.Until || !tracked.TryGetValue(key,out var pid) || installed[key].Channel!="cn") return;
        var result = await Task.Run(() =>
        {
            var tool=FrameTool.Planet;
            var game=Product.Find(key)!;
            try
            {
                token.ThrowIfCancellationRequested();
                if (frameRoot == null || !touch.Load().Allows(key)) return "cancelled";
                using var current = source.Game(game, catalog[game]);
                bool CanContinue() => current.Item.Matches(installed[key]) && current.PathStillMatches &&
                    string.Equals(current.Item.Path, pending.Path, StringComparison.OrdinalIgnoreCase) &&
                    GameProcesses.Alive(pid, pending.Path) && !tool.Conflict(gameAlreadyStarted:true);
                if (!CanContinue()) return "unavailable";
                string runtime=DesktopRuntime.SystemRoot();
                if (!DesktopRuntime.HasDesktop(runtime,10) && !DesktopRuntime.HasDesktop(runtime,8))
                    return "unavailable";
                using var component=tool.Prepare(frameRoot,pending.Options,pending.Path,current);
                token.ThrowIfCancellationRequested();
                if (Now >= pending.Until || !touch.Load().Allows(key)) return "cancelled";
                if (!WindowsTrust.SamePath(component) || !CanContinue()) return "unavailable";
                return starter.Start(tool.StartInfo(component.Name,runtime)) > 0 ? "requested" : "failed";
            }
            catch (Win32Exception e) when (e.NativeErrorCode==1223) { return "cancelled"; }
            catch (Exception e) when (InstallPolicy.SafeFailure(e)) { return "failed"; }
        },token);
        PlanetResult?.Invoke(result);
    }

    private string FocusGame(Product game, CancellationToken token)
    {
        var key = game.Key;
        if (starting.ContainsKey(key)) return "alreadyStarting";
        if (offline || focusWindow == null || rescanAfterExit.Contains(key) || !tracked.TryGetValue(key, out int pid))
            return "focusUnavailable";
        var previous = installed[key];
        if (!previous.Ready) return "focusUnavailable";
        using var check = OpenChannel(game, previous.Channel);
        if (!Recheck(key, check)) return "changed";
        token.ThrowIfCancellationRequested();
        var path = check.Item.Path!;
        bool focused=GameProcesses.Alive(pid,path) && focusWindow(pid,path);
        if (focused || GameProcesses.Alive(pid,path))
        {
            if (key=="hkrpg") railRecovery=null;
            return focused ? "focused" : "focusUnavailable";
        }
        // The process can exit or hand over to a successor during the click.
        // Keep tracking a verified successor without activating it by surprise.
        if (key=="hkrpg" && graphics!=null && previous.Channel=="cn") RecoverGraphicsIfIdle();
        else if (restoreChannels.ContainsKey(key))
        {
            if (OwnerExited(key, path, pid)) tracked.Remove(key);
        }
        else if (GameProcesses.Find(path).TryGetValue(path, out int next) && GameProcesses.Alive(next, path))
            tracked[key] = next;
        else tracked.Remove(key);
        RestoreIdleChannels();
        return "focusUnavailable";
    }

    private string OpenOfficial(CancellationToken token)
    {
        using var check = source.Official();
        var previous = official;
        official = check.Item;
        if (!check.Item.Matches(previous) || !check.PathStillMatches) return "officialChanged";
        token.ThrowIfCancellationRequested();
        starter.Start(Request(check.Item.Path!));
        return "openedOfficial";
    }

    private static ProcessStartInfo Request(string path) => new()
    {
        FileName = path,
        WorkingDirectory = Path.GetDirectoryName(path)!,
        UseShellExecute = true,
        Verb = "open",
        ErrorDialog = false
    };

    private (string? Result, string? Key) Poll(CancellationToken token)
    {
        bool changed = false;
        var previousRecovery=railRecovery;
        bool hadRail=tracked.ContainsKey("hkrpg");
        bool checkRail=PollRail || starting.ContainsKey("hkrpg");
        string? timeout = null;
        foreach (var (key, request) in starting.ToArray())
        {
            if (GameProcesses.Find(request.Path).TryGetValue(request.Path, out int gamePid)
                && GameProcesses.Alive(gamePid, request.Path))
            {
                tracked[key] = gamePid;
                starting.Remove(key);
                changed = true;
            }
            else if (Now >= request.Until)
            {
                starting.Remove(key);
                timeout = key;
            }
        }
        foreach ((string key, int pid) in tracked.ToArray())
        {
            string? path = installed[key].Path;
            bool railOwner = key=="hkrpg" && graphics!=null && installed[key] is { Ready:true, Channel:"cn" };
            if (rescanAfterExit.Contains(key) || !railOwner && restoreChannels.ContainsKey(key))
            {
                if (OwnerExited(key, path!, pid)) { tracked.Remove(key); changed = true; }
                continue;
            }
            if (railOwner) continue;
            if (path != null && GameProcesses.Alive(pid, path)) continue;
            if (path != null && GameProcesses.Find(path).TryGetValue(path, out var successor))
                tracked[key] = successor;
            else { tracked.Remove(key); changed = true; }
        }
        foreach (string key in rescanAfterExit.ToArray())
        {
            if (tracked.ContainsKey(key) || starting.ContainsKey(key)) continue;
            ScanGame(Product.Find(key)!, token);
            changed = true;
        }
        if (checkRail) RecoverGraphicsIfIdle(automatic:true);
        RestoreIdleChannels();
        if (previousRecovery!=railRecovery || hadRail!=tracked.ContainsKey("hkrpg")) changed=true;
        if (timeout != null && !tracked.ContainsKey(timeout)) return ("toolTimeout", timeout);
        if (timeout != null || RailConfiguredFps() != lastRailFps) changed = true;
        return (changed ? "running" : null, null);
    }

    private string Snapshot(string result, string? key)
    {
        // A settings readback is not a measurement of rendered frames.
        lastRailFps = RailConfiguredFps();
        object Item(Install value, string? game = null) => new
        {
            channel = value.Channel, channels = game == null ? Array.Empty<string>() : this.channels[game].Keys.ToArray(),
            status = value.Status.ToString().ToLowerInvariant(),
            failure = value.Status == InstallStatus.Rejected ? value.Failure : null,
            version = value.Version, latest = value.Latest, preload = value.Preload, online = value.Online,
            pinned = value.Pinned, path = value.Ready ? value.Path : null
        };
        return JsonSerializer.Serialize(new
        {
            type = "library", result, key, touchEnabled = touch.Current.Enabled, railRecovery,
            official = Item(official),
            games = Product.All.Select(p => new
            {
                key=p.Key, running=tracked.ContainsKey(p.Key), starting=starting.ContainsKey(p.Key), info=Item(installed[p.Key], p.Key),
                configuredFps=p.Key == "hkrpg" ? lastRailFps : null,
                touch=installed[p.Key].Channel=="cn" && touch.Current.Allows(p.Key),
                modes=new[]{"fps","mobile","dx12","touch"}.Where(x=>installed[p.Key].Channel=="cn" && Allowed($"play:{p.Key}:{x}"))
            })
        });
    }
}
