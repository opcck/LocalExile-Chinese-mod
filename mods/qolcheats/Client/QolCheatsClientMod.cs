using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Protocol;

namespace QolCheats.Client;

internal sealed record QolCheatsClientConfig(bool CoinAllowCorrupted);
internal sealed record QolCheatsSyncRequest();

internal interface IQolCheatsClientFeature : IDisposable
{
    void Install(IClientContext context);
    void ApplyConfig(QolCheatsClientConfig config);
}

/// <summary>
/// Modular LECE client half for QoL Cheats (Path of Exile 3.29.3c and 3.29.3d).
/// Hosts independent <see cref="IQolCheatsClientFeature"/> modules and receives live server configuration over
/// <see cref="IClientContext.Net"/> so toggles in Waypoint or /qolcheats take effect immediately without restart.
/// </summary>
public sealed class QolCheatsClientMod : IClientMod, IDisposable
{
    const string ConfigMessageType = "QolCheatsClientConfig";
    const string SyncRequestType = "QolCheatsSyncRequest";

    readonly object _gate = new();
    readonly List<IQolCheatsClientFeature> _features = [];
    readonly List<IDisposable> _subscriptions = [];
    IClientContext? _context;
    INetChannel? _net;
    QolCheatsClientConfig _config = new(CoinAllowCorrupted: true);
    volatile bool _disposed;

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Cleanup();
        _disposed = false;

        lock (_gate)
        {
            _context = context;
            _net = context.Net;
            _config = new(CoinAllowCorrupted: true);
            _features.Add(new CoinCorruptedGateFeature());
        }

        foreach (var feature in SnapshotFeatures())
        {
            try
            {
                feature.Install(context);
                feature.ApplyConfig(_config);
            }
            catch (Exception ex)
            {
                context.Logger.Warn($"QoL Cheats client feature {feature.GetType().Name} skipped: {ex.Message}");
            }
        }

        try
        {
            var net = context.Net;
            var sub = net.On<QolCheatsClientConfig>(OnConfigReceived, ConfigMessageType);
            lock (_gate) _subscriptions.Add(sub);
            net.HandshakeCompleted += OnHandshakeCompleted;
            if (net.IsHandshakeComplete)
                RequestSync(net);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"QoL Cheats net channel subscription failed (running with defaults): {ex.Message}");
        }
    }

    public void Unload() => Cleanup();

    public void Dispose() => Cleanup();

    void OnHandshakeCompleted(ServerHandshake _)
    {
        if (_disposed) return;
        INetChannel? net;
        lock (_gate) net = _net;
        if (net is not null) RequestSync(net);
    }

    void RequestSync(INetChannel net)
    {
        try { net.Send(new QolCheatsSyncRequest(), SyncRequestType); }
        catch { }
    }

    void OnConfigReceived(QolCheatsClientConfig config)
    {
        if (_disposed || config is null) return;
        QolCheatsClientConfig prev;
        IClientContext? ctx;
        lock (_gate)
        {
            prev = _config;
            _config = config;
            ctx = _context;
        }
        foreach (var feature in SnapshotFeatures())
        {
            try { feature.ApplyConfig(config); }
            catch { }
        }
        if (prev != config)
            ctx?.Logger.Info($"QoL Cheats config synced (coinAllowCorrupted={config.CoinAllowCorrupted}).");
    }

    IQolCheatsClientFeature[] SnapshotFeatures()
    {
        lock (_gate) return [.. _features];
    }

    void Cleanup()
    {
        _disposed = true;
        INetChannel? net;
        IDisposable[] subs;
        IQolCheatsClientFeature[] features;
        lock (_gate)
        {
            net = _net;
            _net = null;
            _context = null;
            subs = [.. _subscriptions];
            _subscriptions.Clear();
            features = [.. _features];
            _features.Clear();
        }
        if (net is not null)
        {
            try { net.HandshakeCompleted -= OnHandshakeCompleted; }
            catch { }
        }
        for (int i = subs.Length - 1; i >= 0; i--)
        {
            try { subs[i].Dispose(); }
            catch { }
        }
        for (int i = features.Length - 1; i >= 0; i--)
        {
            try { features[i].Dispose(); }
            catch { }
        }
    }
}
