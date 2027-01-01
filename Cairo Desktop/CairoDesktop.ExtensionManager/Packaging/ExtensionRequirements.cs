using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// What an extension needs that it doesn't include. Read from an optional file in its package, and kept in the manifest:
    /// <code>
    /// {
    ///   "nuget": { "Humanizer.Core": "2.14.1" },
    ///   "extensions": { "owner/repo": "1.2.0", "owner/repo/Extension.Name": "*" }
    /// }
    /// </code>
    /// Versions are NuGet version ranges, so "1.2.0" means 1.2.0 or later.
    /// </summary>
    public class ExtensionRequirements
    {
        public const string FileName = "cairo-extension.json";

        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        private static readonly Regex PackageIdPattern = new Regex(@"^\w+([.-]\w+)*$");

        /// <summary>
        /// Version ranges of packages from nuget.org, by package ID
        /// </summary>
        public Dictionary<string, string> NuGet { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Version ranges of other extensions, by repository and optionally name
        /// </summary>
        public Dictionary<string, string> Extensions { get; set; } = new Dictionary<string, string>();

        /// <exception cref="ExtensionException">The file isn't valid</exception>
        public static ExtensionRequirements Load(string path)
        {
            if (!File.Exists(path))
            {
                return new ExtensionRequirements();
            }

            try
            {
                ExtensionRequirements requirements = JsonSerializer.Deserialize<ExtensionRequirements>(File.ReadAllText(path), SerializerOptions);

                if (requirements?.NuGet != null && requirements.Extensions != null)
                {
                    // Report mistakes now, instead of when something else is installed
                    requirements.GetPackages();
                    requirements.GetExtensions();
                    return requirements;
                }
            }
            catch (Exception e) when (e is JsonException || e is FormatException)
            {
                throw new ExtensionException(ExtensionError.InvalidRequirements, FileName, e);
            }

            throw new ExtensionException(ExtensionError.InvalidRequirements, FileName);
        }

        public IReadOnlyList<PackageRequirement> GetPackages()
        {
            return NuGet.Select(r => PackageIdPattern.IsMatch(r.Key) && VersionRange.TryParse(r.Value ?? "", false, out VersionRange range)
                ? new PackageRequirement(r.Key, range)
                : throw new FormatException($"{r.Key}: {r.Value}")).ToList();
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
        private const string AnyVersion = "*";

        private readonly VersionRange _range;

        private bool IsAnyVersion => _range.IsFloating;

        public RepositoryReference Repository { get; }

        /// <summary>
        /// Name of the extension, or null if any from the repository is suitable
        /// </summary>
        public string Name { get; }

        private ExtensionDependency(RepositoryReference repository, string name, VersionRange range)
        {
            Repository = repository;
            Name = name;
            _range = range;
        }

        /// <param name="source">"owner/repo" or "owner/repo/Extension.Name"</param>
        public static bool TryParse(string source, string range, out ExtensionDependency dependency)
        {
            dependency = null;
            string[] parts = source.Split('/');

            if (parts.Length < 2 || parts.Length > 3 || parts.Any(string.IsNullOrWhiteSpace) ||
                !RepositoryReference.TryParse($"{parts[0]}/{parts[1]}", out RepositoryReference repository) ||
                !VersionRange.TryParse(range ?? "", true, out VersionRange versionRange) ||
                (versionRange.IsFloating && range.Trim() != AnyVersion))
            {
                return false;
            }

            dependency = new ExtensionDependency(repository, parts.Length == 3 ? parts[2] : null, versionRange);
            return true;
        }

        public bool IsSatisfiedBy(InstalledExtension extension)
        {
            return IsSatisfiedBy(extension.Name, extension.GetRepository(), extension.Version);
        }

        public bool IsSatisfiedBy(ExtensionPackage package)
        {
            return IsSatisfiedBy(package.Name, package.Repository, package.Version);
        }

        private bool IsSatisfiedBy(string name, RepositoryReference repository, string tag)
        {
            return repository != null && repository.IsSameAs(Repository) &&
                (Name == null || string.Equals(name, Name, StringComparison.OrdinalIgnoreCase)) &&
                IsInRange(tag);
        }

        private bool IsInRange(string tag)
        {
            if (IsAnyVersion)
            {
                // Releases don't have to be tagged with a version, but then nothing else can be required of them
                return true;
            }

            return NuGetVersion.TryParse(tag?.TrimStart('v', 'V'), out NuGetVersion version) && _range.Satisfies(version);
        }

        public override string ToString()
        {
            string source = Name == null ? Repository.ToString() : $"{Repository}/{Name}";
            return IsAnyVersion ? source : $"{source} {_range.PrettyPrint()}";
        }
    }
}
