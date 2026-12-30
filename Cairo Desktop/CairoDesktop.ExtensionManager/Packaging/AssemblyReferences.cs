using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
#if NETFRAMEWORK
using System.Runtime.InteropServices;
#else
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
#endif

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Finds which other assemblies an assembly needs, without loading it into Cairo
    /// </summary>
    internal static class AssemblyReferences
    {
        /// <param name="paths">Files to read. Any that aren't .NET assemblies have no references.</param>
        /// <returns>For the name of each file, the names of the files that it references</returns>
        public static Dictionary<string, string[]> Read(IEnumerable<string> paths)
        {
            var references = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

#if NETFRAMEWORK
            // Assemblies can only be unloaded along with an application domain
            AppDomain domain = AppDomain.CreateDomain(nameof(AssemblyReferences), null, AppDomain.CurrentDomain.SetupInformation);

            try
            {
                var reader = (Reader)domain.CreateInstanceAndUnwrap(typeof(Reader).Assembly.FullName, typeof(Reader).FullName);

                foreach (string path in paths)
                {
                    references[Path.GetFileName(path)] = reader.Read(path);
                }
            }
            finally
            {
                AppDomain.Unload(domain);
            }
#else
            foreach (string path in paths)
            {
                references[Path.GetFileName(path)] = Read(path);
            }
#endif

            return references;
        }

#if NETFRAMEWORK
        private sealed class Reader : MarshalByRefObject
        {
            public string[] Read(string path)
            {
                try
                {
                    return Assembly.ReflectionOnlyLoad(File.ReadAllBytes(path)).GetReferencedAssemblies().Select(r => r.Name + ".dll").ToArray();
                }
                catch (Exception e) when (e is BadImageFormatException || e is FileLoadException)
                {
                    return new string[0];
                }
            }
        }

        public static bool IsProvidedByRuntime(string fileName)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string runtime = RuntimeEnvironment.GetRuntimeDirectory();

            return File.Exists(Path.Combine(runtime, fileName)) ||
                File.Exists(Path.Combine(runtime, "Facades", fileName)) ||
                new[] { Path.Combine(windows, "Microsoft.NET", "assembly"), Path.Combine(windows, "assembly") }
                    .SelectMany(cache => new[] { "GAC_MSIL", "GAC_64", "GAC_32" }.Select(folder => Path.Combine(cache, folder, name)))
                    .Any(Directory.Exists);
        }
#else
        private static string[] Read(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var peReader = new PEReader(stream))
                {
                    if (!peReader.HasMetadata)
                    {
                        return new string[0];
                    }

                    MetadataReader metadata = peReader.GetMetadataReader();
                    return metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name) + ".dll").ToArray();
                }
            }
            catch (BadImageFormatException)
            {
                return new string[0];
            }
        }

        private static readonly Lazy<HashSet<string>> RuntimeFiles = new Lazy<HashSet<string>>(() => new HashSet<string>(
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator).Select(Path.GetFileName),
            StringComparer.OrdinalIgnoreCase));

        public static bool IsProvidedByRuntime(string fileName) => RuntimeFiles.Value.Contains(fileName);
#endif
    }
}
