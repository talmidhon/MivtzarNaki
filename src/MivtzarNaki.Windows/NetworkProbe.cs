using System.Net.NetworkInformation;

namespace MivtzarNaki.Windows;

/// <summary>Whether any network adapter is up. Says nothing about the internet itself, so a slow or filtered connection is still tried.</summary>
public static class NetworkProbe
{
    public static bool HasConnection()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        }
        // When in doubt, try: the cost is one failed request.
        catch (NetworkInformationException) { return true; }
    }
}
