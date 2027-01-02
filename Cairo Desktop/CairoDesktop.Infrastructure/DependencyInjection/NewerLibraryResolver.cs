#if NETFRAMEWORK
using ManagedShell.Common.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    /// <summary>
    /// .NET Framework only loads a strong-named library if its version is exactly the one that was built against.
    /// Extensions share their libraries with each other and with Cairo, so they can be given a newer version.
    /// This allows that, as later versions of .NET do by themselves.
    /// </summary>
    internal static class NewerLibraryResolver
    {
        private static string[] _folders;

        /// <param name="extensionFolders">Searched after Cairo's own folder, in order.</param>
        public static void Start(IEnumerable<string> extensionFolders)
        {
            bool isStarted = _folders != null;
            _folders = new[] { AppDomain.CurrentDomain.BaseDirectory }.Concat(extensionFolders).ToArray();

            if (!isStarted)
            {
                AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => Resolve(args.Name);
            }
        }

        // Only called when .NET Framework didn't find the library by itself
        private static Assembly Resolve(string fullName)
        {
            try
            {
                var requested = new AssemblyName(fullName);

                // Without a strong name, the version isn't checked. Translations are allowed to be missing.
                if (!IsStrongNamed(requested) || requested.Version == null || !string.IsNullOrEmpty(requested.CultureName))
                {
                    return null;
                }

                foreach (string folder in _folders)
                {
                    string file = Path.Combine(folder, requested.Name + ".dll");

                    if (File.Exists(file) && IsSameOrNewer(AssemblyName.GetAssemblyName(file), requested))
                    {
                        return Assembly.LoadFrom(file);
                    }
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"NewerLibraryResolver: Unable to load {fullName}: {ex.Message}");
            }

            return null;
        }

        private static bool IsSameOrNewer(AssemblyName found, AssemblyName requested)
        {
            return string.Equals(found.Name, requested.Name, StringComparison.OrdinalIgnoreCase)
                && IsStrongNamed(found)
                && found.GetPublicKeyToken().SequenceEqual(requested.GetPublicKeyToken())
                && found.Version >= requested.Version;
        }

        private static bool IsStrongNamed(AssemblyName name)
        {
            return name.GetPublicKeyToken()?.Length > 0;
        }
    }
}
#endif
