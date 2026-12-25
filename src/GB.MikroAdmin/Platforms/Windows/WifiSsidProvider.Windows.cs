using GB.MikroAdmin.Core.Services;
using Windows.Networking.Connectivity;

namespace GB.MikroAdmin.Services;

public sealed partial class WifiSsidProvider
{
    public Task<string?> GetCurrentSsidAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            var ssid = profile is { IsWlanConnectionProfile: true }
                ? profile.WlanConnectionProfileDetails?.GetConnectedSsid()
                : null;

            return Task.FromResult(WifiSsidResolver.Normalize(ssid));
        }
        catch (Exception)
        {
            return Task.FromResult<string?>(null);
        }
    }
}
