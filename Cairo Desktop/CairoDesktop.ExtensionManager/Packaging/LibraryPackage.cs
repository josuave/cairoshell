using NuGet.Frameworks;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// A downloaded NuGet package (.nupkg), as seen by one target framework
    /// </summary>
    internal class LibraryPackage
    {
        private const string TranslationSuffix = ".resources.dll";

        // These only describe what is part of .NET itself
        private static readonly string[] PlatformPackages = { "NETStandard.Library", "Microsoft.NETCore.Platforms", "Microsoft.NETCore.Targets" };

        private readonly string _path;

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
        public LibraryPackage(string path, NuGetFramework framework)
        {
            _path = path;

            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(path))
                {
                    List<string> entries = archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();

                    ILookup<NuGetFramework, string> libraries = entries
                        .Where(e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.Split('/').Length >= 3)
                        .ToLookup(e => NuGetFramework.ParseFolder(Uri.UnescapeDataString(e.Split('/')[1])));
                    NuGetFramework nearest = GetNearest(framework, libraries.Select(l => l.Key));

                    IsIncompatible = libraries.Count > 0 && nearest == null;
                    HasRuntimeSpecificFiles = entries.Any(e => e.StartsWith("runtimes/win", StringComparison.OrdinalIgnoreCase));
                    Assemblies = nearest == null
                        ? new List<string>()
                        : libraries[nearest].Where(e => e.Split('/').Length == 3 && e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                            !e.EndsWith(TranslationSuffix, StringComparison.OrdinalIgnoreCase)).ToList();

                    ZipArchiveEntry nuspec = archive.Entries.First(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) && e.FullName.IndexOf('/') < 0);

                    using (Stream stream = nuspec.Open())
                    {
                        Dependencies = ReadDependencies(XDocument.Load(stream), framework);
                    }
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is InvalidOperationException || e is XmlException || e is ArgumentException)
            {
                throw new ExtensionException(ExtensionError.CorruptDownload, Path.GetFileName(path), e);
            }
        }

        public void Extract(string assembly, string destination)
        {
            using (ZipArchive archive = ZipFile.OpenRead(_path))
            {
                archive.Entries.First(e => e.FullName.Replace('\\', '/') == assembly).ExtractToFile(destination, true);
            }
        }

        private static IReadOnlyList<PackageRequirement> ReadDependencies(XDocument nuspec, NuGetFramework framework)
        {
            // The XML namespace depends on the version of NuGet that created the package
            XElement dependencies = nuspec.Root.Elements().First(e => e.Name.LocalName == "metadata")
                .Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies");

            if (dependencies == null)
            {
                return new PackageRequirement[0];
            }

            var groups = dependencies.Elements().Where(e => e.Name.LocalName == "group")
                .ToLookup(e => e.Attribute("targetFramework") is XAttribute target ? NuGetFramework.Parse(target.Value) : NuGetFramework.AnyFramework);
            NuGetFramework nearest = GetNearest(framework, groups.Select(g => g.Key));
            IEnumerable<XElement> parents = groups.Count == 0 ? new[] { dependencies } : nearest == null ? new XElement[0] : groups[nearest];

            return parents.Elements().Where(e => e.Name.LocalName == "dependency")
                .Select(e => new PackageRequirement(e.Attribute("id")?.Value ?? throw new InvalidDataException(), VersionRange.Parse(e.Attribute("version")?.Value ?? "0.0.0")))
                .Where(d => !PlatformPackages.Contains(d.Id, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        private static NuGetFramework GetNearest(NuGetFramework framework, IEnumerable<NuGetFramework> candidates)
        {
            return new FrameworkReducer().GetNearest(framework, candidates.Where(c => !c.IsUnsupported));
        }
    }
}
