using Tansy.Windows.Configuration;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Tv;

// Opens My Home when the television turns on, and reminds the user to renew it. LG removes the app
// about 41 days after EXTEND was last pressed in the television's Developer Mode app.
public sealed class TvHomeWatcher : IDisposable
{
    public static readonly TimeSpan LifetimeAfterRenewal = TimeSpan.FromDays(41);
    private static readonly TimeSpan ReminderAfterRenewal = TimeSpan.FromDays(30);
    // After a longer gap the PC was asleep, and nobody knows when the television turned on.
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(60);

    private readonly LgTvService tvService;
    private readonly UiPreferences preferences;
    private readonly Action<Action> runOnUiThread;
    private readonly Action<string, string> showReminder;
    private readonly TimeSpan pollInterval;
    private readonly TimeSpan offAfterSilence;
    private readonly CancellationTokenSource stopping = new();

    // The times are only changed by tests. A short silence is more likely a weak connection than
    // a television that was turned off.
    public TvHomeWatcher(
        LgTvService tvService,
        UiPreferences preferences,
        Action<Action> runOnUiThread,
        Action<string, string> showReminder,
        TimeSpan? pollInterval = null,
        TimeSpan? offAfterSilence = null)
    {
        this.tvService = tvService;
        this.preferences = preferences;
        this.runOnUiThread = runOnUiThread;
        this.showReminder = showReminder;
        this.pollInterval = pollInterval ?? TimeSpan.FromSeconds(4);
        this.offAfterSilence = offAfterSilence ?? TimeSpan.FromSeconds(20);
        tvService.HomeRenewed += OnHomeRenewed;
    }

    public void Start() => _ = Task.Run(WatchAsync);

    private async Task WatchAsync()
    {
        // Null until it is known, so that nothing opens just because Tansy started or reconnected.
        bool? wasOn = null;
        DateTime? silentSince = null;
        DateTime lastLook = DateTime.UtcNow;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                TvPower power = await LookAsync();
                DateTime now = DateTime.UtcNow;
                if (now - lastLook > LongestGap || power == TvPower.Unknown)
                {
                    wasOn = null;
                    silentSince = null;
                }

                switch (power)
                {
                    case TvPower.On:
                        bool hasJustTurnedOn = wasOn == false;
                        if (wasOn != true)
                        {
                            TansyWindowsLogger.Log($"TvHomeWatcher: the TV is on{(hasJustTurnedOn ? " and was off before" : "")}.");
                            await WelcomeAsync(hasJustTurnedOn && preferences.OpensTvHome);
                        }
                        wasOn = true;
                        silentSince = null;
                        break;
                    case TvPower.Off:
                        wasOn = false;
                        silentSince = null;
                        break;
                    case TvPower.Silent:
                        silentSince ??= now;
                        if (now - silentSince >= offAfterSilence)
                        {
                            wasOn = false;
                        }
                        break;
                }

                RemindWhenDue(power);
                lastLook = DateTime.UtcNow;
                await Task.Delay(pollInterval, stopping.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Tansy is closing.
        }
    }

    private async Task<TvPower> LookAsync()
    {
        try
        {
            return await tvService.ReadPowerAsync(stopping.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            TansyWindowsLogger.LogException("TvHomeWatcher.LookAsync", exception);
            return TvPower.Unknown;
        }
    }

    private async Task WelcomeAsync(bool opensHome)
    {
        try
        {
            bool hasHome = await tvService.RefreshAppsAsync(stopping.Token);
            runOnUiThread(() => KeepRenewalDate(hasHome));
            if (hasHome && opensHome)
            {
                await tvService.OpenHomeAfterStartAsync(stopping.Token);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            TansyWindowsLogger.LogException("TvHomeWatcher.WelcomeAsync", exception);
        }
    }

    // ── Renewal ───────────────────────────────────────────────────────

    private void KeepRenewalDate(bool hasHome)
    {
        if (hasHome && preferences.TvHomeRenewedOn is null)
        {
            SetRenewalDate(DateTime.Today);
        }
        else if (!hasHome && preferences.TvHomeRenewedOn is not null)
        {
            SetRenewalDate(null);
        }
    }

    private void OnHomeRenewed(object? sender, EventArgs e) => runOnUiThread(() => SetRenewalDate(DateTime.Today));

    private void SetRenewalDate(DateTime? date)
    {
        preferences.TvHomeRenewedOn = date;
        preferences.TvHomeRemindedOn = null;
        preferences.Save();
    }

    // At most once a day, and only while the television is on, so that they can do it at once.
    private void RemindWhenDue(TvPower power)
    {
        if (power != TvPower.On
            || preferences.TvHomeRenewedOn is not { } renewedOn
            || DateTime.Today < renewedOn + ReminderAfterRenewal
            || preferences.TvHomeRemindedOn == DateTime.Today)
        {
            return;
        }

        runOnUiThread(() =>
        {
            preferences.TvHomeRemindedOn = DateTime.Today;
            preferences.Save();
            showReminder(
                "Renew your TV's home screen",
                $"Open Developer Mode on the TV and press EXTEND before about {renewedOn + LifetimeAfterRenewal:d MMMM}. Then tell Tansy it's done.");
        });
    }

    public void Dispose()
    {
        tvService.HomeRenewed -= OnHomeRenewed;
        stopping.Cancel();
    }
}
