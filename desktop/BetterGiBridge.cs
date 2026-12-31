using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lacr;

internal sealed partial class LaunchWindow
{
    private sealed record BetterGiChoice(string Path, string Digest, bool Enabled, int Delay);
    private sealed record BetterGiRequest(string Command, BetterGiChoice Choice, long Deadline, long Revision);
    private sealed record BetterGiPending(string Game, BetterGiChoice Choice, long Deadline);
    private readonly BetterGi betterGi = new();
    private BetterGiChoice? betterGiChoice;
    private BetterGiPending? betterGiPending;
    private long betterGiRevision;
    private string betterGiRoot = "";
    private string BetterGiFile => Path.Combine(betterGiRoot, "BetterGI.link");
    private bool betterGiBusy, betterGiLoaded;
    private bool? betterGiAvailable; // null until checked, false caches a missing target
    private CancellationTokenSource? betterGiDelay;
    private int betterGiGamePid;

    private void InitializeBetterGi(string root) => betterGiRoot = root;

    private BetterGiChoice? BetterGiCandidate(string? path, int delay = 0)
    {
        path ??= betterGi.Discover();
        return path != null && betterGi.Fingerprint(path) is { } hash ? new(path, hash, false, delay) : null;
    }

    private BetterGiChoice? ReadBetterGi()
    {
        try
        {
            if (RegisteredInstallations.OrdinaryFolder(betterGiRoot) && File.Exists(BetterGiFile))
            {
                using var file = RegisteredInstallations.OpenFile(BetterGiFile, 16384);
                var bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                var choice = JsonSerializer.Deserialize<BetterGiChoice>(
                    ProtectedData.Unprotect(bytes, "LACR.BetterGI.start.v1"u8.ToArray(), DataProtectionScope.CurrentUser));
                if (choice is { Delay: >= 0 and <= 60, Path.Length: > 0, Digest.Length: 64 }) return choice;
            }
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { }
        return null;
    }

    // Only an explicit discovery without a stored path may consult installation records.
    // A missing manual target keeps its path and delay but cannot be confirmed.
    private async Task CheckBetterGiTarget(BetterGiChoice? saved)
    {
        var candidate = await Task.Run(() => BetterGiCandidate(saved?.Path, saved?.Delay ?? 0));
        betterGiAvailable = candidate != null;
        var disabled = saved == null ? null : saved with { Enabled = false };
        betterGiChoice = candidate == disabled ? saved : candidate ?? disabled;
    }

    private void SaveBetterGi(BetterGiChoice? value)
    {
        Directory.CreateDirectory(betterGiRoot);
        if (!RegisteredInstallations.OrdinaryFolder(betterGiRoot)) throw new InvalidDataException();
        byte[] bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value),
            "LACR.BetterGI.start.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        ComponentFile.Write(BetterGiFile, bytes, true);
    }

    private void BetterGiReply(string result, string? command = null) => Reply(new
    {
        type = "betterGi", command, result, enabled = betterGiChoice?.Enabled == true,
        path = betterGiAvailable == false || betterGiChoice == null ? null : betterGiChoice.Path,
        delay = betterGiChoice?.Delay ?? 0
    });

    private void CancelBetterGi()
    {
        betterGiRevision++;
        betterGiPending = null;
        betterGiDelay?.Cancel();
    }

    private bool HandleBetterGi(string command)
    {
        if (command.StartsWith("bgi:", StringComparison.Ordinal))
        {
            if (command is "bgi:state" or "bgi:discover" or "bgi:rescan" or "bgi:pick" or "bgi:confirm" or "bgi:off" ||
                command.StartsWith("bgi:delay:", StringComparison.Ordinal)) ConfigureBetterGi(command);
            return true;
        }
        if (!command.EndsWith(":bgi", StringComparison.Ordinal)) return false;
        string raw = command[..^4];
        if (raw.Split(':') is not (["play","hk4e"] or ["play","hk4e","touch"] or
            ["play","hk4e","fps" or "both" or "fpsNoHdr" or "bothNoHdr", ..]) ||
            !GameService.Allowed(raw) || betterGiChoice is not { Enabled: true } choice ||
            betterGiBusy || nativeBusy && (!checkingProcesses || deferredAction != null) || !games.CanLinkBetterGi)
        {
            Reply(new { type = "busy" });
            return true;
        }
        // This request lives only on this invocation (or its deferred queue
        // entry). A busy or failed dispatch cannot arm a later plain command.
        ExecuteGameCommand(raw, new(raw, choice, Environment.TickCount64 + 120000, betterGiRevision));
        return true;
    }

