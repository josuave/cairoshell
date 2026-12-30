using CairoDesktop.Common.Localization;
using CairoDesktop.ExtensionManager.Packaging;
using System;

namespace CairoDesktop.ExtensionManager
{
    internal static class ErrorMessage
    {
        public static string Get(Exception exception)
        {
            if (!(exception is ExtensionException extensionException))
            {
                return string.Format(DisplayString.sExtensionManager_ErrorUnknown, exception.Message);
            }

            string message;

            switch (extensionException.Error)
            {
                case ExtensionError.InvalidSource:
                    message = DisplayString.sExtensionManager_ErrorInvalidSource;
                    break;
                case ExtensionError.RepositoryNotFound:
                    message = DisplayString.sExtensionManager_ErrorRepositoryNotFound;
                    break;
                case ExtensionError.NoRelease:
                    message = DisplayString.sExtensionManager_ErrorNoRelease;
                    break;
                case ExtensionError.NoCompatibleBuild:
                    message = DisplayString.sExtensionManager_ErrorNoCompatibleBuild;
                    break;
                case ExtensionError.NoExtensionInPackage:
                    message = DisplayString.sExtensionManager_ErrorNoExtensionInPackage;
                    break;
                case ExtensionError.IncludedWithCairo:
                    message = DisplayString.sExtensionManager_ErrorIncludedWithCairo;
                    break;
                case ExtensionError.FileConflict:
                    message = DisplayString.sExtensionManager_ErrorFileConflict;
                    break;
                case ExtensionError.VersionConflict:
                    message = DisplayString.sExtensionManager_ErrorVersionConflict;
                    break;
                case ExtensionError.MissingFile:
                    message = DisplayString.sExtensionManager_ErrorMissingFile;
                    break;
                case ExtensionError.InUse:
                    message = DisplayString.sExtensionManager_ErrorInUse;
                    break;
                case ExtensionError.AddedManually:
                    message = DisplayString.sExtensionManager_ErrorAddedManually;
                    break;
                case ExtensionError.RateLimited:
                    message = DisplayString.sExtensionManager_ErrorRateLimited;
                    break;
                case ExtensionError.NetworkFailure:
                    message = DisplayString.sExtensionManager_ErrorNetworkFailure;
                    break;
                case ExtensionError.CorruptDownload:
                    message = DisplayString.sExtensionManager_ErrorCorruptDownload;
                    break;
                default:
                    message = DisplayString.sExtensionManager_ErrorUnknown;
                    break;
            }

            return string.Format(message, extensionException.Subject, RuntimeTarget.Current, extensionException.Extension);
        }
    }
}
