using System;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public enum ExtensionError
    {
        InvalidSource,
        RepositoryNotFound,
        NoRelease,
        NoCompatibleBuild,
        NoExtensionInPackage,
        IncludedWithCairo,
        FileConflict,
        IncludedWithExtension,
        AddedManually,
        RateLimited,
        NetworkFailure,
        CorruptDownload,
        InvalidRequirements,
        MissingExtension,
        NeededByExtension,
        LibraryNotFound,
        LibraryConflict,
        LibraryNotSupported,
        LibraryOlderInCairo,
        NuGetFailure
    }

    /// <summary>
    /// An expected failure that can be explained to the user. <see cref="Exception.Message"/> is for the log only;
    /// the window shows a localized message chosen by <see cref="Error"/>.
    /// </summary>
    public class ExtensionException : Exception
    {
        public ExtensionError Error { get; }

        /// <summary>
        /// The file, repository, or extension the error is about, if any
        /// </summary>
        public string Subject { get; }

        /// <summary>
        /// The other extension that is involved, if any
        /// </summary>
        public string Extension { get; }

        /// <summary>
        /// The extension that has to be installed first, if that is the problem
        /// </summary>
        public ExtensionDependency Dependency { get; }

        public ExtensionException(ExtensionDependency missing, string extension)
            : this(ExtensionError.MissingExtension, missing.ToString(), extension)
        {
            Dependency = missing;
        }

        public ExtensionException(ExtensionError error, string subject = null, Exception innerException = null)
            : base($"{error}: {subject ?? innerException?.Message}", innerException)
        {
            Error = error;
            Subject = subject;
        }

        public ExtensionException(ExtensionError error, string subject, string extension)
            : base($"{error}: {subject} ({extension})")
        {
            Error = error;
            Subject = subject;
            Extension = extension;
        }
    }
}
