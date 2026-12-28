using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public class Release
    {
        public string Tag { get; set; }

        public List<ReleaseAsset> Assets { get; } = new List<ReleaseAsset>();
    }

    public class ReleaseAsset
    {
        public string Name { get; set; }

        public string DownloadUrl { get; set; }

        /// <summary>
        /// Size in bytes, or null if it is not known
        /// </summary>
        public long? Size { get; set; }

        /// <summary>
        /// SHA-256 hash in hexadecimal, or null if it is not known
        /// </summary>
        public string Sha256 { get; set; }
    }

    public interface IReleaseSource
    {
        /// <summary>
        /// Gets the latest release, not including pre-releases
        /// </summary>
        Task<Release> GetLatestReleaseAsync(RepositoryReference repository, CancellationToken cancellationToken);

        /// <summary>
        /// Downloads and verifies a release asset, resuming from what was already received if possible
        /// </summary>
        /// <param name="progress">Receives the number of bytes downloaded so far, including any from before resuming</param>
        Task DownloadAsync(ReleaseAsset asset, PartialDownload download, IProgress<long> progress, CancellationToken cancellationToken);
    }
}
