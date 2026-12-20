using System.Net.NetworkInformation;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Observes Windows network availability changes and raises reachability transitions,
/// replacing macOS NWPathMonitor.
/// </summary>
public sealed class WindowsNetworkMonitor : INetworkMonitor
{
    private readonly object _gate = new();
    private bool _isConnected;
    private bool _disposed;

    public bool IsConnected
    {
        get
        {
            lock (_gate) return _isConnected;
        }
    }

    public event Action? BecameReachable;
    public event Action? BecameUnreachable;

    public WindowsNetworkMonitor()
    {
        _isConnected = NetworkInterface.GetIsNetworkAvailable();
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        UpdateConnectivity(e.IsAvailable);

    private void OnNetworkAddressChanged(object? sender, EventArgs e) =>
        UpdateConnectivity(NetworkInterface.GetIsNetworkAvailable());

    private void UpdateConnectivity(bool connected)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed || connected == _isConnected) return;
            _isConnected = connected;
            changed = true;
        }

        if (!changed) return;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        Action raise = connected
            ? () => BecameReachable?.Invoke()
            : () => BecameUnreachable?.Invoke();

        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(raise);
        }
        else
        {
            raise();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
    }
}