    private async void ConfigureBetterGi(string command)
    {
        void Respond(string result) => BetterGiReply(result, command);
        if (closed || failed) return;
        if (betterGiBusy) { Respond("busy"); return; }
        betterGiBusy = true;
        try
        {
            if (command == "bgi:state")
            {
                if (!betterGiLoaded)
                {
                    var saved = await Task.Run(ReadBetterGi);
                    if (saved is { Enabled: true }) await CheckBetterGiTarget(saved);
                    else betterGiChoice = saved;
                    betterGiLoaded = true;
                    if (saved?.Enabled == true && betterGiChoice?.Enabled != true) { Respond("changed"); return; }
                }
                Respond("state");
                return;
            }
            if (!betterGiLoaded) { Respond("busy"); return; }
            var current = betterGiChoice;
            bool discover = command == "bgi:discover" && betterGiAvailable == null && current?.Enabled != true;
            if (discover || command is "bgi:pick" or "bgi:rescan")
            {
                const string settings = "panel==='options' && state.g==='hk4e'";
                if (await view.CoreWebView2.ExecuteScriptAsync(settings) != "true" || closed || failed)
                { Respond("denied"); return; }
            }
            if (command == "bgi:discover")
            {
                if (discover) await CheckBetterGiTarget(current);
                Respond(betterGiAvailable == true ? "discovered" : "missing");
                return;
            }
            BetterGiChoice? next;
            string result;
            if (command == "bgi:off")
            {
                CancelBetterGi();
                next = current == null ? null : current with { Enabled = false };
                result = "off";
            }
            else if (command == "bgi:confirm" && betterGiAvailable == true && current is { Enabled: false })
            {
                const string check = """
                    panel==='betterGiConsent' && state.g==='hk4e' &&
                    !!layer.querySelector('[data-do=betterGiConfirm]:disabled') &&
                    layer.querySelector('.betterGiPath')?.textContent===
                    """;
                if (await view.CoreWebView2.ExecuteScriptAsync(check + JsonSerializer.Serialize(current.Path)) != "true" ||
                    closed || failed) { Respond("denied"); return; }
                var verified = await Task.Run(() => BetterGiCandidate(current.Path, current.Delay));
                if (verified == null) { betterGiAvailable = false; Respond("changed"); return; }
                next = verified == current ? current with { Enabled = true } : verified;
                result = next?.Enabled == true ? "enabled" : "changed";
            }
            else if (command is "bgi:pick" or "bgi:rescan")
            {
                string? path = null;
                if (command == "bgi:pick")
                {
                    {
                        var dialog = new Microsoft.Win32.OpenFileDialog
                        {
                            Title = "选择 BetterGI.exe", Filter = "BetterGI.exe|BetterGI.exe",
                            CheckFileExists = true, Multiselect = false, AddToRecent = false, DereferenceLinks = false
                        };
                        if (dialog.ShowDialog(this) != true) { Respond("pickCancelled"); return; }
                        path = dialog.FileName;
                    }
                }
                next = await Task.Run(() => BetterGiCandidate(path, current?.Delay ?? 0));
                // Portable installs have no registration. A failed rescan still
                // needs to verify the saved file before retaining its approval.
                if (next == null && path == null && current != null)
                    next = await Task.Run(() => BetterGiCandidate(current.Path, current.Delay));
                if (next == null)
                {
                    if (path != null) { Respond("invalid"); return; }
                    betterGiAvailable = false;
                    if (current?.Enabled == true)
                    {
                        CancelBetterGi();
                        betterGiChoice = current with { Enabled = false };
                        await Task.Run(() => SaveBetterGi(betterGiChoice));
                    }
                    Respond("missing");
                    return;
                }
                if (current != null && next == (current with { Enabled = false })) next = current;
                result = current?.Enabled == true && !next.Enabled ? "changed" : "located";
            }
            else if (command.StartsWith("bgi:delay:", StringComparison.Ordinal) && current?.Enabled == true &&
                int.TryParse(command.AsSpan(10), NumberStyles.None, CultureInfo.InvariantCulture, out int delay) && delay is >= 0 and <= 60)
            {
                next = current with { Delay = delay };
                result = "delay";
            }
            else { Respond("denied"); return; }
            if (closed || failed) return;
            if (next != current || command == "bgi:pick" && current?.Enabled != true)
            {
                CancelBetterGi();
                await Task.Run(() => SaveBetterGi(next));
                betterGiChoice = next;
            }
            if (command is "bgi:pick" or "bgi:rescan") betterGiAvailable = true;
            Respond(result);
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e))
        {
            if (!closed) Respond("saveFailed");
        }
        finally { betterGiBusy = false; }
    }

    private void BetterGiSnapshot(string command, string reply, BetterGiRequest? link = null)
    {
        if (closed || failed || lifetime.IsCancellationRequested || !games.CanLinkBetterGi) { CancelBetterGi(); return; }
        if (betterGiDelay != null && games.TrackedGenshinPid != betterGiGamePid) betterGiDelay.Cancel();
        bool play = command.StartsWith("play:hk4e", StringComparison.Ordinal);
        if (link == null && betterGiPending == null && !(play && betterGiDelay != null)) return;
        // Only process observations which can refresh Genshin's running state.
        // A different game's launch is not a response to this one.
        if (!play && command is not ("poll" or "probe" or "library" or "rescan") &&
            !command.StartsWith("chooseFolder:", StringComparison.Ordinal) &&
            !command.StartsWith("useHypFolder:", StringComparison.Ordinal) &&
            !command.StartsWith("resetFolder:", StringComparison.Ordinal)) return;
        try
        {
            using var json = JsonDocument.Parse(reply);
            var root = json.RootElement;
            if (root.GetProperty("type").GetString() != "library") return;
            if (play)
            {
                // A rejected duplicate is not a new launch. Keep a previously
                // accepted launch intact, including its pending delay.
                if (root.GetProperty("key").GetString() != "hk4e" ||
                    root.GetProperty("result").GetString() is not ("started" or "toolStarting" or "touchStarting")) return;
                if (link != null && (link.Command != command || link.Revision != betterGiRevision)) return;
                CancelBetterGi();
                if (link == null || Environment.TickCount64 >= link.Deadline || link.Choice != betterGiChoice) return;
            }
            else if (betterGiPending == null) return;
            var row = root.GetProperty("games").EnumerateArray().First(x => x.GetProperty("key").GetString() == "hk4e");
            var info = row.GetProperty("info");
            var path = info.GetProperty("path").GetString();
            // Dropping an old observation must not revoke a newer launch
            // queued behind this poll or probe.
            if (string.IsNullOrEmpty(path) || info.GetProperty("status").GetString() != "ready")
            { betterGiPending = null; return; }
            if (play) betterGiPending = new(path, link!.Choice, Environment.TickCount64 + 45000);
            if (betterGiPending is not { } request || Environment.TickCount64 >= request.Deadline ||
                request.Choice != betterGiChoice || !string.Equals(request.Game, path, StringComparison.OrdinalIgnoreCase))
            { betterGiPending = null; return; }
            if (row.GetProperty("starting").GetBoolean()) return;
            betterGiPending = null;
            if (row.GetProperty("running").GetBoolean()) StartBetterGiAfterGame(request.Choice, path, games.TrackedGenshinPid);
        }
        catch (Exception e) when (InstallPolicy.SafeFailure(e) || e is KeyNotFoundException) { betterGiPending = null; }
    }

    private async void StartBetterGiAfterGame(BetterGiChoice choice, string gamePath, int pid)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        betterGiDelay = pending;
        betterGiGamePid = pid;
        try
        {
            if (choice.Delay > 0) await Task.Delay(TimeSpan.FromSeconds(choice.Delay), pending.Token);
            if (pending.IsCancellationRequested || choice != betterGiChoice || closed || failed || !games.CanLinkBetterGi) return;
            string result = await Task.Run(() =>
            {
                bool GameAlive() => !pending.IsCancellationRequested && GameProcesses.Alive(pid, gamePath);
                if (!GameAlive()) return "gameEnded";
                return betterGi.Start(choice.Enabled, choice.Path, choice.Digest, GameAlive);
            }, pending.Token);
            if (pending.IsCancellationRequested || closed || failed) return;
            if ((result is "changed" or "missing") && betterGiChoice == choice)
            {
                betterGiChoice = choice with { Enabled = false };
                // A replacement must be fingerprinted in settings before the
                // next consent. A missing file stays hidden until a manual retry.
                betterGiAvailable = result == "missing" ? false : null;
                SaveBetterGi(betterGiChoice);
            }
            BetterGiReply(result);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception e) when (InstallPolicy.SafeFailure(e)) { if (!closed) BetterGiReply("failed"); }
        finally { if (betterGiDelay == pending) betterGiDelay = null; }
    }
}
