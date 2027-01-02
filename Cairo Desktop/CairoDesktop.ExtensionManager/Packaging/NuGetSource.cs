using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public interface INuGetSource
    {
        /// <returns>All versions of a package, or none if it doesn't exist</returns>
        Task<IReadOnlyList<NuGetVersion>> GetVersionsAsync(string id, CancellationToken cancellationToken);

        Task DownloadAsync(string id, NuGetVersion version, string path, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Gets packages from nuget.org
    /// </summary>
    public class NuGetSource : INuGetSource
    {
        // https://learn.microsoft.com/nuget/api/package-base-address-resource
        private const string BaseUrl = "https://api.nuget.org/v3-flatcontainer";

        private readonly HttpClient _client;

        public NuGetSource() : this(new HttpClientHandler()) { }

        public NuGetSource(HttpMessageHandler handler)
        {
            _client = new HttpClient(handler);
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("CairoDesktop");
        }

        public async Task<IReadOnlyList<NuGetVersion>> GetVersionsAsync(string id, CancellationToken cancellationToken)
        {
            byte[] json = await GetAsync($"{id.ToLowerInvariant()}/index.json", cancellationToken).ConfigureAwait(false);

            if (json == null)
            {
                return new NuGetVersion[0];
            }

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                return document.RootElement.GetProperty("versions").EnumerateArray().Select(v => NuGetVersion.Parse(v.GetString())).ToList();
            }
        }

        public async Task DownloadAsync(string id, NuGetVersion version, string path, CancellationToken cancellationToken)
        {
            string lowerId = id.ToLowerInvariant();
            string lowerVersion = version.ToNormalizedString().ToLowerInvariant();

            byte[] content = await GetAsync($"{lowerId}/{lowerVersion}/{lowerId}.{lowerVersion}.nupkg", cancellationToken).ConfigureAwait(false)
                ?? throw new ExtensionException(ExtensionError.LibraryNotFound, $"{id} {version}");
            File.WriteAllBytes(path, content);
        }

        /// <returns>The response, or null if it was not found</returns>
        private async Task<byte[]> GetAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                using (HttpResponseMessage response = await _client.GetAsync($"{BaseUrl}/{path}", cancellationToken).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new ExtensionException(ExtensionError.NuGetFailure, $"{(int)response.StatusCode} {response.ReasonPhrase}");
                    }

                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && (e is HttpRequestException || e is TaskCanceledException))
            {
                throw new ExtensionException(ExtensionError.NuGetFailure, (e.InnerException ?? e).Message.TrimEnd('.'), e);
            }
        }
    }
}
