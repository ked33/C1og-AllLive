using System.Globalization;

namespace AllLive.UWP.Helper
{
    /// <summary>
    /// Pure policy checks for LAN-only Bilibili cookie sync. Kept free of WinRT types so it can be unit tested on .NET.
    /// </summary>
    internal static class LanSyncPolicy
    {
        public const int MaxFrameBytes = 64 * 1024;
        public const uint Pbkdf2Iterations = 20000;
        public const int MaxFailedAttempts = 5;
        public const string PairCodeAlphabet = "23456789abcdefghjkmnpqrstuvwxyz";

        public static bool IsLanIPv4(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var candidate = text.Trim();
            if (candidate.StartsWith("::ffff:", System.StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate.Substring(7);
            }

            var parts = candidate.Split('.');
            if (parts.Length != 4)
            {
                return false;
            }

            var octets = new int[4];
            for (var i = 0; i < 4; i++)
            {
                var part = parts[i];
                if (part.Length < 1 || part.Length > 3)
                {
                    return false;
                }
                if (part.Length > 1 && part[0] == '0')
                {
                    return false;
                }
                for (var j = 0; j < part.Length; j++)
                {
                    if (part[j] < '0' || part[j] > '9')
                    {
                        return false;
                    }
                }
                int value;
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value > 255)
                {
                    return false;
                }
                octets[i] = value;
            }

            if (octets[0] == 10) return true;                                      // 10.0.0.0/8 private
            if (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31) return true; // 172.16.0.0/12 private
            if (octets[0] == 192 && octets[1] == 168) return true;                  // 192.168.0.0/16 private
            if (octets[0] == 169 && octets[1] == 254) return true;                  // 169.254.0.0/16 link-local
            if (octets[0] == 127) return true;                                      // loopback only, never leaves host
            return false;
        }

        public static string NormalizePairCode(string code)
        {
            return (code ?? string.Empty).Trim().ToLowerInvariant();
        }

        public static bool IsValidPairCode(string code)
        {
            var normalized = NormalizePairCode(code);
            if (normalized.Length != 8)
            {
                return false;
            }
            for (var i = 0; i < normalized.Length; i++)
            {
                if (PairCodeAlphabet.IndexOf(normalized[i]) < 0)
                {
                    return false;
                }
            }
            return true;
        }

        public static bool TryParseLanEndpoint(string text, out string host, out int port)
        {
            host = null;
            port = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var value = text.Trim();
            if (value.IndexOf('/') >= 0 || value.IndexOf(' ') >= 0)
            {
                return false;
            }

            var separator = value.LastIndexOf(':');
            if (separator <= 0 || separator != value.IndexOf(':'))
            {
                return false;
            }

            var candidateHost = value.Substring(0, separator);
            var portText = value.Substring(separator + 1);
            if (!IsLanIPv4(candidateHost))
            {
                return false;
            }

            int parsedPort;
            if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out parsedPort) || parsedPort < 1 || parsedPort > 65535)
            {
                port = 0;
                return false;
            }

            port = parsedPort;
            host = candidateHost;
            return true;
        }
    }
}
