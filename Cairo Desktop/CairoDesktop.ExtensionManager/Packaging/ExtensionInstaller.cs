using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Finds, installs, updates, disables, and removes extensions in the user's Extensions folder.
    /// Extensions are only loaded when Cairo starts, so all changes take effect after a restart.
    /// </summary>
    public class ExtensionInstaller
    {
        private static readonly string[] DocumentationFileTypes = { "", ".md", ".txt" };

        // Translations have the same name in every language, and can't be used from the top of the Extensions folder
        private const string TranslationSuffix = ".resources.dll";

        private readonly ExtensionPaths _paths;
        private readonly IReleaseSource _releaseSource;
        private readonly RuntimeTarget _runtime;
        private readonly Func<IEnumerable<string>> _getLoadedFiles;

        // Guards the manifest, the Extensions folder, and the fields below
        private readonly object _lock = new object();
        private readonly HashSet<string> _pendingInstalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Extensions that have been turned on or off, and not back again
        private readonly HashSet<string> _pendingToggles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ExtensionInfo> _pendingRemovals = new Dictionary<string, ExtensionInfo>(StringComparer.OrdinalIgnoreCase);

        public string ExtensionsFolder => _paths.ExtensionsFolder;

        public bool IsRestartPending
        {
            get
            {
                lock (_lock)
                {
                    if (_pendingToggles.Count > 0 || _pendingRemovals.Count > 0)
                    {
                        return true;
                    }

                    if (_pendingInstalls.Count == 0)
                    {
                        return false;
                    }

                    ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);
                    return _pendingInstalls.Any(name => !IsDisabled(manifest, name));
                }
            }
        }

        public ExtensionInstaller(IReleaseSource releaseSource) : this(new ExtensionPaths(), releaseSource, RuntimeTarget.Current, GetLoadedAssemblyFiles) { }

        /// <param name="getLoadedFiles">Gets the paths of all assemblies that are currently loaded</param>
        public ExtensionInstaller(ExtensionPaths paths, IReleaseSource releaseSource, RuntimeTarget runtime, Func<IEnumerable<string>> getLoadedFiles)
        {
            _paths = paths;
            _releaseSource = releaseSource;
            _runtime = runtime;
            _getLoadedFiles = getLoadedFiles;

            FileTransaction.DeleteRetiredFiles(_paths.ExtensionsFolder);
            FileTransaction.DeleteRetiredFiles(_paths.DisabledExtensionsFolder);
            TryDeleteFolder(_paths.DownloadsFolder);
        }

        /// <summary>
        /// Lists the extensions which are installed, or were removed since Cairo started
        /// </summary>
        public IReadOnlyList<ExtensionInfo> GetExtensions()
        {
            var loadedFiles = new HashSet<string>(_getLoadedFiles(), StringComparer.OrdinalIgnoreCase);
            var extensions = new List<ExtensionInfo>();

            lock (_lock)
            {
                ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);

                foreach (InstalledExtension extension in manifest.Extensions)
                {
                    RepositoryReference repository = extension.GetRepository();

                    extensions.Add(new ExtensionInfo
                    {
                        Name = extension.Name,
                        Version = repository != null ? extension.Version : null,
                        Repository = repository,
                        Origin = repository != null ? ExtensionOrigin.GitHub : ExtensionOrigin.File,
                        State = GetState(extension.Name, extension.Files, IsDisabled(extension), loadedFiles)
                    });
                }

                Dictionary<string, string> locations = GetLocations(manifest);
                IEnumerable<string> manualFiles = GetAssemblies(_paths.ExtensionsFolder).Concat(GetAssemblies(_paths.DisabledExtensionsFolder))
                    .Where(f => !locations.TryGetValue(Path.GetFileName(f), out string folder) || folder != Path.GetDirectoryName(f))
                    .Select(Path.GetFileName)
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (string file in manualFiles)
                {
                    string name = Path.GetFileNameWithoutExtension(file);

                    extensions.Add(new ExtensionInfo
                    {
                        Name = name,
                        Origin = ExtensionOrigin.Manual,
                        State = GetState(name, new[] { file }, IsManualFileDisabled(file), loadedFiles)
                    });
                }

                extensions.AddRange(_pendingRemovals.Values);
            }

            foreach (string path in GetAssemblies(_paths.SharedExtensionsFolder))
            {
                extensions.Add(new ExtensionInfo
                {
                    Name = Path.GetFileNameWithoutExtension(path),
                    Origin = ExtensionOrigin.Shared,
                    State = loadedFiles.Contains(path) ? ExtensionState.Loaded : ExtensionState.NotLoaded
                });
            }

            return extensions.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Finds the extensions offered by a source, choosing the best build of each for this version of Cairo
        /// </summary>
        /// <param name="source">GitHub repository, or path to a .zip or .dll file</param>
        /// <exception cref="ExtensionException">Nothing can be installed from the source</exception>
        public async Task<IReadOnlyList<ExtensionPackage>> FindPackagesAsync(string source, CancellationToken cancellationToken = default)
        {
            source = source?.Trim().Trim('"') ?? "";

            if (File.Exists(source) && Path.IsPathRooted(source))
            {
                ExtensionPackage package = ExtensionPackage.FromFile(source) ?? throw new ExtensionException(ExtensionError.NoExtensionInPackage, Path.GetFileName(source));
                return SelectPackages(new[] { package }, Path.GetFileName(source));
            }

            if (!RepositoryReference.TryParse(source, out RepositoryReference repository))
            {
                throw new ExtensionException(ExtensionError.InvalidSource, source);
            }

            return await FindPackagesAsync(repository, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Downloads a package that isn't a local file, resuming from what was already received if possible
        /// </summary>
        /// <param name="download">Created by <see cref="CreateDownload"/></param>
        /// <param name="progress">Receives the number of bytes downloaded so far</param>
        public Task DownloadAsync(ExtensionPackage package, PartialDownload download, IProgress<long> progress, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(_paths.DownloadsFolder);
            return _releaseSource.DownloadAsync(package.Asset, download, progress, cancellationToken);
        }

        public PartialDownload CreateDownload(ExtensionPackage package)
        {
            return new PartialDownload(Path.Combine(_paths.DownloadsFolder, Guid.NewGuid().ToString("N") + Path.GetExtension(package.Asset.Name)));
        }

        /// <summary>
        /// Installs an extension, replacing any existing version of it. If that version is disabled, the new one is too.
        /// </summary>
        /// <param name="packagePath">The package's file, or where it was downloaded to</param>
        /// <exception cref="ExtensionException">The package can't be installed. No changes were made.</exception>
        public async Task InstallAsync(ExtensionPackage package, string packagePath)
        {
            string contentFolder = Path.Combine(Path.GetTempPath(), "CairoExtension-" + Guid.NewGuid().ToString("N"));

            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(contentFolder);
                    Unpack(package, packagePath, contentFolder);
                    InstallFiles(package, contentFolder);
                }).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteFolder(contentFolder);
            }
        }

        /// <summary>
        /// Turns an extension on or off by moving its files
        /// </summary>
        public void SetEnabled(ExtensionInfo extension, bool isEnabled)
        {
            if (!extension.CanSetEnabled)
            {
                throw new InvalidOperationException($"{extension.Name} can't be enabled or disabled.");
            }

            lock (_lock)
            {
                ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);
                IReadOnlyList<string> files = GetFiles(manifest, extension.Name);

                if (IsDisabled(manifest, extension.Name) != isEnabled)
                {
                    return;
                }

                string source = isEnabled ? _paths.DisabledExtensionsFolder : _paths.ExtensionsFolder;
                string destination = isEnabled ? _paths.ExtensionsFolder : _paths.DisabledExtensionsFolder;
                Directory.CreateDirectory(destination);

                using (var transaction = new FileTransaction())
                {
                    foreach (string file in files.Where(f => File.Exists(Path.Combine(source, f))))
                    {
                        ThrowIfExists(destination, file);
                        transaction.Move(Path.Combine(source, file), Path.Combine(destination, file));
                    }

                    transaction.Commit();
                }

                if (!_pendingToggles.Remove(extension.Name))
                {
                    _pendingToggles.Add(extension.Name);
                }
            }
        }

        public void Remove(ExtensionInfo extension)
        {
            var loadedFiles = new HashSet<string>(_getLoadedFiles(), StringComparer.OrdinalIgnoreCase);

            if (!extension.CanRemove)
            {
                throw new InvalidOperationException($"{extension.Name} can't be removed.");
            }

            lock (_lock)
            {
                ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);
                InstalledExtension installed = manifest.Find(extension.Name);

                IReadOnlyList<string> files = GetFiles(manifest, extension.Name);
                string folder = GetFolder(IsDisabled(manifest, extension.Name));

                using (var transaction = new FileTransaction())
                {
                    foreach (string file in files)
                    {
                        transaction.Remove(Path.Combine(folder, file));
                    }

                    if (installed != null)
                    {
                        manifest.Extensions.Remove(installed);
                        manifest.Save(_paths.ManifestFile);
                    }

                    transaction.Commit();
                }

                _pendingInstalls.Remove(extension.Name);
                _pendingToggles.Remove(extension.Name);

                if (!IsLoaded(files, loadedFiles))
                {
                    // It isn't running, so there's nothing left to do
                    return;
                }

                _pendingRemovals[extension.Name] = new ExtensionInfo
                {
                    Name = extension.Name,
                    Version = extension.Version,
                    Repository = extension.Repository,
                    Origin = extension.Origin,
                    State = ExtensionState.PendingRemoval
                };
            }
        }

        /// <summary>
        /// Gets the latest package of each extension from GitHub that has a different release than the one installed
        /// </summary>
        /// <exception cref="ExtensionException">
        /// Updates could not be checked. Repositories that no longer offer a suitable release are skipped instead.
        /// </exception>
        public async Task<IReadOnlyList<ExtensionPackage>> FindUpdatesAsync(CancellationToken cancellationToken = default)
        {
            List<InstalledExtension> installed;

            lock (_lock)
            {
                installed = ExtensionManifest.Load(_paths.ManifestFile).Extensions;
            }

            var updates = new List<ExtensionPackage>();

            foreach (var group in installed.Where(e => e.GetRepository() != null).GroupBy(e => e.GetRepository().ToString(), StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    IReadOnlyList<ExtensionPackage> packages = await FindPackagesAsync(group.First().GetRepository(), cancellationToken).ConfigureAwait(false);

                    updates.AddRange(packages.Where(p => group.Any(e =>
                        string.Equals(e.Name, p.Name, StringComparison.OrdinalIgnoreCase) && e.Version != p.Version)));
                }
                catch (ExtensionException e) when (e.Error != ExtensionError.NetworkFailure && e.Error != ExtensionError.RateLimited) { }
            }

            return updates;
        }

        private async Task<IReadOnlyList<ExtensionPackage>> FindPackagesAsync(RepositoryReference repository, CancellationToken cancellationToken)
        {
            Release release = await _releaseSource.GetLatestReleaseAsync(repository, cancellationToken).ConfigureAwait(false);

            return SelectPackages(
                release.Assets.Select(a => ExtensionPackage.FromAsset(a, release.Tag, repository)).Where(p => p != null).ToList(),
                repository.ToString());
        }

        private IReadOnlyList<ExtensionPackage> SelectPackages(IReadOnlyCollection<ExtensionPackage> packages, string source)
        {
            if (packages.Count == 0)
            {
                throw new ExtensionException(ExtensionError.NoExtensionInPackage, source);
            }

            List<ExtensionPackage> compatible = packages
                .Where(p => _runtime.Rank(p.TargetFramework) != null)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(p => _runtime.Rank(p.TargetFramework)).First())
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (compatible.Count == 0)
            {
                throw new ExtensionException(ExtensionError.NoCompatibleBuild, source);
            }

            List<ExtensionPackage> available = compatible.Where(p => !IsIncludedWithCairo(p.Name + ".dll")).ToList();

            if (available.Count == 0)
            {
                throw new ExtensionException(ExtensionError.IncludedWithCairo, compatible[0].Name);
            }

            return available;
        }

        private static void Unpack(ExtensionPackage package, string packagePath, string destinationFolder)
        {
            if (!packagePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(packagePath, Path.Combine(destinationFolder, package.Name + ".dll"));
                return;
            }

            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(packagePath))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        // Extensions are only loaded from the top of the Extensions folder, so folders are not preserved.
                        // This also means that entries can't be written outside of the destination.
                        string fileName = entry.FullName.Replace('\\', '/').Split('/').Last();

                        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || fileName.Trim('.', ' ').Length == 0)
                        {
                            continue;
                        }

                        string destination = Path.Combine(destinationFolder, fileName);

                        if (DocumentationFileTypes.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase) ||
                            fileName.EndsWith(TranslationSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (File.Exists(destination))
                        {
                            throw new ExtensionException(ExtensionError.FileConflict, fileName);
                        }

                        entry.ExtractToFile(destination);
                    }
                }
            }
            catch (InvalidDataException e)
            {
                throw new ExtensionException(ExtensionError.CorruptDownload, Path.GetFileName(package.FilePath ?? package.Asset.Name), e);
            }
        }

        private void InstallFiles(ExtensionPackage package, string sourceFolder)
        {
            List<string> allFiles = Directory.GetFiles(sourceFolder).Select(Path.GetFileName).ToList();

            if (!allFiles.Any(f => IsAssembly(f) && IsManagedAssembly(Path.Combine(sourceFolder, f))))
            {
                throw new ExtensionException(ExtensionError.NoExtensionInPackage, package.Name);
            }

            // Cairo's own copies of its assemblies are always used, so leave out any that were packaged by mistake
            List<string> files = allFiles.Where(f => !IsIncludedWithCairo(f)).ToList();

            if (!files.Any(IsAssembly))
            {
                throw new ExtensionException(ExtensionError.IncludedWithCairo, package.Name);
            }

            lock (_lock)
            {
                ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);
                InstalledExtension previous = manifest.Find(package.Name);

                string conflict = files.FirstOrDefault(f => manifest.FindOwner(f) is InstalledExtension owner && owner != previous);
                if (conflict != null)
                {
                    throw new ExtensionException(ExtensionError.IncludedWithExtension, conflict, manifest.FindOwner(conflict).Name);
                }

                string folder = GetFolder(previous != null && IsDisabled(previous));
                Directory.CreateDirectory(folder);

                using (var transaction = new FileTransaction())
                {
                    foreach (string file in files)
                    {
                        if (previous == null || !previous.Files.Contains(file, StringComparer.OrdinalIgnoreCase))
                        {
                            ThrowIfExists(folder, file);
                        }

                        transaction.Replace(Path.Combine(sourceFolder, file), Path.Combine(folder, file));
                    }

                    if (previous != null)
                    {
                        foreach (string file in previous.Files.Except(files, StringComparer.OrdinalIgnoreCase))
                        {
                            transaction.Remove(Path.Combine(folder, file));
                        }

                        manifest.Extensions.Remove(previous);
                    }

                    manifest.Extensions.Add(new InstalledExtension
                    {
                        Name = package.Name,
                        Version = package.Version,
                        Owner = package.Repository?.Owner,
                        Repo = package.Repository?.Name,
                        Files = files
                    });
                    manifest.Save(_paths.ManifestFile);

                    transaction.Commit();
                }

                _pendingRemovals.Remove(package.Name);
                _pendingInstalls.Add(package.Name);
            }
        }

        private ExtensionState GetState(string name, IReadOnlyCollection<string> files, bool isDisabled, HashSet<string> loadedFiles)
        {
            bool isLoaded = IsLoaded(files, loadedFiles);

            if (isDisabled)
            {
                return isLoaded ? ExtensionState.PendingDisable : ExtensionState.Disabled;
            }

            if (_pendingInstalls.Contains(name))
            {
                return ExtensionState.PendingInstall;
            }

            if (isLoaded)
            {
                return ExtensionState.Loaded;
            }

            if (IsIncludedWithCairo(name + ".dll"))
            {
                return ExtensionState.Superseded;
            }

            return _pendingToggles.Contains(name) ? ExtensionState.PendingEnable : ExtensionState.NotLoaded;
        }

        private static IReadOnlyList<string> GetFiles(ExtensionManifest manifest, string extensionName)
        {
            return manifest.Find(extensionName)?.Files ?? new List<string> { extensionName + ".dll" };
        }

        private bool IsLoaded(IEnumerable<string> files, HashSet<string> loadedFiles)
        {
            // Files are always loaded from here, even if they have been moved since
            return files.Any(f => loadedFiles.Contains(Path.Combine(_paths.ExtensionsFolder, f)));
        }

        private bool IsDisabled(ExtensionManifest manifest, string extensionName)
        {
            return manifest.Find(extensionName) is InstalledExtension installed ? IsDisabled(installed) : IsManualFileDisabled(extensionName + ".dll");
        }

        private bool IsDisabled(InstalledExtension extension)
        {
            // A file with the same name could have been added to the other folder manually since
            return extension.Files.Any(f => File.Exists(Path.Combine(_paths.DisabledExtensionsFolder, f)));
        }

        private bool IsManualFileDisabled(string file)
        {
            return File.Exists(Path.Combine(_paths.DisabledExtensionsFolder, file)) && !File.Exists(Path.Combine(_paths.ExtensionsFolder, file));
        }

        private string GetFolder(bool isDisabled) => isDisabled ? _paths.DisabledExtensionsFolder : _paths.ExtensionsFolder;

        /// <summary>
        /// Gets the folder that each file installed by the Extension Manager is in
        /// </summary>
        private Dictionary<string, string> GetLocations(ExtensionManifest manifest)
        {
            var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (InstalledExtension extension in manifest.Extensions)
            {
                string folder = GetFolder(IsDisabled(extension));

                foreach (string file in extension.Files)
                {
                    locations[file] = folder;
                }
            }

            return locations;
        }

        /// <exception cref="ExtensionException">Replacing the file would lose one that the Extension Manager didn't install</exception>
        private static void ThrowIfExists(string folder, string file)
        {
            if (File.Exists(Path.Combine(folder, file)))
            {
                throw new ExtensionException(ExtensionError.AddedManually, file);
            }
        }

        private static void TryDeleteFolder(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        private bool IsIncludedWithCairo(string fileName)
        {
            return File.Exists(Path.Combine(_paths.ApplicationFolder, fileName)) || File.Exists(Path.Combine(_paths.SharedExtensionsFolder, fileName));
        }

        private static bool IsAssembly(string fileName) => fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        private static bool IsManagedAssembly(string path)
        {
            try
            {
                AssemblyName.GetAssemblyName(path);
                return true;
            }
            catch (BadImageFormatException)
            {
                return false;
            }
        }

        private static IEnumerable<string> GetAssemblies(string folder)
        {
            // The search pattern alone can match longer file types on .NET Framework
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll").Where(IsAssembly) : Enumerable.Empty<string>();
        }

        private static IEnumerable<string> GetLoadedAssemblyFiles()
        {
            return AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic).Select(a => a.Location);
        }
    }
}
