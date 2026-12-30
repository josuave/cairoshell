using System;
using System.IO;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public class ExtensionPaths
    {
        /// <summary>
        /// Folder that Cairo is installed in
        /// </summary>
        public string ApplicationFolder { get; }

        /// <summary>
        /// Folder for extensions that are installed for all users. Never modified by the Extension Manager.
        /// </summary>
        public string SharedExtensionsFolder => Path.Combine(ApplicationFolder, "Extensions");

        /// <summary>
        /// Folder for the current user's extensions
        /// </summary>
        public string ExtensionsFolder { get; }

        /// <summary>
        /// Folder for the current user's extensions that are turned off. Cairo doesn't load extensions from subfolders.
        /// </summary>
        public string DisabledExtensionsFolder => Path.Combine(ExtensionsFolder, "Disabled");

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
