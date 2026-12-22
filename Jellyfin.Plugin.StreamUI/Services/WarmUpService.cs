using System.Threading.Channels;
using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Gets the catalog and the Live TV guide ready after the server has started and after the settings were saved, so
/// that no viewer has to wait for them. Does nothing the rest of the time, so an idle server stays idle.
/// </summary>
public sealed class WarmUpService : BackgroundService
{
    /// <summary>Lets the server finish starting first, and turns several saves in a row into one round.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    /// <summary>How long ago somebody may have been here last for their part of the catalog to be prepared.</summary>
    internal static readonly TimeSpan RecentlyActive = TimeSpan.FromDays(30);

    /// <summary>Each user takes about a second on a large library.</summary>
    internal const int MaxUsers = 20;

    private readonly CatalogService _catalog;
    private readonly BroadcastScheduleService _schedule;
    private readonly IUserManager _userManager;
    private readonly ILogger<WarmUpService> _logger;
    private readonly Func<PluginConfiguration> _config;
    private readonly TimeProvider _time;

    // Holds one entry at most: however often it is asked for, one more round is enough.
    private readonly Channel<bool> _rounds = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>
    /// Initializes a new instance of the <see cref="WarmUpService"/> class.
    /// </summary>
    public WarmUpService(CatalogService catalog, BroadcastScheduleService schedule, IUserManager userManager, ILogger<WarmUpService> logger)
        : this(catalog, schedule, userManager, logger, () => Plugin.Config, TimeProvider.System)
    {
    }

    internal WarmUpService(
        CatalogService catalog,
        BroadcastScheduleService schedule,
        IUserManager userManager,
        ILogger<WarmUpService> logger,
        Func<PluginConfiguration> config,
        TimeProvider time)
    {
        _catalog = catalog;
        _schedule = schedule;
        _userManager = userManager;
        _logger = logger;
        _config = config;
        _time = time;
        RequestRound(); // the one for the server start
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Without a plugin instance the saved settings are unknown, and with them whether anything is needed.
        if (Plugin.Instance is not { } plugin)
        {
            _logger.LogWarning("The Stream UI plugin is not loaded; the catalog and the Live TV guide will not be prepared");
            return Task.CompletedTask;
        }

        plugin.ConfigurationChanged += OnConfigurationChanged;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return base.StopAsync(cancellationToken);
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => RequestRound();

    internal void RequestRound() => _rounds.Writer.TryWrite(true);

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _rounds.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                await Task.Delay(Delay, _time, stoppingToken).ConfigureAwait(false);

                // Taken only now: this round has the settings of every save until here.
                _rounds.Reader.TryRead(out _);
                await PrepareAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is stopping.
        }
    }

    private async Task PrepareAsync(CancellationToken stoppingToken)
    {
        var config = _config();
        if (!config.Enabled)
        {
            return;
        }

        // An exception that escaped from here would stop the whole Jellyfin server.
        try
        {
            await _catalog.PrepareAsync(RecentUsers(), stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Couldn't prepare the catalog. The first viewer has to wait for it.");
        }

        if (!config.EnableLiveTvMode)
        {
            return;
        }

        try
        {
            _schedule.Prepare();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't prepare the Live TV guide. The first viewer has to wait for it.");
        }
    }

    private List<Guid> RecentUsers()
    {
        var since = _time.GetUtcNow().UtcDateTime - RecentlyActive;
        return _userManager.GetUsers()
            .Where(u => u.LastActivityDate >= since)
            .OrderByDescending(u => u.LastActivityDate)
            .Take(MaxUsers)
            .Select(u => u.Id)
            .ToList();
    }
}
