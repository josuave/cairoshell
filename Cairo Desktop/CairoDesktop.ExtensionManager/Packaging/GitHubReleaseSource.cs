using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public class GitHubReleaseSource : IReleaseSource
    {
        private const string ApiUrl = "https://api.github.com";
        private const string Sha256Prefix = "sha256:";
        private const int DownloadBufferSize = 81920;

        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

        private readonly HttpClient _client;

        public GitHubReleaseSource() : this(new HttpClientHandler()) { }

        public GitHubReleaseSource(HttpMessageHandler handler)
        {
            _client = new HttpClient(handler)
            {
                // Requests are limited individually, because this doesn't apply while reading the body of a download
                Timeout = Timeout.InfiniteTimeSpan
            };
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("CairoDesktop");
        }

        public async Task<Release> GetLatestReleaseAsync(RepositoryReference repository, CancellationToken cancellationToken)
        {
            string repositoryUrl = $"{ApiUrl}/repos/{repository.Owner}/{repository.Name}";
            string json = await GetJsonAsync($"{repositoryUrl}/releases/latest", cancellationToken).ConfigureAwait(false);

            if (json == null)
            {
                // Either the repository doesn't exist, or it has no releases
                bool repositoryExists = await GetJsonAsync(repositoryUrl, cancellationToken).ConfigureAwait(false) != null;
                throw new ExtensionException(repositoryExists ? ExtensionError.NoRelease : ExtensionError.RepositoryNotFound, repository.ToString());
            }

            return ParseRelease(json);
        }

        public async Task DownloadAsync(ReleaseAsset asset, PartialDownload download, IProgress<long> progress, CancellationToken cancellationToken)
        {
            if (download.IsComplete)
            {
                return;
            }

            if (download.ETag == null || !await TryDownloadAsync(asset, download, download.BytesReceived, progress, cancellationToken).ConfigureAwait(false))
            {
                download.Reset();
                await TryDownloadAsync(asset, download, 0, progress, cancellationToken).ConfigureAwait(false);
            }

            if ((asset.Size != null && asset.Size != download.BytesReceived) ||
                (asset.Sha256 != null && !asset.Sha256.Equals(GetSha256(download.FilePath), StringComparison.OrdinalIgnoreCase)))
            {
                download.Reset();
                throw new ExtensionException(ExtensionError.CorruptDownload, asset.Name);
            }

            download.IsComplete = true;
        }

        /// <returns>False if the download can't be continued from the offset and must be started again</returns>
        private Task<bool> TryDownloadAsync(ReleaseAsset asset, PartialDownload download, long offset, IProgress<long> progress, CancellationToken cancellationToken)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);

            if (offset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
            }

            return SendAsync(request, StallTimeout, cancellationToken, async (response, timeoutSource) =>
            {
                string eTag = response.Headers.ETag?.IsWeak == false ? response.Headers.ETag.Tag : null;

                if (offset > 0 && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                    (response.StatusCode == HttpStatusCode.PartialContent && (eTag != download.ETag || response.Content.Headers.ContentRange?.From != offset))))
                {
                    return false;
                }

                EnsureSuccess(response);

                // The server may send the whole file even though only the rest was requested
                bool isResuming = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                long received = isResuming ? offset : 0;
                download.ETag = eTag;

                using (Stream source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var destination = new FileStream(download.FilePath, isResuming ? FileMode.Append : FileMode.Create, FileAccess.Write))
                {
                    var buffer = new byte[DownloadBufferSize];
                    var sinceReport = Stopwatch.StartNew();
                    int count;

                    progress?.Report(received);

                    while ((count = await ReadAsync(source, buffer, timeoutSource.Token).ConfigureAwait(false)) > 0)
                    {
                        // There's no limit on how long a download takes, as long as it doesn't stop
                        timeoutSource.CancelAfter(StallTimeout);

                        destination.Write(buffer, 0, count);
                        received += count;

                        if (received > asset.Size)
                        {
                            break;
                        }

                        if (sinceReport.Elapsed >= ProgressInterval)
                        {
                            progress?.Report(received);
                            sinceReport.Restart();
                        }
                    }
                }

                timeoutSource.Token.ThrowIfCancellationRequested();

                if (received < asset.Size)
                {
                    // Not every version of .NET fails when the connection is closed early
                    throw new HttpRequestException($"{received} / {asset.Size}");
                }

                progress?.Report(received);
                return true;
            });
        }

        private static async Task<int> ReadAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
        {
            try
            {
                return await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException e)
            {
                // Tell a lost connection apart from a problem with the destination
                throw new HttpRequestException(e.Message, e);
            }
        }

        private static Release ParseRelease(string json)
        {
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                var release = new Release { Tag = document.RootElement.GetProperty("tag_name").GetString() };

                foreach (JsonElement asset in document.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string digest = asset.TryGetProperty("digest", out JsonElement element) ? element.GetString() : null;

                    release.Assets.Add(new ReleaseAsset
                    {
                        Name = asset.GetProperty("name").GetString(),
                        DownloadUrl = asset.GetProperty("browser_download_url").GetString(),
                        Size = asset.TryGetProperty("size", out element) ? element.GetInt64() : (long?)null,
                        Sha256 = digest?.StartsWith(Sha256Prefix, StringComparison.OrdinalIgnoreCase) == true ? digest.Substring(Sha256Prefix.Length) : null
                    });
                }

                return release;
            }
        }

        /// <returns>The response, or null if it was not found</returns>
        private Task<string> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            return SendAsync(new HttpRequestMessage(HttpMethod.Get, url), RequestTimeout, cancellationToken, async (response, timeoutSource) =>
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                // GitHub uses either status when the hourly limit for the user's IP address is reached
                if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                {
                    throw new ExtensionException(ExtensionError.RateLimited);
                }

                EnsureSuccess(response);

                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            });
        }

        private static void EnsureSuccess(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new ExtensionException(ExtensionError.NetworkFailure, $"{(int)response.StatusCode} {response.ReasonPhrase}");
            }
        }

        /// <param name="read">Reads the response. It may extend the timeout by using the source it is given.</param>
        private async Task<T> SendAsync<T>(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken,
            Func<HttpResponseMessage, CancellationTokenSource, Task<T>> read)
        {
            using (request)
            using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);

                try
                {
                    using (HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false))
                    {
                        // .NET Framework doesn't observe cancellation while reading a response, but does fail if it is disposed
                        using (timeoutSource.Token.Register(response.Dispose))
                        {
                            return await read(response, timeoutSource).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception e) when (!(e is ExtensionException) && !cancellationToken.IsCancellationRequested &&
                    (e is HttpRequestException || timeoutSource.IsCancellationRequested || (e is IOException && e.InnerException != null)))
                {
                    throw new ExtensionException(ExtensionError.NetworkFailure, (e.InnerException ?? e).Message.TrimEnd('.'), e);
                }
            }
        }

        private static string GetSha256(string path)
        {
            using (var sha256 = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return string.Concat(sha256.ComputeHash(stream).Select(b => b.ToString("x2")));
            }
        }
    }
}
