using System.Collections.Generic;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public enum ExtensionState
    {
        Loaded,

        /// <summary>
        /// Present when Cairo started, but could not be loaded. For example, it may be built for a different version of .NET.
        /// </summary>
        NotLoaded,

        /// <summary>
        /// Not used, because Cairo includes its own copy
        /// </summary>
        Superseded,

        /// <summary>
        /// Installed or updated since Cairo started
        /// </summary>
        PendingInstall,

        /// <summary>
        /// Turned off by the user
        /// </summary>
        Disabled,

        /// <summary>
        /// Turned on since Cairo started
        /// </summary>
        PendingEnable,

        /// <summary>
        /// Turned off since Cairo started
        /// </summary>
        PendingDisable,

        /// <summary>
        /// Removed since Cairo started
        /// </summary>
        PendingRemoval
    }

    public enum ExtensionOrigin
    {
        GitHub,
        File,

        /// <summary>
        /// Copied to the user's Extensions folder without using the Extension Manager
        /// </summary>
        Manual,

        /// <summary>
        /// Installed for all users in Cairo's own folder
        /// </summary>
        Shared
    }

    /// <summary>
    /// An extension and its current state, for display
    /// </summary>
    public class ExtensionInfo
    {
        public string Name { get; set; }

        public string Version { get; set; }

        public RepositoryReference Repository { get; set; }

        public ExtensionOrigin Origin { get; set; }

        public ExtensionState State { get; set; }

        /// <summary>
        /// Names of the other extensions and NuGet packages that the extension needs
        /// </summary>
        public IReadOnlyList<string> Requirements { get; set; } = new string[0];

        public bool IsEnabled => State != ExtensionState.Disabled && State != ExtensionState.PendingDisable && State != ExtensionState.PendingRemoval;

        public bool CanSetEnabled => CanRemove && State != ExtensionState.Superseded;

        public bool CanRemove => Origin != ExtensionOrigin.Shared && State != ExtensionState.PendingRemoval;
    }
}
