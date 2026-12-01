using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Sello
{
    /// Información de la red local: SSID, puerta de enlace, MACs (por ARP) y reglas de confianza.
    internal static partial class Red
    {
        /// La app la sustituye por la lectura real del SSID (API de Windows); aquí no hay dependencia de WinRT.
        public static Func<string?> ObtenerSsid { get; set; } = () => null;

        public static string? SsidActual()
        {
            try { return ObtenerSsid(); }
            catch (Exception) { return null; }
        }

        /// "aa-bb-cc-dd-ee-ff", "aabb.ccdd.eeff"… → "AA:BB:CC:DD:EE:FF". Si no es una MAC válida, se deja tal cual.
        public static string? NormalizarMac(string? mac)
        {
            if (string.IsNullOrWhiteSpace(mac)) return null;
            var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            if (hex.Length != 12) return mac.Trim().ToUpperInvariant();
            return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
        }

        [LibraryImport("iphlpapi.dll")]
        private static partial int SendARP(uint destino, uint origen, [Out] byte[] mac, ref int longitud);

        /// MAC de una IP de la red local (pregunta por ARP). Null si no responde.
        public static string? Mac(IPAddress ip)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) return null;
            try
            {
                var mac = new byte[6];
                int longitud = mac.Length;
                if (SendARP(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), 0, mac, ref longitud) != 0 || longitud != 6)
                    return null;
                return string.Join(":", mac.Select(b => b.ToString("X2")));
            }
            catch (Exception) { return null; }
        }

        /// Puerta de enlace IPv4 de la primera interfaz activa que tenga una.
        public static IPAddress? PuertaEnlace()
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var puerta = nic.GetIPProperties().GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (puerta is not null) return puerta;
            }
            return null;
        }

        /// MAC del router (identifica la red aunque no sea Wi-Fi o no se pueda leer el SSID).
        public static string? MacRouter() => PuertaEnlace() is IPAddress g ? Mac(g) : null;

        public static List<IPAddress> IpsLocales() =>
            NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();

        private static bool MismaMac(string? a, string? b) =>
            a is not null && b is not null && NormalizarMac(a) == NormalizarMac(b);

        /// Estamos en una red de confianza si alguna regla coincide en todo lo que indica (SSID y/o MAC del router).
        public static bool EnRedConfiable(IEnumerable<RedConfiable> redes, string? ssid, string? macRouter) =>
            redes.Any(r => (r.Ssid is not null || r.Mac is not null)
                           && (r.Ssid is null || string.Equals(r.Ssid, ssid, StringComparison.Ordinal))
                           && (r.Mac is null || MismaMac(r.Mac, macRouter)));

        /// Un dispositivo es de confianza si alguna regla coincide en todo lo que indica (SSID actual, MAC y/o IP).
        public static bool EsDispositivoConfiable(IEnumerable<DispositivoConfiable> dispositivos, IPAddress ip,
                                                  string? ssid, Func<string?> macDe)
        {
            string? mac = null;
            bool macLeida = false;
            foreach (var d in dispositivos)
            {
                if (d.Ssid is null && d.Mac is null && d.Ip is null) continue;
                if (d.Ssid is not null && !string.Equals(d.Ssid, ssid, StringComparison.Ordinal)) continue;
                if (d.Ip is not null && !(IPAddress.TryParse(d.Ip, out var regla) && regla.Equals(ip))) continue;
                if (d.Mac is not null)
                {
                    if (!macLeida) { mac = macDe(); macLeida = true; }
                    if (!MismaMac(d.Mac, mac)) continue;
                }
                return true;
            }
            return false;
        }
    }
}
