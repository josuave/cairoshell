using NuGet.Common;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// A NuGet package of an extension (.cairoext) or a library (.nupkg), as seen by one target framework
    /// </summary>
    internal sealed class NuGetPackage : IDisposable
    {
        private const string TranslationSuffix = ".resources.dll";

        // These only describe what is part of .NET itself
        private static readonly string[] PlatformPackages = { "NETStandard.Library", "Microsoft.NETCore.Platforms", "Microsoft.NETCore.Targets" };

        private readonly PackageArchiveReader _reader;

        public string Id { get; }

        public NuGetVersion Version { get; }

        public IReadOnlyList<string> Tags { get; }

        public IReadOnlyList<PackageRequirement> Dependencies { get; }

        /// <summary>
        /// Paths of the assemblies for the target framework, within the package
        /// </summary>
        public IReadOnlyList<string> Assemblies { get; }

        /// <summary>
        /// Whether there are no files for the target framework, although there are for others
        /// </summary>
        public bool IsIncompatible { get; }

        /// <summary>
        /// Whether some files depend on the version of Windows or type of processor. These can't be used from the Extensions folder.
        /// </summary>
        public bool HasRuntimeSpecificFiles { get; }

        /// <exception cref="ExtensionException">The package is damaged</exception>
        public NuGetPackage(string path, NuGetFramework framework)
        {
            try
            {
                _reader = new PackageArchiveReader(path);

                PackageIdentity identity = _reader.GetIdentity();
                Id = identity.Id;
                Version = identity.Version;
                Tags = (_reader.NuspecReader.GetTags() ?? "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);

                List<FrameworkSpecificGroup> libraries = _reader.GetLibItems().ToList();
                FrameworkSpecificGroup library = GetNearest(framework, libraries, l => l.TargetFramework);

                IsIncompatible = libraries.Count > 0 && library == null;
                HasRuntimeSpecificFiles = _reader.GetFiles("runtimes").Any(f => f.StartsWith("runtimes/win", StringComparison.OrdinalIgnoreCase));

                // Files in folders are translations, which can't be used from the top of the Extensions folder
                Assemblies = (library?.Items ?? new string[0]).Where(f => f.Split('/').Length == 3 &&
                    f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(TranslationSuffix, StringComparison.OrdinalIgnoreCase)).ToList();

                Dependencies = (GetNearest(framework, _reader.GetPackageDependencies(), d => d.TargetFramework)?.Packages ?? new PackageDependency[0])
                    .Where(d => !PlatformPackages.Contains(d.Id, StringComparer.OrdinalIgnoreCase) && !d.Exclude.Contains("Runtime", StringComparer.OrdinalIgnoreCase))
                    .Select(d => new PackageRequirement(d.Id, d.VersionRange)).ToList();

                // IDs are used as file names and in addresses
                if (!PackageIdValidator.IsValidPackageId(Id) || !Dependencies.All(d => PackageIdValidator.IsValidPackageId(d.Id)))
                {
                    throw new InvalidDataException("Invalid package ID");
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is PackagingException || e is ArgumentException || e is System.Xml.XmlException)
            {
                _reader?.Dispose();
                throw new ExtensionException(ExtensionError.CorruptDownload, Path.GetFileName(path), e);
            }
        }

        public void Extract(string assembly, string destination)
        {
            File.Delete(destination);
            _reader.ExtractFile(assembly, destination, NullLogger.Instance);
        }

        public void Dispose() => _reader.Dispose();

        private static T GetNearest<T>(NuGetFramework framework, IEnumerable<T> groups, Func<T, NuGetFramework> getFramework) where T : class
        {
            List<T> candidates = groups.Where(g => !getFramework(g).IsUnsupported).ToList();
            NuGetFramework nearest = new FrameworkReducer().GetNearest(framework, candidates.Select(getFramework));
            return nearest == null ? null : candidates.First(g => getFramework(g).Equals(nearest));
        }
    }
}
