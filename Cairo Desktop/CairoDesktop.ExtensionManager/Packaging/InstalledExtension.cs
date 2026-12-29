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
        /// Owner of the GitHub repository, or null if the extension was installed from a file
        /// </summary>
        public string Owner { get; set; }

        /// <summary>
        /// Name of the GitHub repository, or null if the extension was installed from a file
        /// </summary>
        public string Repo { get; set; }

        /// <summary>
        /// Paths of the files that belong to the extension, relative to the Extensions folder
        /// </summary>
        public List<string> Files { get; set; } = new List<string>();

        public RepositoryReference GetRepository()
        {
            return string.IsNullOrEmpty(Owner) || string.IsNullOrEmpty(Repo) ? null : new RepositoryReference(Owner, Repo);
        }
    }
}
