using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// What an extension needs that it doesn't include. Read from the .nuspec of its package, and kept in the manifest.
    /// Dependencies are from nuget.org, unless the package has a tag that says which GitHub repository releases one:
    /// <code>
    /// &lt;tags>Contoso.Clock@contoso/cairo-tools&lt;/tags>
    /// </code>
    /// A tag without a matching dependency allows any version.
    /// </summary>
    public class ExtensionRequirements
    {
        private const string AnyVersion = "*";

        /// <summary>
        /// Version ranges of packages from nuget.org, by package ID
        /// </summary>
        public Dictionary<string, string> NuGet { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Version ranges of other extensions, by repository and name: owner/repo/Extension.Name
        /// </summary>
        public Dictionary<string, string> Extensions { get; set; } = new Dictionary<string, string>();

        /// <exception cref="ExtensionException">A tag isn't valid</exception>
        internal static ExtensionRequirements FromPackage(NuGetPackage package)
        {
            var requirements = new ExtensionRequirements();
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string tag in package.Tags.Where(t => t.Contains("@")))
            {
                string[] parts = tag.Split('@');
                string source = $"{parts[1]}/{parts[0]}";

                // Ignoring a mistake would get the package from nuget.org instead, where it could be someone else's
                if (parts.Length != 2 || sources.ContainsKey(parts[0]) || !ExtensionDependency.TryParse(source, AnyVersion, out _))
                {
                    throw new ExtensionException(ExtensionError.InvalidRequirements, tag);
                }

                sources.Add(parts[0], source);
                requirements.Extensions.Add(source, AnyVersion);
            }

            foreach (PackageRequirement dependency in package.Dependencies)
            {
                if (sources.TryGetValue(dependency.Id, out string source))
                {
                    requirements.Extensions[source] = dependency.Range.ToNormalizedString();
                }
                else
                {
                    requirements.NuGet[dependency.Id] = dependency.Range.ToNormalizedString();
                }
            }

            return requirements;
        }

        public IReadOnlyList<PackageRequirement> GetPackages()
        {
            return NuGet.Select(r => new PackageRequirement(r.Key, VersionRange.Parse(r.Value))).ToList();
        }

        public IReadOnlyList<ExtensionDependency> GetExtensions()
        {
            return Extensions.Select(r => ExtensionDependency.TryParse(r.Key, r.Value, out ExtensionDependency dependency)
                ? dependency
                : throw new FormatException($"{r.Key}: {r.Value}")).ToList();
        }
    }

    public class PackageRequirement
    {
        public string Id { get; }

        public VersionRange Range { get; }

        public PackageRequirement(string id, VersionRange range)
        {
            Id = id;
            Range = range;
        }
    }

    /// <summary>
    /// Another extension that has to be installed and enabled for one to work
    /// </summary>
    public class ExtensionDependency
    {
        private readonly VersionRange _range;

        private bool IsAnyVersion => _range.IsFloating;

        public RepositoryReference Repository { get; }

        public string Name { get; }

        private ExtensionDependency(RepositoryReference repository, string name, VersionRange range)
        {
            Repository = repository;
            Name = name;
            _range = range;
        }

        /// <param name="source">"owner/repo/Extension.Name"</param>
        public static bool TryParse(string source, string range, out ExtensionDependency dependency)
        {
            dependency = null;
            string[] parts = source.Split('/');

            if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace) ||
                !RepositoryReference.TryParse($"{parts[0]}/{parts[1]}", out RepositoryReference repository) ||
                !VersionRange.TryParse(range, out VersionRange versionRange))
            {
                return false;
            }

            dependency = new ExtensionDependency(repository, parts[2], versionRange);
            return true;
        }

        public bool IsSatisfiedBy(InstalledExtension extension)
        {
            return IsSatisfiedBy(extension.Name, extension.GetRepository(), extension.PackageVersion ?? extension.Version);
        }

        public bool IsSatisfiedBy(ExtensionPackage package)
        {
            return IsSatisfiedBy(package.Name, package.Repository, package.PackageVersion ?? package.Version);
        }

        private bool IsSatisfiedBy(string name, RepositoryReference repository, string version)
        {
            return repository != null && repository.IsSameAs(Repository) &&
                string.Equals(name, Name, StringComparison.OrdinalIgnoreCase) &&
                IsInRange(version);
        }

        private bool IsInRange(string installed)
        {
            if (IsAnyVersion)
            {
                // Extensions in a .zip might not have a version, but then nothing else can be required of them
                return true;
            }

            return NuGetVersion.TryParse(installed?.TrimStart('v', 'V'), out NuGetVersion version) && _range.Satisfies(version);
        }

        public override string ToString()
        {
            return IsAnyVersion ? $"{Name} ({Repository})" : $"{Name} {_range.PrettyPrint()} ({Repository})";
        }
    }
}
