#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    /// <summary>
    /// Loads the assemblies in an extension's folder separately from those of other extensions, so that each can use its
    /// own version of a library. Assemblies that Cairo or .NET provide are always shared.
    /// </summary>
    /// <remarks>
    /// .NET Framework has no equivalent, but it can load different versions of an assembly from different folders if the
    /// assembly is strong-named. For others, all extensions use the version that was loaded first.
    /// </remarks>
    internal sealed class ExtensionLoadContext : AssemblyLoadContext
    {
        private static readonly Lazy<HashSet<string>> SharedAssemblies = new Lazy<HashSet<string>>(() => new HashSet<string>(
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator).Select(Path.GetFileNameWithoutExtension),
            StringComparer.OrdinalIgnoreCase));

        private readonly string _folder;

        private ExtensionLoadContext(string folder) : base(Path.GetFileName(folder))
        {
            _folder = folder;
        }

        public static IReadOnlyList<Assembly> LoadFolder(string folder)
        {
            var context = new ExtensionLoadContext(folder);
            var assemblies = new List<Assembly>();

            foreach (string path in Directory.GetFiles(folder, "*.dll"))
            {
                try
                {
                    AssemblyName name = AssemblyName.GetAssemblyName(path);

                    if (!SharedAssemblies.Value.Contains(name.Name))
                    {
                        assemblies.Add(context.LoadFromAssemblyPath(path));
                    }
                }
                catch (BadImageFormatException)
                {
                    // Native libraries are loaded when the extension uses them
                }
            }

            return assemblies;
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            string path = Path.Combine(_folder, assemblyName.Name + ".dll");

            // Returning null uses the shared assembly
            return !SharedAssemblies.Value.Contains(assemblyName.Name) && File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
#endif
