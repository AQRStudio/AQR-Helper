using System;
using System.Net;
using System.Net.Sockets;

namespace AQRLiteHelper.Bridge
{
    /// <summary>
    /// Mono's HttpWebRequest tries DNS addresses in order with no IPv6 fallback
    /// timeout. r2.adofaiaqr.cn and the Bunny CDN hosts publish unreachable IPv6
    /// records on some networks, so a request can sit on IPv6 until its timeout.
    /// ServicePoint.BindIPEndPointDelegate returning null binds normally; for IPv6 we
    /// reject the address, causing Mono's WebConnection to try the next (IPv4) one.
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
                if (!ReferenceEquals(servicePoint.BindIPEndPointDelegate, SkipIPv6))
                {
                    servicePoint.BindIPEndPointDelegate = SkipIPv6;
                }
            }
            catch (Exception ex)
            {
                Main.Mod?.Logger.Warning($"无法设置 IPv4 优先：{ex.Message}");
            }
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
