using NuGet.Frameworks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// The .NET runtime that Cairo is running on, used to choose between the builds of an extension
    /// </summary>
    public class RuntimeTarget
    {
        private static readonly Regex FrameworkPattern = new Regex(@"^net4\d{1,2}$", RegexOptions.IgnoreCase);
        private static readonly Regex CorePattern = new Regex(@"^net(?<major>\d+)\.\d+(-windows[\d.]*)?$", RegexOptions.IgnoreCase);

        private readonly bool _isFramework;
        private readonly int _major;

        private readonly Func<string, string> _findAssembly;

        public static RuntimeTarget Current { get; } = new RuntimeTarget(
            RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.OrdinalIgnoreCase),
            Environment.Version.Major,
            CreateAssemblyFinder());

        /// <summary>
        /// The same target in the form that is used to choose files from the NuGet packages of libraries
        /// </summary>
        public NuGetFramework Framework => NuGetFramework.Parse(_isFramework ? "net48" : $"net{_major}.0-windows7.0");

        /// <summary>
        /// Like <see cref="Framework"/>, but for extensions. As for other types of files, these may be built for any version of Windows.
        /// </summary>
        public NuGetFramework ExtensionFramework => _isFramework ? Framework : NuGetFramework.Parse($"net{_major}.0-windows99.0");

        /// <param name="findAssembly">Gets the path to an assembly that is part of .NET, or null if there is none with the file name</param>
        public RuntimeTarget(bool isFramework, int major, Func<string, string> findAssembly = null)
        {
            _findAssembly = findAssembly ?? (file => null);
            _isFramework = isFramework;
            _major = major;
        }

        public string FindAssembly(string fileName) => _findAssembly(fileName);

        private static Func<string, string> CreateAssemblyFinder()
        {
#if NETFRAMEWORK
            string folder = RuntimeEnvironment.GetRuntimeDirectory();
            return file => new[] { Path.Combine(folder, file), Path.Combine(folder, "WPF", file) }.FirstOrDefault(File.Exists);
#else
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator))
            {
                files[Path.GetFileName(path)] = path;
            }

            return file => files.TryGetValue(file, out string path) ? path : null;
#endif
        }

        /// <summary>
        /// Ranks a build by its target framework. Lower is better, and null means that the build cannot be loaded.
        /// </summary>
        /// <param name="targetFramework">Target framework moniker, or null if the build does not specify one</param>
        public int? Rank(string targetFramework)
        {
            if (string.IsNullOrEmpty(targetFramework))
            {
                // Might be compatible, but anything which says that it is should be preferred
                return int.MaxValue;
            }

            if (FrameworkPattern.IsMatch(targetFramework))
            {
                // Prefer the newest build that .NET Framework 4.8 can load. net48 and net480 are equivalent.
                int version = int.Parse(targetFramework.Substring(3).PadRight(3, '0'));
                return _isFramework && version <= 480 ? 480 - version : (int?)null;
            }

            Match match = CorePattern.Match(targetFramework);
            if (_isFramework || !match.Success || !int.TryParse(match.Groups["major"].Value, out int major) || major > _major)
            {
                return null;
            }

            return _major - major;
        }

        public override string ToString() => _isFramework ? ".NET Framework 4.8" : $".NET {_major}";
    }
}
