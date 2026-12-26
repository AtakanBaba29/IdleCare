using System.Net.NetworkInformation;
using System.Windows;

namespace IdleCare.Desktop;

internal static class NetworkOptions
{
    internal static bool ShowMetered(IEnumerable<(NetworkInterfaceType Type, OperationalStatus Status)> links)
    {
        var adapters = links.ToArray();
        static bool Wireless(NetworkInterfaceType type) =>
            type is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2;
        return adapters.Any(a => Wireless(a.Type) && a.Status == OperationalStatus.Up) ||
            (adapters.Any(a => Wireless(a.Type)) && !adapters.Any(a => a.Status == OperationalStatus.Up &&
                a.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or
                NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT));
    }

    internal static void Bind(FrameworkElement panel, UIElement card)
    {
        void Refresh()
        {
            try
            {
                var links = NetworkInterface.GetAllNetworkInterfaces().Select(n => (n.NetworkInterfaceType, n.OperationalStatus));
                card.Visibility = ShowMetered(links) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (NetworkInformationException) { card.Visibility = Visibility.Collapsed; }
        }
        void Changed(object? sender, EventArgs args)
        {
            if (!panel.Dispatcher.HasShutdownStarted)
                panel.Dispatcher.InvokeAsync(() => { if (panel.IsVisible) Refresh(); });
        }
        void Subscribe()
        {
            NetworkChange.NetworkAddressChanged -= Changed;
            if (panel.IsVisible)
            {
                NetworkChange.NetworkAddressChanged += Changed;
                Refresh();
            }
        }
        panel.IsVisibleChanged += (_, _) => Subscribe();
        panel.Unloaded += (_, _) => NetworkChange.NetworkAddressChanged -= Changed;
        panel.Loaded += (_, _) => Subscribe();
        Refresh();
    }
}
