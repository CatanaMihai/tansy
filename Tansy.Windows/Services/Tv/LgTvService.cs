using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Tv;

// Controls an LG webOS television over the home network.
public sealed class LgTvService : ITvService, IDisposable
{
    private const int DefaultPort = 3000;
    private const string HomeId = "com.tansy.app.tvhome";
    private const string HomeTitle = "My Home";
    private const string LiveTvId = "com.webos.app.livetv";
    private const string NetflixId = "netflix";
    private const int MostNetflixLinks = 4;
    private const int SilentLooksBeforeSearching = 15;
    private const double SmallestChangeWhilePlaying = 0.6;
    private static readonly TimeSpan PairingTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan KnownKeyTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan WakingTime = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan TurningOffTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HomeOpeningTime = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan NetflixOpeningTime = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan LostLinkTime = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan SlowNetflixTime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NetflixStartingTime = TimeSpan.FromSeconds(10);

    private static readonly Dictionary<string, string> Buttons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ok"] = "ENTER", ["up"] = "UP", ["down"] = "DOWN", ["left"] = "LEFT", ["right"] = "RIGHT", ["back"] = "BACK", ["home"] = "HOME"
    };

    private readonly LgTvStore store;
    private readonly NetflixTitleFinder titleFinder;
    private readonly int port;
    private readonly SemaphoreSlim turn = new(1, 1);
    private PairedTv? tv;
    private LgTvConnection? watchConnection;
    private string lastPowerState = "";
    private int silentLooks;
    // The key the television refused, so that it is not tried again and again.
    private string refusedKey = "";

    public LgTvService(LgTvStore store, NetflixTitleFinder titleFinder, int port = DefaultPort)
    {
        this.store = store;
        this.titleFinder = titleFinder;
        this.port = port;
        tv = store.Load();
    }

    public event EventHandler? Changed;
    // The user has pressed EXTEND in the television's Developer Mode app.
    public event EventHandler? HomeRenewed;

    public bool IsConnected => tv is not null;
    public string TvName => tv?.Name ?? "";
    public IReadOnlyList<string> AppNames => tv?.AppNames ?? [];
    public bool HasHome => AppNames.Contains(HomeTitle);

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> addresses = await LgTvFinder.FindAddressesAsync(cancellationToken);
        if (addresses.Count == 0)
        {
            throw new TvException("I can't find an LG TV. Check that it is on and on the same network as this PC.");
        }

        await PairAsync(addresses[0], cancellationToken);
    }

    public async Task PairAsync(string address, CancellationToken cancellationToken)
    {
        await turn.WaitAsync(cancellationToken);
        try
        {
            using LgTvConnection connection = await LgTvConnection.TryOpenAsync(address, port, cancellationToken)
                ?? throw new TvException("I found the TV, but it doesn't let me connect.");
            string accessKey = await connection.RegisterAsync("", PairingTime, cancellationToken);
            refusedKey = "";
            string name = await ReadNameAsync(connection, cancellationToken);
            IReadOnlyList<TvApp> apps = await ReadAppsAsync(connection, cancellationToken);
            Remember(new PairedTv(
                name,
                address,
                await LgTvFinder.ReadHardwareAddressAsync(address, cancellationToken),
                accessKey,
                apps.Select(app => app.Title).ToList()));
            TansyWindowsLogger.Log($"LgTvService: paired with {name}, which has {apps.Count} apps.");
        }
        finally
        {
            turn.Release();
        }
    }

    public void Disconnect()
    {
        store.Delete();
        tv = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string> RunAsync(TvCommand command, CancellationToken cancellationToken)
    {
        if (tv is null)
        {
            throw new TvException("Your TV isn't connected yet. You can connect it in Settings.");
        }

        await turn.WaitAsync(cancellationToken);
        try
        {
            string outcome = command.Name switch
            {
                TvCommand.PlayOnNetflix => await PlayOnNetflixAsync(command, cancellationToken),
                TvCommand.OpenApp => await OpenAppAsync(command.Query, cancellationToken),
                TvCommand.Volume => await ChangeVolumeAsync(command, cancellationToken),
                TvCommand.Pause => await SetPlayingAsync(false, cancellationToken),
                TvCommand.Resume => await SetPlayingAsync(true, cancellationToken),
                TvCommand.TurnOff => await TurnOffAsync(cancellationToken),
                TvCommand.TurnOn => await TurnOnAsync(cancellationToken),
                TvCommand.HomeRenewed => MarkHomeRenewed(),
                TvCommand.Press => await PressAsync(command.Query, cancellationToken),
                _ => throw new TvException("I don't know how to do that on the TV.")
            };
            TansyWindowsLogger.Log($"LgTvService: {command}: {outcome}");
            return outcome;
        }
        catch (TvRequestException exception)
        {
            TansyWindowsLogger.LogException("LgTvService", exception);
            throw new TvException("The TV didn't accept that.");
        }
        finally
        {
            turn.Release();
        }
    }

    public string MarkHomeRenewed()
    {
        HomeRenewed?.Invoke(this, EventArgs.Empty);
        return "I'll remind you again in about a month.";
    }

    // ── Watching for the television to turn on ────────────────────────

    // Only the watcher calls this. It never asks anything on the television.
    internal async Task<TvPower> ReadPowerAsync(CancellationToken cancellationToken)
    {
        if (tv is not { } pairedTv || pairedTv.AccessKey == refusedKey || !LgTvFinder.IsOnSameNetwork(pairedTv.Address))
        {
            CloseWatchConnection();
            return TvPower.Unknown;
        }

        try
        {
            watchConnection ??= await OpenQuietlyAsync(pairedTv, cancellationToken);
            if (watchConnection is null)
            {
                silentLooks += 1;
                return TvPower.Silent;
            }

            silentLooks = 0;
            JsonNode? reply = await watchConnection.RequestAsync("com.webos.service.tvpower/power/getPowerState", null, cancellationToken);
            string state = LgTvConnection.ReadText(reply?["state"]);
            if (state != lastPowerState)
            {
                lastPowerState = state;
                TansyWindowsLogger.Log($"LgTvService: the TV says its power state is '{state}'.");
            }

            // With Quick Start+ it can still answer while it is off. "Screen Off" only means that
            // the picture is off while the sound plays.
            bool isOff = Regex.IsMatch(state, "standby|suspend|power off", RegexOptions.IgnoreCase);
            if (isOff)
            {
                CloseWatchConnection();
            }
            return isOff ? TvPower.Off : TvPower.On;
        }
        catch (TvPairingLostException)
        {
            TansyWindowsLogger.Log("LgTvService: the TV no longer knows Tansy, so it is not watched until it is connected again.");
            refusedKey = pairedTv.AccessKey;
            CloseWatchConnection();
            return TvPower.Unknown;
        }
        catch (Exception exception) when (exception is TvException or TvRequestException)
        {
            CloseWatchConnection();
            return TvPower.Silent;
        }
    }

    // Returns whether My Home is installed.
    internal async Task<bool> RefreshAppsAsync(CancellationToken cancellationToken)
    {
        if (watchConnection is not null)
        {
            IReadOnlyList<TvApp> apps = await ReadAppsAsync(watchConnection, cancellationToken);
            await turn.WaitAsync(cancellationToken);
            try
            {
                string[] names = apps.Select(app => app.Title).ToArray();
                if (tv is not null && names.Length > 0 && !names.SequenceEqual(tv.AppNames))
                {
                    Remember(tv with { AppNames = names });
                }
            }
            finally
            {
                turn.Release();
            }
        }

        return HasHome;
    }

    // Live TV is what the television starts on. Anything else was chosen by the user.
    internal async Task OpenHomeAfterStartAsync(CancellationToken cancellationToken)
    {
        // Waits for a film that Tansy is starting, which is then what is in front.
        await turn.WaitAsync(cancellationToken);
        try
        {
            int launches = 0;
            Stopwatch starting = Stopwatch.StartNew();
            while (watchConnection is not null && starting.Elapsed < HomeOpeningTime)
            {
                string appId = await ReadFrontAppAsync(watchConnection, cancellationToken);
                if (appId.Length > 0 && appId != LiveTvId)
                {
                    TansyWindowsLogger.Log($"LgTvService: after turning on, {appId} is in front.");
                    return;
                }

                if (appId == LiveTvId)
                {
                    // Live TV can come back in front while the television is still starting.
                    if (launches == 2)
                    {
                        TansyWindowsLogger.Log("LgTvService: My Home did not stay in front.");
                        return;
                    }

                    await watchConnection.RequestAsync("system.launcher/launch", new JsonObject { ["id"] = HomeId }, cancellationToken);
                    launches += 1;
                    await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
                    continue;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
        finally
        {
            turn.Release();
        }
    }

    private async Task<LgTvConnection?> OpenQuietlyAsync(PairedTv pairedTv, CancellationToken cancellationToken)
    {
        LgTvConnection? connection = await LgTvConnection.TryOpenAsync(pairedTv.Address, port, cancellationToken);
        if (connection is null && silentLooks % SilentLooksBeforeSearching == SilentLooksBeforeSearching - 1)
        {
            await turn.WaitAsync(cancellationToken);
            try
            {
                connection = tv is null ? null : await OpenAtNewAddressAsync(cancellationToken);
            }
            finally
            {
                turn.Release();
            }
        }

        if (connection is null)
        {
            return null;
        }

        try
        {
            await connection.RegisterAsync(pairedTv.AccessKey, KnownKeyTime, cancellationToken, mayAskUser: false);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void CloseWatchConnection()
    {
        watchConnection?.Dispose();
        watchConnection = null;
    }

    // ── Netflix ───────────────────────────────────────────────────────

    private async Task<string> PlayOnNetflixAsync(TvCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Query))
        {
            throw new TvException("Which film or series do you want?");
        }

        // Checked first, so that a wrong name does not interrupt what they are watching.
        NetflixTitle title = await titleFinder.FindAsync(command.Query.Trim(), command.Year, cancellationToken)
            ?? throw new TvException($"I couldn't find {command.Query} on Netflix.");
        using LgTvConnection connection = await OpenAsync(canTurnOn: true, cancellationToken);
        // Netflix may ignore the link while it is already open.
        await CloseNetflixAsync(connection, cancellationToken);
        await OpenNetflixLinkAsync(connection, title, cancellationToken);

        // The link opens the page of the film, with the button that starts it already chosen. While the
        // television is starting, Live TV can cover Netflix, or Netflix can open without the link.
        NetflixScreen? screen = null;
        string lastSeen = "";
        int links = 1;
        bool hasPickedProfile = false;
        Stopwatch waiting = Stopwatch.StartNew();
        Stopwatch sinceStep = Stopwatch.StartNew();
        while (waiting.Elapsed < NetflixOpeningTime)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            string front = await ReadFrontAppAsync(connection, cancellationToken);
            bool isInFront = front == NetflixId;
            // The button is only trusted when it is Netflix's own.
            screen = isInFront ? await ReadNetflixAsync(connection, cancellationToken) ?? screen : null;
            string seen = $"{front} {screen}";
            if (seen != lastSeen)
            {
                TansyWindowsLogger.Log($"LgTvService: waiting for Netflix, {waiting.Elapsed.TotalSeconds:0} s: {seen}");
                lastSeen = seen;
            }

            if (screen?.CanStart == true)
            {
                break;
            }

            if (screen?.AsksWhoIsWatching == true && !hasPickedProfile)
            {
                // The profile used last is already chosen. Only once, because a profile can ask for a PIN.
                await connection.PressAsync(Buttons["ok"], cancellationToken);
                hasPickedProfile = true;
                sinceStep.Restart();
                continue;
            }

            // Another app in front was chosen by the user, and another button belongs to the film's page.
            bool isCovered = front is "" or LiveTvId or HomeId;
            bool hasLostLink = isInFront && screen is not { HighlightedButton.Length: > 0 };
            TimeSpan patience = isCovered || screen?.IsFrontPage == true ? LostLinkTime : SlowNetflixTime;
            if (links == MostNetflixLinks || !(isCovered || hasLostLink) || sinceStep.Elapsed < patience)
            {
                continue;
            }

            if (hasLostLink && links > 1)
            {
                // Netflix ignored the link while it was open.
                await CloseNetflixAsync(connection, cancellationToken);
                hasPickedProfile = false;
            }
            await OpenNetflixLinkAsync(connection, title, cancellationToken);
            links += 1;
            sinceStep.Restart();
        }

        if (screen?.CanStart != true)
        {
            TansyWindowsLogger.Log($"LgTvService: Netflix did not get to a play button. Last seen: {screen}");
            throw new TvException(screen?.AsksWhoIsWatching == true
                ? "Netflix is asking who's watching. Pick your profile with the remote, then ask me again."
                : $"Netflix is open, but I couldn't see a play button for {title.Name}. It may not be available here.");
        }

        await connection.PressAsync(Buttons["ok"], cancellationToken);
        Stopwatch starting = Stopwatch.StartNew();
        while (starting.Elapsed < NetflixStartingTime)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            if (await ReadNetflixAsync(connection, cancellationToken) is { HighlightedButton.Length: 0, IsFrontPage: false })
            {
                return $"{title.Name} is starting on the TV.";
            }
        }

        throw new TvException($"{title.Name} is open on the TV, but it didn't start. Press OK on the remote.");
    }

    private static async Task CloseNetflixAsync(LgTvConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await connection.RequestAsync("system.launcher/close", new JsonObject { ["id"] = NetflixId }, cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        catch (TvRequestException)
        {
            // It was not open.
        }
    }

    private static async Task<string> ReadFrontAppAsync(LgTvConnection connection, CancellationToken cancellationToken) =>
        LgTvConnection.ReadText((await connection.RequestAsync("com.webos.applicationManager/getForegroundAppInfo", null, cancellationToken))?["appId"]);

    private static Task OpenNetflixLinkAsync(LgTvConnection connection, NetflixTitle title, CancellationToken cancellationToken) =>
        connection.RequestAsync(
            "system.launcher/launch",
            new JsonObject { ["id"] = NetflixId, ["contentId"] = $"m=https://www.netflix.com/watch/{title.Id}&source_type=4" },
            cancellationToken);

    private static async Task<NetflixScreen?> ReadNetflixAsync(LgTvConnection connection, CancellationToken cancellationToken) =>
        await connection.TakePictureAsync(cancellationToken) is { Length: > 0 } picture ? await TvScreenReader.ReadNetflixAsync(picture) : null;

    // ── Everyday control ──────────────────────────────────────────────

    private async Task<string> OpenAppAsync(string name, CancellationToken cancellationToken)
    {
        using LgTvConnection connection = await OpenAsync(canTurnOn: true, cancellationToken);
        IReadOnlyList<TvApp> apps = await ReadAppsAsync(connection, cancellationToken);
        Remember(tv! with { AppNames = apps.Select(app => app.Title).ToList() });
        TvApp app = FindApp(apps, name) ?? throw new TvException($"There's no {name} on the TV.");
        await connection.RequestAsync("system.launcher/launch", new JsonObject { ["id"] = app.Id }, cancellationToken);
        return $"{app.Title} is open on the TV.";
    }

    private static TvApp? FindApp(IReadOnlyList<TvApp> apps, string name)
    {
        // "HDMI 1" and "iplayer" should find "HDMI1" and "BBC iPlayer".
        static string Simplify(string text) => Regex.Replace(text, @"[^\p{L}\p{N}+]", "").ToLowerInvariant();
        string wanted = Simplify(name);
        return wanted.Length == 0
            ? null
            : apps.FirstOrDefault(app => Simplify(app.Title) == wanted)
                ?? (wanted.Length < 3 ? null : apps.FirstOrDefault(app => Simplify(app.Title).Contains(wanted)));
    }

    private async Task<string> ChangeVolumeAsync(TvCommand command, CancellationToken cancellationToken)
    {
        if (command is { VolumePercent: null, VolumeDelta: null, Mute: null })
        {
            throw new TvException("How loud should the TV be?");
        }

        using LgTvConnection connection = await OpenAsync(canTurnOn: false, cancellationToken);
        int? volume = command.VolumePercent;
        if (volume is null && command.VolumeDelta is int delta)
        {
            JsonNode? reply = await connection.RequestAsync("audio/getVolume", null, cancellationToken);
            // Newer televisions put it one level deeper.
            volume = ReadNumber(reply?["volume"]) ?? ReadNumber(reply?["volumeStatus"]?["volume"]);
            volume = volume is null ? throw new TvException("I couldn't tell how loud the TV is.") : volume + delta;
        }

        if (volume is int level)
        {
            level = Math.Clamp(level, 0, 100);
            await connection.RequestAsync("audio/setVolume", new JsonObject { ["volume"] = level }, cancellationToken);
            if (command.Mute is null)
            {
                return $"The TV volume is {level}.";
            }
        }

        await connection.RequestAsync("audio/setMute", new JsonObject { ["mute"] = command.Mute!.Value }, cancellationToken);
        return command.Mute.Value ? "The TV is muted." : "The TV has sound again.";
    }

    private async Task<string> SetPlayingAsync(bool shouldPlay, CancellationToken cancellationToken)
    {
        string path = shouldPlay ? "media.controls/play" : "media.controls/pause";
        string outcome = shouldPlay ? "The TV is playing again." : "Paused the TV.";
        using LgTvConnection connection = await OpenAsync(canTurnOn: false, cancellationToken);
        if (await ReadFrontAppAsync(connection, cancellationToken) != NetflixId)
        {
            await connection.RequestAsync(path, null, cancellationToken);
            return outcome;
        }

        // In Netflix both commands switch between playing and paused, so "pause" would start a paused film.
        if (await IsPlayingAsync(connection, 1, cancellationToken) == shouldPlay
            && await IsPlayingAsync(connection, 2, cancellationToken) == shouldPlay)
        {
            return shouldPlay ? "The TV is already playing." : "The TV is already paused.";
        }

        for (int attempt = 0; attempt < 2; attempt += 1)
        {
            await connection.RequestAsync(path, null, cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(1.5), cancellationToken);
            if (await IsPlayingAsync(connection, 2, cancellationToken) is not { } isPlaying || isPlaying == shouldPlay)
            {
                return outcome;
            }
        }

        throw new TvException(shouldPlay ? "Netflix didn't carry on. Try the remote." : "Netflix didn't pause. Try the remote.");
    }

    // Null when the television gives no picture. Controls that fade can look like movement once, so
    // more comparisons are surer and slower.
    private static async Task<bool?> IsPlayingAsync(LgTvConnection connection, int comparisons, CancellationToken cancellationToken)
    {
        byte[]? previous = await connection.TakePictureAsync(cancellationToken);
        for (int comparison = 0; comparison < comparisons; comparison += 1)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
            byte[]? next = await connection.TakePictureAsync(cancellationToken);
            if (previous is not { Length: > 0 } || next is not { Length: > 0 })
            {
                return null;
            }

            if (await TvScreenReader.MeasureChangeAsync(previous, next) < SmallestChangeWhilePlaying)
            {
                return false;
            }
            previous = next;
        }

        return true;
    }

    private async Task<string> TurnOffAsync(CancellationToken cancellationToken)
    {
        using LgTvConnection connection = await OpenAsync(canTurnOn: false, cancellationToken);
        try
        {
            await connection.RequestAsync("system/turnOff", null, cancellationToken, TurningOffTime);
        }
        catch (TvException)
        {
            // It often goes off before it answers.
            using LgTvConnection? stillThere = await LgTvConnection.TryOpenAsync(tv!.Address, port, cancellationToken);
            if (stillThere is not null)
            {
                throw new TvException("I told the TV to turn off, but it's still answering. Check whether it went off.");
            }
        }

        return "The TV is off.";
    }

    private async Task<string> PressAsync(string name, CancellationToken cancellationToken)
    {
        if (!Buttons.TryGetValue(name.Trim(), out string? button))
        {
            throw new TvException($"I can't press {name} on the TV.");
        }

        using LgTvConnection connection = await OpenAsync(canTurnOn: false, cancellationToken);
        await connection.PressAsync(button, cancellationToken);
        // Closing at once can lose the last button.
        await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
        return $"Pressed {name.Trim()} on the TV.";
    }

    private async Task<string> TurnOnAsync(CancellationToken cancellationToken)
    {
        using LgTvConnection connection = await OpenAsync(canTurnOn: true, cancellationToken);
        return "The TV is on.";
    }

    // ── Connecting ────────────────────────────────────────────────────

    private async Task<LgTvConnection> OpenAsync(bool canTurnOn, CancellationToken cancellationToken)
    {
        LgTvConnection? connection = await LgTvConnection.TryOpenAsync(tv!.Address, port, cancellationToken)
            ?? await OpenAtNewAddressAsync(cancellationToken);
        if (connection is null && canTurnOn && tv.HardwareAddress.Length > 0)
        {
            TansyWindowsLogger.Log("LgTvService: waking the TV.");
            Stopwatch waking = Stopwatch.StartNew();
            while (connection is null && waking.Elapsed < WakingTime)
            {
                await LgTvFinder.WakeAsync(tv.HardwareAddress, cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                connection = await LgTvConnection.TryOpenAsync(tv.Address, port, cancellationToken);
            }
        }

        if (connection is null)
        {
            throw new TvException(canTurnOn
                ? "I couldn't turn the TV on. Turn it on with the remote. For next time, look for Mobile TV On in its settings."
                : "I can't reach the TV. It may be off.");
        }

        try
        {
            string accessKey = await connection.RegisterAsync(tv.AccessKey, KnownKeyTime, cancellationToken);
            if (accessKey != tv.AccessKey)
            {
                Remember(tv with { AccessKey = accessKey });
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // The router can give the television another address. The key only goes to the same television.
    private async Task<LgTvConnection?> OpenAtNewAddressAsync(CancellationToken cancellationToken)
    {
        if (tv!.HardwareAddress.Length == 0)
        {
            return null;
        }

        foreach (string address in await LgTvFinder.FindAddressesAsync(cancellationToken))
        {
            if (address != tv.Address
                && await LgTvFinder.ReadHardwareAddressAsync(address, cancellationToken) == tv.HardwareAddress
                && await LgTvConnection.TryOpenAsync(address, port, cancellationToken) is { } connection)
            {
                Remember(tv with { Address = address });
                return connection;
            }
        }

        return null;
    }

    private void Remember(PairedTv changedTv)
    {
        tv = changedTv;
        store.Save(changedTv);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<string> ReadNameAsync(LgTvConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            JsonNode? reply = await connection.RequestAsync("system/getSystemInfo", null, cancellationToken);
            string model = LgTvConnection.ReadText(reply?["modelName"]);
            return model.Length == 0 ? "LG TV" : $"LG {model}";
        }
        catch (TvRequestException)
        {
            return "LG TV";
        }
    }

    private static async Task<IReadOnlyList<TvApp>> ReadAppsAsync(LgTvConnection connection, CancellationToken cancellationToken)
    {
        JsonNode? reply = await connection.RequestAsync("com.webos.applicationManager/listLaunchPoints", null, cancellationToken);
        return (reply?["launchPoints"] as JsonArray ?? [])
            .Select(app => new TvApp(LgTvConnection.ReadText(app?["title"]), LgTvConnection.ReadText(app?["id"])))
            .Where(app => app.Title.Length > 0 && app.Id.Length > 0)
            .ToList();
    }

    private static int? ReadNumber(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : null;

    public void Dispose()
    {
        CloseWatchConnection();
        titleFinder.Dispose();
        turn.Dispose();
    }

    private sealed record TvApp(string Title, string Id);
}

// Silent means that nothing answers, and Unknown that it cannot be told.
internal enum TvPower
{
    Unknown,
    Silent,
    Off,
    On
}
