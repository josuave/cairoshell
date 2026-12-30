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
                        State = GetState(extension.Name, GetOwnFiles(manifest, extension), IsDisabled(manifest, extension.Name), loadedFiles)
                    });
                }

                Dictionary<string, string> locations = GetLocations(manifest, GetDisabledExtensions(manifest));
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

                if (IsDisabled(manifest, extension.Name) != isEnabled)
                {
                    return;
                }

                HashSet<string> disabled = GetDisabledExtensions(manifest);
                Dictionary<string, string> before = GetLocations(manifest, disabled);
                Dictionary<string, string> after;

                if (manifest.Find(extension.Name) != null)
                {
                    if (!disabled.Remove(extension.Name))
                    {
                        disabled.Add(extension.Name);
                    }

                    after = GetLocations(manifest, disabled);

                    if (!isEnabled)
                    {
                        after = KeepUsedFiles(manifest, disabled, before, after);
                    }
                }
                else
                {
                    string file = extension.Name + ".dll";

                    if (!isEnabled)
                    {
                        ThrowIfUsed(manifest, file);
                    }

                    before = new Dictionary<string, string> { [file] = GetFolder(isEnabled) };
                    after = new Dictionary<string, string> { [file] = GetFolder(!isEnabled) };
                }

                if (isEnabled)
                {
                    IEnumerable<string> files = manifest.Find(extension.Name)?.Files ?? before.Keys.ToList();
                    ThrowIfIncomplete(extension.Name, files.Where(before.ContainsKey).Select(f => Path.Combine(before[f], f)), before, after);
                }

                using (var transaction = new FileTransaction())
                {
                    MoveFiles(transaction, before, after);

                    if (manifest.Find(extension.Name) != null)
                    {
                        manifest.Save(_paths.ManifestFile);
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

                IReadOnlyList<string> files = installed != null ? GetOwnFiles(manifest, installed) : new[] { extension.Name + ".dll" };
                HashSet<string> disabled = GetDisabledExtensions(manifest);
                Dictionary<string, string> before = GetLocations(manifest, disabled);

                Dictionary<string, string> after = null;

                if (installed != null)
                {
                    manifest.Extensions.Remove(installed);
                    after = KeepUsedFiles(manifest, disabled, before, GetLocations(manifest, disabled));
                }
                else if (!IsManualFileDisabled(extension.Name + ".dll"))
                {
                    ThrowIfUsed(manifest, extension.Name + ".dll");
                }

                using (var transaction = new FileTransaction())
                {
                    if (installed != null)
                    {
                        MoveFiles(transaction, before, after);
                        manifest.Save(_paths.ManifestFile);
                    }
                    else
                    {
                        string file = extension.Name + ".dll";
                        transaction.Remove(Path.Combine(GetFolder(IsManualFileDisabled(file)), file));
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

                HashSet<string> disabled = GetDisabledExtensions(manifest);
                Dictionary<string, string> before = GetLocations(manifest, disabled);

                if (previous != null)
                {
                    manifest.Extensions.Remove(previous);
                }

                manifest.Extensions.Add(new InstalledExtension
                {
                    Name = package.Name,
                    Version = package.Version,
                    Owner = package.Repository?.Owner,
                    Repo = package.Repository?.Name,
                    Files = files.ToList()
                });

                Dictionary<string, string> after = GetLocations(manifest, disabled);
                Directory.CreateDirectory(_paths.ExtensionsFolder);
                after = KeepUsedFiles(manifest, disabled, before, after, files.Select(f => Path.Combine(sourceFolder, f)));

                if (!disabled.Contains(package.Name))
                {
                    ThrowIfIncomplete(package.Name, files.Select(f => Path.Combine(sourceFolder, f)), before, after);
                }

                using (var transaction = new FileTransaction())
                {
                    MoveFiles(transaction, before, after);

                    foreach (string file in files)
                    {
                        string source = Path.Combine(sourceFolder, file);
                        string destination = Path.Combine(after[file], file);
                        InstalledExtension otherOwner = manifest.FindOwners(file).FirstOrDefault(e => e.Name != package.Name);

                        if (otherOwner != null && File.Exists(destination))
                        {
                            if (!HasSameContent(source, destination))
                            {
                                throw new ExtensionException(ExtensionError.VersionConflict, file, otherOwner.Name);
                            }

                            continue;
                        }

                        if (!before.ContainsKey(file))
                        {
                            ThrowIfExists(after[file], file);
                        }

                        transaction.Replace(source, destination);
                    }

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

        private bool IsLoaded(IEnumerable<string> files, HashSet<string> loadedFiles)
        {
            // Files are always loaded from here, even if they have been moved since
            return files.Any(f => loadedFiles.Contains(Path.Combine(_paths.ExtensionsFolder, f)));
        }

        private bool IsDisabled(ExtensionManifest manifest, string extensionName)
        {
            return manifest.Find(extensionName) is InstalledExtension installed ? IsDisabled(manifest, installed) : IsManualFileDisabled(extensionName + ".dll");
        }

        private bool IsDisabled(ExtensionManifest manifest, InstalledExtension extension)
        {
            // A file with the same name could have been added to the other folder manually since
            return GetOwnFiles(manifest, extension).Any(f => File.Exists(Path.Combine(_paths.DisabledExtensionsFolder, f)));
        }

        /// <summary>
        /// Gets the files that show whether an extension is loaded or disabled. Files that it shares with others don't,
        /// because they are used for as long as any of the extensions are enabled.
        /// </summary>
        private static IReadOnlyList<string> GetOwnFiles(ExtensionManifest manifest, InstalledExtension extension)
        {
            List<string> ownFiles = extension.Files.Where(f => manifest.FindOwners(f).Count() == 1).ToList();
            return ownFiles.Count > 0 ? ownFiles : extension.Files;
        }

        private HashSet<string> GetDisabledExtensions(ExtensionManifest manifest)
        {
            return new HashSet<string>(manifest.Extensions.Where(e => IsDisabled(manifest, e)).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        }

        private bool IsManualFileDisabled(string file)
        {
            return File.Exists(Path.Combine(_paths.DisabledExtensionsFolder, file)) && !File.Exists(Path.Combine(_paths.ExtensionsFolder, file));
        }

        private string GetFolder(bool isDisabled) => isDisabled ? _paths.DisabledExtensionsFolder : _paths.ExtensionsFolder;

        /// <summary>
        /// Gets the folder that each file installed by the Extension Manager belongs in
        /// </summary>
        private Dictionary<string, string> GetLocations(ExtensionManifest manifest, HashSet<string> disabledExtensions)
        {
            var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (InstalledExtension extension in manifest.Extensions)
            {
                bool isDisabled = disabledExtensions.Contains(extension.Name);

                foreach (string file in extension.Files)
                {
                    if (!isDisabled || !locations.ContainsKey(file))
                    {
                        locations[file] = GetFolder(isDisabled);
                    }
                }
            }

            return locations;
        }

        /// <summary>
        /// Moves files that belong in a different folder than before, and removes those that no longer belong in any
        /// </summary>
        private static void MoveFiles(FileTransaction transaction, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            foreach (KeyValuePair<string, string> location in before)
            {
                string file = location.Key;
                string source = Path.Combine(location.Value, file);

                if (!after.TryGetValue(file, out string folder))
                {
                    transaction.Remove(source);
                }
                else if (folder != location.Value && File.Exists(source))
                {
                    ThrowIfExists(folder, file);
                    Directory.CreateDirectory(folder);
                    transaction.Move(source, Path.Combine(folder, file));
                }
            }
        }

        /// <summary>
        /// Keeps assemblies that would be removed or disabled if other extensions need them. They then belong to those extensions.
        /// </summary>
        /// <param name="manifest">Includes the changes being made</param>
        /// <param name="before">Current locations. Files that are no longer managed, but have to stay, are left out.</param>
        /// <param name="newFiles">Paths of files that are being installed</param>
        /// <returns>The locations of files after the change</returns>
        /// <exception cref="ExtensionException">An assembly can't be disabled because a manually added one needs it</exception>
        private Dictionary<string, string> KeepUsedFiles(ExtensionManifest manifest, HashSet<string> disabledExtensions, Dictionary<string, string> before,
            Dictionary<string, string> after, IEnumerable<string> newFiles = null)
        {
            HashSet<string> leaving = GetLeavingAssemblies(before, after);

            if (leaving.Count == 0)
            {
                return after;
            }

            Dictionary<string, string> paths = GetAssemblies(_paths.ExtensionsFolder).ToDictionary(Path.GetFileName, StringComparer.OrdinalIgnoreCase);

            foreach (string path in (newFiles ?? Enumerable.Empty<string>()).Where(IsAssembly))
            {
                paths[Path.GetFileName(path)] = path;
            }

            Dictionary<string, string[]> references = AssemblyReferences.Read(paths.Values);

            foreach (InstalledExtension extension in manifest.Extensions.Where(e => !disabledExtensions.Contains(e.Name)))
            {
                extension.Files.AddRange(FindUsedFiles(extension.Files, references).Where(leaving.Contains).Except(extension.Files, StringComparer.OrdinalIgnoreCase).ToList());
            }

            after = GetLocations(manifest, disabledExtensions);
            leaving = GetLeavingAssemblies(before, after);

            foreach (string manualFile in paths.Keys.Where(f => !before.ContainsKey(f) && !after.ContainsKey(f)).ToList())
            {
                foreach (string file in FindUsedFiles(new[] { manualFile }, references).Where(leaving.Contains))
                {
                    if (after.ContainsKey(file))
                    {
                        throw new ExtensionException(ExtensionError.InUse, file, Path.GetFileNameWithoutExtension(manualFile));
                    }

                    before.Remove(file);
                }
            }

            return after;
        }

        /// <exception cref="ExtensionException">A manually added library can't be disabled or removed because extensions need it</exception>
        private void ThrowIfUsed(ExtensionManifest manifest, string file)
        {
            string user = AssemblyReferences.Read(GetAssemblies(_paths.ExtensionsFolder))
                .Where(a => !string.Equals(a.Key, file, StringComparison.OrdinalIgnoreCase) && a.Value.Contains(file, StringComparer.OrdinalIgnoreCase))
                .Select(a => a.Key)
                .FirstOrDefault();

            if (user != null)
            {
                throw new ExtensionException(ExtensionError.InUse, file, manifest.FindOwners(user).FirstOrDefault()?.Name ?? Path.GetFileNameWithoutExtension(user));
            }
        }

        private HashSet<string> GetLeavingAssemblies(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            return new HashSet<string>(before
                .Where(l => IsAssembly(l.Key) && l.Value == _paths.ExtensionsFolder && (!after.TryGetValue(l.Key, out string folder) || folder != l.Value))
                .Select(l => l.Key), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Finds everything that assemblies reference, directly or through others
        /// </summary>
        private static HashSet<string> FindUsedFiles(IEnumerable<string> files, Dictionary<string, string[]> references)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var remaining = new Queue<string>(files);

            while (remaining.Count > 0)
            {
                if (references.TryGetValue(remaining.Dequeue(), out string[] fileReferences))
                {
                    foreach (string reference in fileReferences.Where(used.Add))
                    {
                        remaining.Enqueue(reference);
                    }
                }
            }

            return used;
        }

        /// <exception cref="ExtensionException">
        /// The extension needs an assembly that won't be there. Cairo would then be unable to load any of the user's extensions.
        /// </exception>
        private void ThrowIfIncomplete(string extensionName, IEnumerable<string> paths, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            var available = new HashSet<string>(after.Where(l => l.Value == _paths.ExtensionsFolder).Select(l => l.Key), StringComparer.OrdinalIgnoreCase);
            available.UnionWith(GetAssemblies(_paths.ExtensionsFolder).Select(Path.GetFileName).Where(f => !before.TryGetValue(f, out string folder) || folder != _paths.ExtensionsFolder));

            foreach (KeyValuePair<string, string[]> assembly in AssemblyReferences.Read(paths.Where(IsAssembly)))
            {
                // Libraries can have references that they don't need, so only check the extension's own assemblies
                bool isLibrary = !string.Equals(assembly.Key, extensionName + ".dll", StringComparison.OrdinalIgnoreCase) &&
                    !assembly.Value.Any(r => r.StartsWith("CairoDesktop.", StringComparison.OrdinalIgnoreCase));

                string missing = isLibrary ? null : assembly.Value.FirstOrDefault(r =>
                    !available.Contains(r) && !IsIncludedWithCairo(r) && !AssemblyReferences.IsProvidedByRuntime(r));

                if (missing != null)
                {
                    throw new ExtensionException(ExtensionError.MissingFile, missing, extensionName);
                }
            }
        }

        private static bool HasSameContent(string path, string otherPath)
        {
            return new FileInfo(path).Length == new FileInfo(otherPath).Length && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(otherPath));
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
