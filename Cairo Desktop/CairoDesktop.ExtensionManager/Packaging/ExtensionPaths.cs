using System;
using System.IO;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public class ExtensionPaths
    {
        public const string DisabledFolderName = "Disabled";

        /// <summary>
        /// Folder that Cairo is installed in
        /// </summary>
        public string ApplicationFolder { get; }

        /// <summary>
        /// Folder for extensions that are installed for all users. Never modified by the Extension Manager.
        /// </summary>
        public string SharedExtensionsFolder => Path.Combine(ApplicationFolder, "Extensions");

        /// <summary>
        /// Folder for the current user's extensions. Each one that the Extension Manager installs has its own subfolder,
        /// so that extensions can include the same files. Files can also be added to the top of the folder manually.
        /// </summary>
        public string ExtensionsFolder { get; }

        /// <summary>
        /// Folder for the current user's extensions that are turned off. Cairo doesn't load extensions from it.
        /// </summary>
        public string DisabledExtensionsFolder => Path.Combine(ExtensionsFolder, DisabledFolderName);

        /// <summary>
        /// Folder for downloads that are in progress
        /// </summary>
        public string DownloadsFolder { get; }

        public string ManifestFile { get; }

        public ExtensionPaths() : this(
            AppDomain.CurrentDomain.BaseDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cairo Desktop"))
        { }

        public ExtensionPaths(string applicationFolder, string userDataFolder)
        {
            ApplicationFolder = applicationFolder;
            ExtensionsFolder = Path.Combine(userDataFolder, "Extensions");
            DownloadsFolder = Path.Combine(userDataFolder, "ExtensionManager", "Downloads");
            ManifestFile = Path.Combine(userDataFolder, "ExtensionManager", "extensions.json");
        }
    }
}
