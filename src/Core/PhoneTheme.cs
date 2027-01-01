using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace vShell.Core
{
    /// <summary>
    /// A paired phone follows vShell's theme: GET /theme?nonce=...&amp;sign=... on the same small web server as the notifications
    /// (NotifyListener). Read-only, colours and the widget style only, off until it's switched on, with a key of its own (not the
    /// notifications' token). The key is only ever in the pairing code: both sides prove they have it by signing (HMAC-SHA256, hex), so
    /// a phone asking on somebody else's network gives nothing away, and knows an answer that isn't from this PC.
    ///   sign of the question = HMAC(key, "vshell-theme-ask\n" + nonce)
    ///   answer = {"ok":true,"v":1,"theme":"{...}","sign":HMAC(key, "vshell-theme-answer\n" + nonce + "\n" + theme)} - theme is a JSON text, signed as it is
    /// </summary>
    public static class PhoneTheme
    {
        static readonly object Gate = new object();
        static string _key = "", _theme = "";

        /// <summary>The key (plain) and the theme as JSON; an empty key = off.</summary>
        public static void Configure(string key, string themeJson)
        {
            lock (Gate) { _key = key ?? ""; _theme = themeJson ?? ""; }
        }

        public static bool On { get { lock (Gate) return _key.Length > 0; } }

        public static string NewKey()
        {
            byte[] b = new byte[32];
            RandomNumberGenerator.Fill(b);
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        public static string Sign(string key, string text)
        {
            return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        /// <summary>The answer to GET /theme (args = its query).</summary>
        public static void Answer(string method, IDictionary<string, string> args, out int code, out string body)
        {
            string key, theme;
            lock (Gate) { key = _key; theme = _theme; }
            if (key.Length == 0) { code = 404; body = "{\"ok\":false,\"error\":\"not switched on\"}"; return; }
            string nonce, sign;
            args.TryGetValue("nonce", out nonce);
            args.TryGetValue("sign", out sign);
            if (method != "GET" || !GoodNonce(nonce)) { code = 400; body = "{\"ok\":false,\"error\":\"GET with a nonce of 16 to 64 letters and digits\"}"; return; }
            byte[] got = Encoding.UTF8.GetBytes((sign ?? "").ToLowerInvariant()), want = Encoding.UTF8.GetBytes(Sign(key, "vshell-theme-ask\n" + nonce));
            if (got.Length != want.Length || !CryptographicOperations.FixedTimeEquals(got, want)) { code = 401; body = "{\"ok\":false,\"error\":\"not paired\"}"; return; }
            code = 200;
            body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["ok"] = true, ["v"] = 1, ["theme"] = theme, ["sign"] = Sign(key, "vshell-theme-answer\n" + nonce + "\n" + theme),
            });
        }

        static bool GoodNonce(string n)
        {
            if (n == null || n.Length < 16 || n.Length > 64) return false;
            foreach (char c in n) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c == '-' || c == '_')) return false;
            return true;
        }

        /// <summary>What the pairing code says: where this PC is, its name, and the key.</summary>
        public static string PairText(string address, int port, string key, string pc)
        {
            return "vshell://phone-theme?v=1&a=" + address + "&p=" + port + "&k=" + key + "&n=" + Uri.EscapeDataString(pc ?? "");
        }

        /// <summary>This PC's address on the home network: the adapter with a way out (a gateway), not a virtual switch; null when there is none.</summary>
        public static string Address()
        {
            try
            {
                string best = null;
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties p = n.GetIPProperties();
                    bool gateway = false;
                    foreach (GatewayIPAddressInformation g in p.GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gateway = true;
                    if (!gateway) continue;
                    bool real = n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    foreach (UnicastIPAddressInformation a in p.UnicastAddresses)
                    {
                        if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (real) return a.Address.ToString();
                        if (best == null) best = a.Address.ToString();
                    }
                }
                return best;
            }
            catch { return null; }
        }
    }
}
