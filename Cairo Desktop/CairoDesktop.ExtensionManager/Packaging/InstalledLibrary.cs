using System.Collections.Generic;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Record of a NuGet package that was installed because extensions need it. Serialized to the manifest.
    /// </summary>
    public class InstalledLibrary
    {
        public string Id { get; set; }

        public string Version { get; set; }

        /// <summary>
        /// Names of the files in the Extensions folder that came from the package. Empty if Cairo or .NET already includes them.
        /// </summary>
        public List<string> Files { get; set; } = new List<string>();

        /// <summary>
        /// Version ranges of the packages that this one needs, by package ID
        /// </summary>
        public Dictionary<string, string> Dependencies { get; set; } = new Dictionary<string, string>();
    }
}
