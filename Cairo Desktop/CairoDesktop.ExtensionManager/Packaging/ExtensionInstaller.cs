using NuGet.Versioning;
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

        private const string CairoPrefix = "CairoDesktop.";

        private readonly ExtensionPaths _paths;
        private readonly IReleaseSource _releaseSource;
        private readonly INuGetSource _nuGetSource;
        private readonly RuntimeTarget _runtime;
        private readonly Func<IEnumerable<string>> _getLoadedFiles;

        // Libraries are chosen based on all extensions, so only one can be installed at a time
        private readonly SemaphoreSlim _installSlot = new SemaphoreSlim(1);

        // Guards the manifest, the Extensions folder, and the fields below
        private readonly object _lock = new object();
        private readonly HashSet<string> _pendingInstalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Extensions that have been turned on or off, and not back again
        private readonly HashSet<string> _pendingToggles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ExtensionInfo> _pendingRemovals = new Dictionary<string, ExtensionInfo>(StringComparer.OrdinalIgnoreCase);

        // Changes whenever extensions or libraries are added or removed
        private int _revision;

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

        public ExtensionInstaller(IReleaseSource releaseSource, INuGetSource nuGetSource) : this(new ExtensionPaths(), releaseSource, nuGetSource, RuntimeTarget.Current, GetLoadedAssemblyFiles) { }

        /// <param name="getLoadedFiles">Gets the paths of all assemblies that are currently loaded</param>
        public ExtensionInstaller(ExtensionPaths paths, IReleaseSource releaseSource, INuGetSource nuGetSource, RuntimeTarget runtime, Func<IEnumerable<string>> getLoadedFiles)
        {
            _paths = paths;
            _releaseSource = releaseSource;
            _nuGetSource = nuGetSource;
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
                        Requirements = GetRequirementNames(manifest, extension),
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
        /// <param name="source">GitHub repository, or path to a .cairopkg, .zip, or .dll file</param>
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
        /// Finds an extension that another one needs
        /// </summary>
        /// <exception cref="ExtensionException">Nothing suitable can be installed from the repository</exception>
        public async Task<IReadOnlyList<ExtensionPackage>> FindPackagesAsync(ExtensionDependency dependency, string neededBy, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ExtensionPackage> packages = await FindPackagesAsync(dependency.Repository, cancellationToken).ConfigureAwait(false);
            List<ExtensionPackage> suitable = packages.Where(dependency.IsSatisfiedBy).ToList();

            return suitable.Count > 0 ? suitable : throw new ExtensionException(dependency, neededBy);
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
        /// Installs an extension and the NuGet packages it needs, replacing any existing version of it.
        /// If that version is disabled, the new one is too.
        /// </summary>
        /// <param name="packagePath">The package's file, or where it was downloaded to</param>
        /// <exception cref="ExtensionException">The package can't be installed. No changes were made.</exception>
        public async Task InstallAsync(ExtensionPackage package, string packagePath, CancellationToken cancellationToken = default)
        {
            string workFolder = Path.Combine(Path.GetTempPath(), "CairoExtension-" + Guid.NewGuid().ToString("N"));
            string contentFolder = Path.Combine(workFolder, "Extension");

            await _installSlot.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.Run(async () =>
                {
                    Directory.CreateDirectory(contentFolder);
                    var requirements = new ExtensionRequirements();

                    if (package.IsNuGetPackage)
                    {
                        requirements = UnpackNuGetPackage(package, packagePath, contentFolder);
                    }
                    else
                    {
                        Unpack(package, packagePath, contentFolder);
                    }

                    LibraryPlan libraries;

                    do
                    {
                        libraries = await PrepareLibrariesAsync(package, requirements, workFolder, cancellationToken).ConfigureAwait(false);
                    }
                    // Start again if something else changed while downloading
                    while (!TryInstallFiles(package, contentFolder, requirements, libraries));
                }).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteFolder(workFolder);
                _installSlot.Release();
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

                if (manifest.Find(extension.Name) is InstalledExtension installed)
                {
                    List<InstalledExtension> enabled = GetEnabled(manifest);

                    if (isEnabled)
                    {
                        ThrowIfMissingExtension(installed, enabled);
                    }
                    else
                    {
                        ThrowIfNeeded(extension.Name, enabled, enabled.Where(e => e != installed).ToList());
                    }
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

                if (installed != null)
                {
                    List<InstalledExtension> enabled = GetEnabled(manifest);
                    ThrowIfNeeded(extension.Name, enabled, enabled.Where(e => e != installed).ToList());
                }

                using (var transaction = new FileTransaction())
                {
                    foreach (string file in files)
                    {
                        transaction.Remove(Path.Combine(folder, file));
                    }

                    if (installed != null)
                    {
                        manifest.Extensions.Remove(installed);

                        List<InstalledLibrary> libraries = ExtensionManifest.GetNeededLibraries(manifest.Libraries, manifest.Extensions);

                        foreach (string file in manifest.Libraries.Except(libraries).SelectMany(l => l.Files))
                        {
                            transaction.Remove(Path.Combine(_paths.ExtensionsFolder, file));
                        }

                        manifest.Libraries = libraries;
                        manifest.Save(_paths.ManifestFile);
                    }

                    transaction.Commit();
                }

                _revision++;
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
                .Select(g => g.OrderByDescending(p => p.IsNuGetPackage).ThenBy(p => _runtime.Rank(p.TargetFramework)).First())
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

        /// <returns>What the extension needs</returns>
        private ExtensionRequirements UnpackNuGetPackage(ExtensionPackage package, string packagePath, string destinationFolder)
        {
            using (var content = new NuGetPackage(packagePath, _runtime.ExtensionFramework))
            {
                if (!string.Equals(content.Id, package.Name, StringComparison.OrdinalIgnoreCase) || content.Version != NuGetVersion.Parse(package.PackageVersion))
                {
                    // The user agreed to install what the file name says
                    throw new ExtensionException(ExtensionError.CorruptDownload, Path.GetFileName(package.FilePath ?? package.Asset.Name));
                }

                if (content.IsIncompatible)
                {
                    throw new ExtensionException(ExtensionError.NoCompatibleBuild, package.Name);
                }

                if (content.HasRuntimeSpecificFiles)
                {
                    throw new ExtensionException(ExtensionError.LibraryNotSupported, package.Name);
                }

                foreach (string assembly in content.Assemblies)
                {
                    content.Extract(assembly, Path.Combine(destinationFolder, assembly.Split('/').Last()));
                }

                ExtensionRequirements requirements = ExtensionRequirements.FromPackage(content);

                // References to Cairo's own projects become dependencies too, unless the author prevents it
                foreach (string id in requirements.NuGet.Keys.Where(id => id.StartsWith(CairoPrefix, StringComparison.OrdinalIgnoreCase) && IsIncludedWithCairo(id + ".dll")).ToList())
                {
                    requirements.NuGet.Remove(id);
                }

                return requirements;
            }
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

        /// <summary>
        /// Chooses the version of each library to use once the extension is installed, and downloads those that aren't installed yet
        /// </summary>
        private async Task<LibraryPlan> PrepareLibrariesAsync(ExtensionPackage package, ExtensionRequirements requirements, string workFolder, CancellationToken cancellationToken)
        {
            var extension = new InstalledExtension { Name = package.Name, Requires = requirements };
            var plan = new LibraryPlan();
            ExtensionManifest manifest;

            lock (_lock)
            {
                manifest = ExtensionManifest.Load(_paths.ManifestFile);
                plan.Revision = _revision;
                InstalledExtension previous = manifest.Find(package.Name);

                if (previous == null || !IsDisabled(previous))
                {
                    // Check before downloading anything
                    ThrowIfMissingExtension(extension, GetEnabled(manifest).Where(e => e != previous));
                }

                manifest.Extensions.Remove(previous);
                manifest.Extensions.Add(extension);
            }

            if (requirements.NuGet.Count == 0)
            {
                plan.Libraries = manifest.Libraries;
                return plan;
            }

            using (var resolver = new LibraryResolver(_nuGetSource, _runtime.Framework, manifest.Libraries, Path.Combine(workFolder, "Packages")))
            {
                foreach (ResolvedLibrary library in await resolver.ResolveAsync(manifest.Extensions, cancellationToken).ConfigureAwait(false))
                {
                    plan.Libraries.Add(library.Installed ?? new InstalledLibrary
                    {
                        Id = library.Id,
                        Version = library.Version.ToNormalizedString(),
                        Files = ExtractLibrary(library, workFolder, plan.NewFiles),
                        Dependencies = library.Dependencies.ToDictionary(d => d.Id, d => d.Range.ToNormalizedString())
                    });
                }
            }

            return plan;
        }

        /// <param name="newFiles">Receives the path that each file was extracted to</param>
        /// <returns>Names of the files that have to be installed, without any that Cairo or .NET includes</returns>
        private List<string> ExtractLibrary(ResolvedLibrary library, string workFolder, Dictionary<string, string> newFiles)
        {
            string name = $"{library.Id} {library.Version}";
            string folder = Path.Combine(workFolder, "Libraries", library.Id);
            var files = new List<string>();
            Directory.CreateDirectory(folder);

            if (library.Package.Assemblies.Count == 0 && FindIncludedFile(library.Id + ".dll") != null)
            {
                // Older packages for parts of .NET have no files for versions that include them
                return files;
            }

            if (library.Package.IsIncompatible)
            {
                throw new ExtensionException(ExtensionError.LibraryNotSupported, name);
            }

            foreach (string assembly in library.Package.Assemblies)
            {
                string file = assembly.Split('/').Last();
                string path = Path.Combine(folder, file);
                library.Package.Extract(assembly, path);

                if (FindIncludedFile(file) is string included)
                {
                    // Cairo's copy is always used, so it has to be at least as new
                    if (AssemblyName.GetAssemblyName(included).Version < AssemblyName.GetAssemblyName(path).Version)
                    {
                        throw new ExtensionException(ExtensionError.LibraryOlderInCairo, name);
                    }

                    continue;
                }

                if (newFiles.ContainsKey(file))
                {
                    throw new ExtensionException(ExtensionError.FileConflict, file);
                }

                newFiles[file] = path;
                files.Add(file);
            }

            if (library.Package.HasRuntimeSpecificFiles && (files.Count > 0 || library.Package.Assemblies.Count == 0))
            {
                throw new ExtensionException(ExtensionError.LibraryNotSupported, name);
            }

            return files;
        }

        /// <returns>False if the libraries have to be prepared again, because something else changed since</returns>
        private bool TryInstallFiles(ExtensionPackage package, string sourceFolder, ExtensionRequirements requirements, LibraryPlan plan)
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
                if (plan.Revision != _revision)
                {
                    return false;
                }

                ExtensionManifest manifest = ExtensionManifest.Load(_paths.ManifestFile);
                InstalledExtension previous = manifest.Find(package.Name);
                bool isDisabled = previous != null && IsDisabled(previous);
                List<InstalledExtension> others = manifest.Extensions.Where(e => e != previous).ToList();

                var extension = new InstalledExtension
                {
                    Name = package.Name,
                    Version = package.Version,
                    PackageVersion = package.PackageVersion,
                    Owner = package.Repository?.Owner,
                    Repo = package.Repository?.Name,
                    Files = files,
                    Requires = requirements
                };

                if (!isDisabled)
                {
                    List<InstalledExtension> enabled = others.Where(e => !IsDisabled(e)).ToList();
                    ThrowIfMissingExtension(extension, enabled);
                    ThrowIfNeeded(package.Name, GetEnabled(manifest), enabled.Concat(new[] { extension }).ToList());
                }

                List<InstalledLibrary> libraries = ExtensionManifest.GetNeededLibraries(plan.Libraries, others.Concat(new[] { extension }));
                ThrowIfShared(others.Concat(new[] { extension }), libraries);

                string folder = GetFolder(isDisabled);
                Directory.CreateDirectory(folder);
                Directory.CreateDirectory(_paths.ExtensionsFolder);

                // Files from before that may be replaced, and where to copy the new ones from, or null to keep them
                var previousFiles = new HashSet<string>(
                    (previous?.Files ?? new List<string>()).Select(f => Path.Combine(folder, f))
                        .Concat(manifest.Libraries.SelectMany(l => l.Files).Select(f => Path.Combine(_paths.ExtensionsFolder, f))),
                    StringComparer.OrdinalIgnoreCase);
                var newFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (string file in files)
                {
                    newFiles[Path.Combine(folder, file)] = Path.Combine(sourceFolder, file);
                }

                foreach (InstalledLibrary library in libraries)
                {
                    foreach (string file in library.Files)
                    {
                        newFiles[Path.Combine(_paths.ExtensionsFolder, file)] = manifest.Libraries.Any(l => l.Id == library.Id && l.Version == library.Version) ? null : plan.NewFiles[file];
                    }
                }

                using (var transaction = new FileTransaction())
                {
                    foreach (KeyValuePair<string, string> file in newFiles.Where(f => f.Value != null))
                    {
                        if (!previousFiles.Contains(file.Key))
                        {
                            ThrowIfExists(Path.GetDirectoryName(file.Key), Path.GetFileName(file.Key));
                        }

                        transaction.Replace(file.Value, file.Key);
                    }

                    foreach (string path in previousFiles.Where(f => !newFiles.ContainsKey(f)))
                    {
                        transaction.Remove(path);
                    }

                    manifest.Extensions.Remove(previous);
                    manifest.Extensions.Add(extension);
                    manifest.Libraries = libraries;
                    manifest.Save(_paths.ManifestFile);

                    transaction.Commit();
                }

                _revision++;
                _pendingRemovals.Remove(package.Name);
                _pendingInstalls.Add(package.Name);
                return true;
            }
        }

        private List<InstalledExtension> GetEnabled(ExtensionManifest manifest) => manifest.Extensions.Where(e => !IsDisabled(e)).ToList();

        /// <exception cref="ExtensionException">The extension needs another one that isn't installed and enabled</exception>
        private static void ThrowIfMissingExtension(InstalledExtension extension, IEnumerable<InstalledExtension> enabled)
        {
            ExtensionDependency missing = extension.GetRequiredExtensions().FirstOrDefault(d => !enabled.Any(d.IsSatisfiedBy));

            if (missing != null)
            {
                throw new ExtensionException(missing, extension.Name);
            }
        }

        /// <exception cref="ExtensionException">A change to one extension would stop another from working</exception>
        private static void ThrowIfNeeded(string changedExtension, IReadOnlyCollection<InstalledExtension> before, IReadOnlyCollection<InstalledExtension> after)
        {
            InstalledExtension broken = after.FirstOrDefault(e => e.Name != changedExtension &&
                e.GetRequiredExtensions().Any(d => before.Any(d.IsSatisfiedBy) && !after.Any(d.IsSatisfiedBy)));

            if (broken != null)
            {
                throw new ExtensionException(ExtensionError.NeededByExtension, changedExtension, broken.Name);
            }
        }

        /// <exception cref="ExtensionException">Two extensions or libraries include a file with the same name</exception>
        private static void ThrowIfShared(IEnumerable<InstalledExtension> extensions, IEnumerable<InstalledLibrary> libraries)
        {
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in extensions.SelectMany(e => e.Files.Select(f => (File: f, Owner: e.Name)))
                .Concat(libraries.SelectMany(l => l.Files.Select(f => (File: f, Owner: l.Id)))))
            {
                if (owners.TryGetValue(file.File, out string owner))
                {
                    throw new ExtensionException(ExtensionError.IncludedWithExtension, file.File, owner);
                }

                owners.Add(file.File, file.Owner);
            }
        }

        private static IReadOnlyList<string> GetRequirementNames(ExtensionManifest manifest, InstalledExtension extension)
        {
            return extension.GetRequiredExtensions().Select(d => d.Name)
                .Concat(extension.GetRequiredPackages().Select(p =>
                    $"{p.Id} {manifest.Libraries.FirstOrDefault(l => string.Equals(l.Id, p.Id, StringComparison.OrdinalIgnoreCase))?.Version}".Trim()))
                .ToList();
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

            foreach (string file in manifest.Libraries.SelectMany(l => l.Files))
            {
                locations[file] = _paths.ExtensionsFolder;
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

        /// <returns>Path to the copy of a file that is part of Cairo or .NET, or null if there is none</returns>
        private string FindIncludedFile(string fileName)
        {
            return new[] { _paths.ApplicationFolder, _paths.SharedExtensionsFolder }.Select(f => Path.Combine(f, fileName)).FirstOrDefault(File.Exists)
                ?? _runtime.FindAssembly(fileName);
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

        private class LibraryPlan
        {
            /// <summary>
            /// Value of <see cref="_revision"/> that the plan is for
            /// </summary>
            public int Revision { get; set; }

            public List<InstalledLibrary> Libraries { get; set; } = new List<InstalledLibrary>();

            /// <summary>
            /// Paths of the files that aren't installed yet, by file name
            /// </summary>
            public Dictionary<string, string> NewFiles { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
