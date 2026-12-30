using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace AQRLiteHelper.Bridge
{
    /// <summary>Identity of a remote file: its ETag (content fingerprint) and size.</summary>
    internal sealed class RemoteFileInfo
    {
        public RemoteFileInfo(string eTag, long size, Uri? rangeTarget = null)
        {
            ETag = eTag;
            Size = size;
            RangeTarget = rangeTarget;
        }

        public string ETag { get; }

        public long Size { get; }
        public Uri? RangeTarget { get; }
    }

    internal static class AssetDownloader
    {
        private const int BufferSize = 81920;

        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

        private static readonly HttpClient Client = CreateClient();

        /// <param name="connections">
        /// Parallel connections to use. Values above 1 use <see cref="SegmentedDownloader"/>
        /// when the server supports Range requests; otherwise, or if segments keep
        /// failing, the file is downloaded again over a single connection.
        /// </param>
        public static async Task<(bool Success, string Path, string Message)> DownloadAsync(
            string url,
            string directory,
            string fileName,
            int connections,
            CancellationToken cancellationToken,
            Action<long, long>? progress = null,
            RemoteFileInfo? probe = null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                return (false, string.Empty, "下载地址必须使用 HTTPS。");
            }

            var safeFileName = NormalizeFileName(fileName);
            var targetPath = Path.Combine(directory, safeFileName);
            var temporaryPath = targetPath + $".{Guid.NewGuid():N}.part";

            try
            {
                Directory.CreateDirectory(directory);

                var completed = false;
                if (connections > 1)
                {
                    try
                    {
                        completed = await SegmentedDownloader.TryDownloadAsync(
                            Client, uri, temporaryPath, connections, cancellationToken, progress, probe).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        Main.Mod?.Logger.Warning($"多线程下载失败，改用单线程重新下载：{ex.Message}");
                        TryDelete(temporaryPath);
                    }
                }

                if (!completed)
                {
                    await SingleDownloadAsync(uri, temporaryPath, cancellationToken, progress).ConfigureAwait(false);
                }

                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }

                File.Move(temporaryPath, targetPath);
                return (true, targetPath, string.Empty);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryDelete(temporaryPath);
                return (false, string.Empty, "等待文件服务器响应超时，请稍后重试。");
            }
            catch (Exception ex)
            {
                TryDelete(temporaryPath);
                return (false, string.Empty, ex.Message);
            }
        }

        /// <summary>
        /// Requests the first byte of <paramref name="url"/> to learn the file's ETag and
        /// total size without downloading it. Returns null when the server answers with
        /// an error status; throws when it cannot be reached (e.g. offline).
        /// </summary>
        public static async Task<RemoteFileInfo?> ProbeAsync(string url, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }

            return await ProbeAsync(Client, uri, cancellationToken).ConfigureAwait(false);
        }

        internal static async Task<RemoteFileInfo?> ProbeAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
        {
            NetworkPreference.PreferIPv4(uri);
            Main.Mod?.Logger.Log($"下载探测：{uri.Host}，等待文件服务器响应（10 秒）。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ProbeTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var target = response.RequestMessage?.RequestUri ?? uri;
            NetworkPreference.PreferIPv4(target);
            Main.Mod?.Logger.Log($"下载探测：{target.Host} 返回 HTTP {(int)response.StatusCode}。");
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var size = response.StatusCode == HttpStatusCode.PartialContent
                ? response.Content.Headers.ContentRange?.Length ?? -1L
                : response.Content.Headers.ContentLength ?? -1L;
            var range = response.Content.Headers.ContentRange;
            var supportsRanges = response.StatusCode == HttpStatusCode.PartialContent && size > 0
                && range?.From == 0 && range.To == 0 && target.Scheme == Uri.UriSchemeHttps;
            return new RemoteFileInfo(response.Headers.ETag?.Tag ?? string.Empty, size, supportsRanges ? target : null);
        }

        private static async Task SingleDownloadAsync(
            Uri uri,
            string path,
            CancellationToken cancellationToken,
            Action<long, long>? progress)
        {
            NetworkPreference.PreferIPv4(uri);
            Main.Mod?.Logger.Log($"单线程下载：{uri.Host}，等待响应头（30 秒）。");
            using var headers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headers.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, headers.Token)
                .ConfigureAwait(false);
            headers.CancelAfter(Timeout.Infinite);
            Main.Mod?.Logger.Log($"单线程下载：收到 HTTP {(int)response.StatusCode}。");
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength ?? -1L;
            progress?.Invoke(0L, totalBytes);

            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[BufferSize];
            long receivedBytes = 0;
            int bytesRead;
            while ((bytesRead = await SegmentedDownloader.ReadWithStallTimeoutAsync(input, buffer, response, cancellationToken)
                       .ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                receivedBytes += bytesRead;
                progress?.Invoke(receivedBytes, totalBytes);
            }

            if (totalBytes >= 0 && receivedBytes != totalBytes)
                throw new IOException("谱面文件下载不完整。");
            progress?.Invoke(receivedBytes, totalBytes);
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(5)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AQR-Helper/1.0");
            return client;
        }

        private static string NormalizeFileName(string fileName)
        {
            var name = Path.GetFileName(fileName?.Trim());
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "level.zip";
            }

            foreach (var invalidChar in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalidChar, '_');
            }

            var extension = Path.GetExtension(name);
            if (!extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".adozip", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".adofai", StringComparison.OrdinalIgnoreCase))
            {
                name += ".zip";
            }

            return name;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }
    }
}
