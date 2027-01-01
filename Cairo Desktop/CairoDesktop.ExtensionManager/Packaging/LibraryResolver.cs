using NuGet.Frameworks;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Chooses one version of each NuGet package that suits everything that needs it, since all extensions share a folder.
    /// Like NuGet, this prefers the lowest suitable version, except that a version which is already installed is kept if possible.
    /// </summary>
    internal sealed class LibraryResolver : IDisposable
    {
        private const int MaxAttempts = 50;

        private readonly INuGetSource _source;
        private readonly NuGetFramework _framework;
        private readonly string _downloadFolder;
        private readonly List<NuGetPackage> _openPackages = new List<NuGetPackage>();
        private readonly Dictionary<string, InstalledLibrary> _installed;
        private readonly Dictionary<string, IReadOnlyList<NuGetVersion>> _versions = new Dictionary<string, IReadOnlyList<NuGetVersion>>(StringComparer.OrdinalIgnoreCase);

        public LibraryResolver(INuGetSource source, NuGetFramework framework, IEnumerable<InstalledLibrary> installed, string downloadFolder)
        {
            _source = source;
            _framework = framework;
            _installed = installed.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
            _downloadFolder = downloadFolder;
        }

        /// <exception cref="ExtensionException">There is no suitable version of a package, or it can't be downloaded</exception>
        public async Task<IReadOnlyCollection<ResolvedLibrary>> ResolveAsync(IReadOnlyCollection<InstalledExtension> extensions, CancellationToken cancellationToken)
        {
            var chosen = new Dictionary<string, ResolvedLibrary>(StringComparer.OrdinalIgnoreCase);

            // Choosing another version can change what else is needed, so repeat until nothing changes
            for (int i = 0; i < MaxAttempts; i++)
            {
                var next = new Dictionary<string, ResolvedLibrary>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, List<Request>> requests = GetRequests(extensions, chosen);

                foreach (KeyValuePair<string, List<Request>> package in requests)
                {
                    NuGetVersion version = await ChooseVersionAsync(package.Key, package.Value, cancellationToken).ConfigureAwait(false);

                    next[package.Key] = chosen.TryGetValue(package.Key, out ResolvedLibrary existing) && existing.Version == version
                        ? existing
                        : await GetLibraryAsync(package.Key, version, cancellationToken).ConfigureAwait(false);
                }

                if (next.Count == chosen.Count && next.All(n => chosen.TryGetValue(n.Key, out ResolvedLibrary library) && library == n.Value))
                {
                    return chosen.Values;
                }

                chosen = next;
            }

            throw new ExtensionException(ExtensionError.LibraryConflict, string.Join(", ", chosen.Keys), "");
        }

        private static Dictionary<string, List<Request>> GetRequests(IEnumerable<InstalledExtension> extensions, Dictionary<string, ResolvedLibrary> chosen)
        {
            var requests = new Dictionary<string, List<Request>>(StringComparer.OrdinalIgnoreCase);
            var remaining = new Queue<Request>(extensions.SelectMany(e => e.GetRequiredPackages().Select(p => new Request(e.Name, p))));

            while (remaining.Count > 0)
            {
                Request request = remaining.Dequeue();
                string id = request.Package.Id;

                if (requests.TryGetValue(id, out List<Request> existing))
                {
                    existing.Add(request);
                    continue;
                }

                requests[id] = new List<Request> { request };

                if (chosen.TryGetValue(id, out ResolvedLibrary library))
                {
                    foreach (PackageRequirement dependency in library.Dependencies)
                    {
                        remaining.Enqueue(new Request(library.Id, dependency));
                    }
                }
            }

            return requests;
        }

        private async Task<NuGetVersion> ChooseVersionAsync(string id, IReadOnlyCollection<Request> requests, CancellationToken cancellationToken)
        {
            if (_installed.TryGetValue(id, out InstalledLibrary installed))
            {
                NuGetVersion installedVersion = NuGetVersion.Parse(installed.Version);

                if (requests.All(r => r.Package.Range.Satisfies(installedVersion)))
                {
                    return installedVersion;
                }
            }

            if (!_versions.TryGetValue(id, out IReadOnlyList<NuGetVersion> versions))
            {
                versions = await _source.GetVersionsAsync(id, cancellationToken).ConfigureAwait(false);
                _versions[id] = versions;
            }

            // Only use a pre-release if one was asked for
            bool allowPrerelease = requests.Any(r => r.Package.Range.MinVersion?.IsPrerelease == true);
            NuGetVersion version = versions.Where(v => allowPrerelease || !v.IsPrerelease)
                .OrderBy(v => v).FirstOrDefault(v => requests.All(r => r.Package.Range.Satisfies(v)));

            if (version != null)
            {
                return version;
            }

            if (requests.Count == 1)
            {
                throw new ExtensionException(ExtensionError.LibraryNotFound, $"{id} {requests.First().Package.Range.PrettyPrint()}");
            }

            throw new ExtensionException(ExtensionError.LibraryConflict, id,
                string.Join(", ", requests.Select(r => $"{r.RequestedBy} {r.Package.Range.PrettyPrint()}")));
        }

        private async Task<ResolvedLibrary> GetLibraryAsync(string id, NuGetVersion version, CancellationToken cancellationToken)
        {
            if (_installed.TryGetValue(id, out InstalledLibrary installed) && NuGetVersion.Parse(installed.Version) == version)
            {
                return new ResolvedLibrary(installed);
            }

            Directory.CreateDirectory(_downloadFolder);
            string path = Path.Combine(_downloadFolder, $"{id}.{version.ToNormalizedString()}.nupkg");

            if (!File.Exists(path))
            {
                await _source.DownloadAsync(id, version, path, cancellationToken).ConfigureAwait(false);
            }

            var package = new NuGetPackage(path, _framework);
            _openPackages.Add(package);
            return new ResolvedLibrary(id, version, package);
        }

        /// <summary>
        /// Closes the packages that were downloaded. Extract their files first.
        /// </summary>
        public void Dispose() => _openPackages.ForEach(p => p.Dispose());

        private class Request
        {
            public string RequestedBy { get; }

            public PackageRequirement Package { get; }

            public Request(string requestedBy, PackageRequirement package)
            {
                RequestedBy = requestedBy;
                Package = package;
            }
        }
    }

    internal class ResolvedLibrary
    {
        public string Id { get; }

        public NuGetVersion Version { get; }

        public IReadOnlyList<PackageRequirement> Dependencies { get; }

        /// <summary>
        /// The existing record, or null if this version isn't installed yet
        /// </summary>
        public InstalledLibrary Installed { get; }

        /// <summary>
        /// The downloaded package, or null if this version is already installed
        /// </summary>
        public NuGetPackage Package { get; }

        public ResolvedLibrary(InstalledLibrary installed)
        {
            Id = installed.Id;
            Version = NuGetVersion.Parse(installed.Version);
            Dependencies = installed.Dependencies.Select(d => new PackageRequirement(d.Key, VersionRange.Parse(d.Value))).ToList();
            Installed = installed;
        }

        public ResolvedLibrary(string id, NuGetVersion version, NuGetPackage package)
        {
            Id = id;
            Version = version;
            Dependencies = package.Dependencies;
            Package = package;
        }
    }
}
