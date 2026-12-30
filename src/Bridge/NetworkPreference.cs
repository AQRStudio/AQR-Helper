using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace AQRLiteHelper.Bridge
{
    /// <summary>
    /// Mono's HttpWebRequest tries DNS addresses in order with no IPv6 fallback
    /// timeout. r2.adofaiaqr.cn and the Bunny CDN hosts publish unreachable IPv6
    /// records on some networks, so a request can sit on IPv6 until its timeout.
    /// When the host has an IPv4 address, skip IPv6 so Mono tries IPv4 first; an
    /// IPv6-only host is left untouched. ServicePoint.BindIPEndPointDelegate returning
    /// null binds normally; rejecting IPv6 makes Mono's WebConnection try the next
    /// (IPv4) address.
    /// </summary>
    internal static class NetworkPreference
    {
        private static readonly string[] DownloadHosts =
        {
            "r2.adofaiaqr.cn",
            "aqr-file.adofaiaqr.cn",
            "aqr-file.b-cdn.net"
        };

        private static readonly BindIPEndPoint SkipIPv6 = SkipIPv6EndPoint;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, bool> HasIPv4Cache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static void PreferIPv4(Uri? uri)
        {
            if (uri != null)
            {
                PreferIPv4Host(uri);
            }

            foreach (var host in DownloadHosts)
            {
                PreferIPv4Host(new Uri("https://" + host + "/"));
            }
        }

        private static void PreferIPv4Host(Uri uri)
        {
            try
            {
                var servicePoint = ServicePointManager.FindServicePoint(uri);
                if (HasIPv4(uri.Host))
                {
                    if (!ReferenceEquals(servicePoint.BindIPEndPointDelegate, SkipIPv6))
                    {
                        servicePoint.BindIPEndPointDelegate = SkipIPv6;
                    }
                }
                else if (ReferenceEquals(servicePoint.BindIPEndPointDelegate, SkipIPv6))
                {
                    // IPv6-only environment: let Mono use the native address family.
                    servicePoint.BindIPEndPointDelegate = null;
                }
            }
            catch (Exception ex)
            {
                Main.Mod?.Logger.Warning($"无法设置 IPv4 优先：{ex.Message}");
            }
        }

        private static bool HasIPv4(string host)
        {
            lock (CacheLock)
            {
                if (HasIPv4Cache.TryGetValue(host, out var cached))
                {
                    return cached;
                }
            }

            bool result;
            try
            {
                var addresses = Dns.GetHostAddresses(host);
                result = Array.Exists(addresses, address => address.AddressFamily == AddressFamily.InterNetwork);
            }
            catch
            {
                // Let the normal resolver decide; do not cache a transient DNS failure.
                return false;
            }

            lock (CacheLock)
            {
                HasIPv4Cache[host] = result;
            }

            return result;
        }

        private static IPEndPoint SkipIPv6EndPoint(ServicePoint servicePoint, IPEndPoint remoteEndPoint, int retryCount)
        {
            if (remoteEndPoint.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // Mono's ServicePoint.CallEndPointDelegate swallows this and skips the address.
                throw new NotSupportedException("skip IPv6");
            }

            return null!;
        }
    }
}
