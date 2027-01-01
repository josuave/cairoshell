using System.Collections.Generic;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Record of an extension that was installed by the Extension Manager. Serialized to the manifest.
    /// </summary>
    public class InstalledExtension
    {
        public string Name { get; set; }

        /// <summary>
        /// Release tag, or null if the extension was installed from a file
        /// </summary>
        public string Version { get; set; }

        /// <summary>
        /// Version in the NuGet package, or null if the extension was installed from a .zip or .dll
        /// </summary>
        public string PackageVersion { get; set; }

        /// <summary>
        /// Owner of the GitHub repository, or null if the extension was installed from a file
        /// </summary>
        public string Owner { get; set; }

        /// <summary>
        /// Name of the GitHub repository, or null if the extension was installed from a file
        /// </summary>
        public string Repo { get; set; }

        /// <summary>
        /// Names of the files in the Extensions folder that belong to the extension
        /// </summary>
        public List<string> Files { get; set; } = new List<string>();

        /// <summary>
        /// What the extension needs that it doesn't include. Null if it was installed before this was recorded.
        /// </summary>
        public ExtensionRequirements Requires { get; set; }

        public IReadOnlyList<PackageRequirement> GetRequiredPackages() => Requires?.GetPackages() ?? new PackageRequirement[0];

        public IReadOnlyList<ExtensionDependency> GetRequiredExtensions() => Requires?.GetExtensions() ?? new ExtensionDependency[0];

        public RepositoryReference GetRepository()
        {
            return string.IsNullOrEmpty(Owner) || string.IsNullOrEmpty(Repo) ? null : new RepositoryReference(Owner, Repo);
        }
    }
}
