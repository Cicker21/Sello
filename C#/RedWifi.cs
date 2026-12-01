using Windows.Networking.Connectivity;

namespace Sello
{
    /// SSID de la Wi-Fi conectada con la API de Windows.
    /// Desde Windows 11 24H2 leer el SSID requiere el permiso de ubicación; sin él devuelve null
    /// (y las redes se pueden identificar por la MAC del router).
    internal static class RedWifi
    {
        public static string? Ssid()
        {
            foreach (var perfil in NetworkInformation.GetConnectionProfiles())
            {
                if (!perfil.IsWlanConnectionProfile) continue;
                if (perfil.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None) continue;

                string? ssid = perfil.WlanConnectionProfileDetails?.GetConnectedSsid();
                if (!string.IsNullOrEmpty(ssid)) return ssid;
                if (!string.IsNullOrEmpty(perfil.ProfileName)) return perfil.ProfileName;
            }
            return null;
        }
    }
}
