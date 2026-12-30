using CairoDesktop.ExtensionManager.Packaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CairoDesktop.ExtensionManager.Tests
{
    public sealed class ExtensionInstallerTests : IDisposable
    {
        private static readonly byte[] AssemblyTemplate = File.ReadAllBytes(typeof(ExtensionInstallerTests).Assembly.Location);

        private readonly string _root = Path.Combine(Path.GetTempPath(), "CairoTests-" + Guid.NewGuid().ToString("N"));
        private readonly ExtensionPaths _paths;
        private readonly FakeReleaseSource _source = new FakeReleaseSource();
        private readonly List<string> _loadedFiles = new List<string>();
        private readonly ExtensionInstaller _installer;

        public ExtensionInstallerTests()
        {
            _paths = new ExtensionPaths(Path.Combine(_root, "Cairo"), Path.Combine(_root, "Data"));
            Directory.CreateDirectory(_paths.SharedExtensionsFolder);
            Directory.CreateDirectory(_paths.ExtensionsFolder);
            _installer = CreateInstaller();
        }

        public void Dispose() => Directory.Delete(_root, true);

        [Fact]
        public async Task InstallsFromGitHub()
        {
            _source.AddRelease("owner/repo", "v1", ("Example-net6.0-windows.zip", Zip(("Example.dll", "6"), ("Helper.dll", "h"), ("README.md", "r"))),
                ("Example-net480.zip", Zip(("Example.dll", "480"))), ("Source.tar.gz", new byte[0]));

            ExtensionPackage package = Assert.Single(await _installer.FindPackagesAsync("owner/repo"));
            await InstallPackage(package);

            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
            Assert.Equal("6", Read("Example.dll"));
            Assert.True(_installer.IsRestartPending);

            ExtensionInfo extension = Assert.Single(_installer.GetExtensions());
            Assert.Equal("Example", extension.Name);
            Assert.Equal("v1", extension.Version);
            Assert.Equal("owner/repo", extension.Repository.ToString());
            Assert.Equal(ExtensionOrigin.GitHub, extension.Origin);
            Assert.Equal(ExtensionState.PendingInstall, extension.State);
        }

        [Fact]
        public async Task InstallsFromFile()
        {
            string path = Path.Combine(_root, "Example-net6.0-windows.dll");
            File.WriteAllBytes(path, Assembly("content"));

            await InstallPackage(Assert.Single(await _installer.FindPackagesAsync($"\"{path}\"")));

            Assert.Equal("content", Read("Example.dll"));
            Assert.Equal(ExtensionOrigin.File, Assert.Single(_installer.GetExtensions()).Origin);
            Assert.Empty(await _installer.FindUpdatesAsync());
        }

        [Fact]
        public async Task OffersEachExtensionInRelease()
        {
            _source.AddRelease("owner/repo", "v1", ("B-net6.0-windows.zip", Zip(("B.dll", ""))), ("A.dll", new byte[0]), ("A-net6.0-windows.dll", new byte[0]));

            IReadOnlyList<ExtensionPackage> packages = await _installer.FindPackagesAsync("owner/repo");

            Assert.Equal(new[] { "A", "B" }, packages.Select(p => p.Name));
            Assert.Equal("net6.0-windows", packages[0].TargetFramework);
        }

        [Fact]
        public async Task UpdatesAndRemovesObsoleteFiles()
        {
            await Install("v1", ("Example.dll", "1"), ("Old.dll", "1"));
            Assert.Empty(await _installer.FindUpdatesAsync());

            _source.AddRelease("owner/repo", "v2", ("Example-net6.0-windows.zip", Zip(("Example.dll", "2"), ("New.dll", "2"))));
            ExtensionPackage update = Assert.Single(await _installer.FindUpdatesAsync());
            await InstallPackage(update);

            Assert.Equal("v2", update.Version);
            Assert.Equal(new[] { "Example.dll", "New.dll" }, InstalledFiles());
            Assert.Equal("2", Read("Example.dll"));
            Assert.Equal("v2", Assert.Single(_installer.GetExtensions()).Version);
        }

        [Fact]
        public async Task SkipsUnavailableRepositoriesWhenCheckingForUpdates()
        {
            await Install("v1", ("Example.dll", ""));
            _source.Error = new ExtensionException(ExtensionError.RepositoryNotFound);

            Assert.Empty(await _installer.FindUpdatesAsync());
        }

        [Fact]
        public async Task ReportsNetworkFailureWhenCheckingForUpdates()
        {
            await Install("v1", ("Example.dll", ""));
            _source.Error = new ExtensionException(ExtensionError.NetworkFailure);

            await AssertError(ExtensionError.NetworkFailure, () => _installer.FindUpdatesAsync());
        }

        [Fact]
        public async Task RemovesInstalledExtension()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", ""));
            _loadedFiles.Add(Path.Combine(_paths.ExtensionsFolder, "Example.dll"));

            _installer.Remove(Assert.Single(_installer.GetExtensions()));

            Assert.Empty(InstalledFiles());
            ExtensionInfo removed = Assert.Single(_installer.GetExtensions());
            Assert.Equal(ExtensionState.PendingRemoval, removed.State);
            Assert.False(removed.CanRemove);
            Assert.Empty(CreateInstaller().GetExtensions());
        }

        [Fact]
        public void ListsAndRemovesManuallyAddedExtension()
        {
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Manual.dll"), "");

            ExtensionInfo extension = Assert.Single(_installer.GetExtensions());
            Assert.Equal(ExtensionOrigin.Manual, extension.Origin);

            _installer.Remove(extension);
            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public async Task RemovesExtensionThatWasNeverLoadedWithoutRestart()
        {
            await Install("v1", ("Example.dll", ""));

            _installer.Remove(Assert.Single(_installer.GetExtensions()));

            Assert.Empty(_installer.GetExtensions());
            Assert.False(_installer.IsRestartPending);
        }

        [Fact]
        public async Task CanReinstallAfterRemoving()
        {
            await Install("v1", ("Example.dll", ""));
            _installer.Remove(Assert.Single(_installer.GetExtensions()));
            await Install("v1", ("Example.dll", ""));

            Assert.Equal(ExtensionState.PendingInstall, Assert.Single(_installer.GetExtensions()).State);
        }

        [Fact]
        public void ReportsWhetherExtensionIsLoaded()
        {
            string loaded = Path.Combine(_paths.ExtensionsFolder, "A.dll");
            File.WriteAllText(loaded, "");
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "B.dll"), "");
            _loadedFiles.Add(loaded);

            Assert.Equal(new[] { ExtensionState.Loaded, ExtensionState.NotLoaded }, _installer.GetExtensions().Select(e => e.State));
        }

        [Fact]
        public void SharedExtensionCannotBeRemoved()
        {
            File.WriteAllText(Path.Combine(_paths.SharedExtensionsFolder, "Shared.dll"), "");

            ExtensionInfo extension = Assert.Single(_installer.GetExtensions());
            Assert.Equal(ExtensionOrigin.Shared, extension.Origin);
            Assert.Throws<InvalidOperationException>(() => _installer.Remove(extension));
        }

        [Fact]
        public async Task DoesNotInstallCopiesOfCairoAssemblies()
        {
            File.WriteAllText(Path.Combine(_paths.ApplicationFolder, "CairoDesktop.Common.dll"), "");

            await Install("v1", ("Example.dll", ""), ("CairoDesktop.Common.dll", ""));

            Assert.Equal(new[] { "Example.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task RejectsExtensionIncludedWithCairo()
        {
            File.WriteAllText(Path.Combine(_paths.ApplicationFolder, "Example.dll"), "");
            _source.AddRelease("owner/repo", "v1", ("Example.dll", new byte[0]));

            await AssertError(ExtensionError.IncludedWithCairo, () => _installer.FindPackagesAsync("owner/repo"));
        }

        [Fact]
        public async Task RejectsDifferentVersionOfSharedFile()
        {
            await Install("v1", ("Example.dll", "1"), ("Helper.dll", "1"));

            ExtensionException e = await Assert.ThrowsAsync<ExtensionException>(() => InstallOther(("Other.dll", ""), ("Helper.dll", "2")));

            Assert.Equal(ExtensionError.VersionConflict, e.Error);
            Assert.Equal("Helper.dll", e.Subject);
            Assert.Equal("Example", e.Extension);
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
            Assert.Equal("1", Read("Helper.dll"));
        }

        [Fact]
        public async Task RejectsPackageWithTheSameFileTwice()
        {
            await AssertError(ExtensionError.FileConflict, () => Install("v1", ("Example.dll", ""), ("x64/Helper.dll", ""), ("x86/Helper.dll", "")));

            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public async Task KeepsSharedFileUntilLastExtensionIsRemoved()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", "1"));
            await InstallOther(("Other.dll", ""), ("Helper.dll", "1"));

            _installer.Remove(Find("Example"));
            Assert.Equal(new[] { "Helper.dll", "Other.dll" }, InstalledFiles());

            _installer.Remove(Find("Other"));
            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public async Task KeepsSharedFileWhenUpdateNoLongerIncludesIt()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", "1"));
            await InstallOther(("Other.dll", ""), ("Helper.dll", "1"));

            await Install("v2", ("Example.dll", ""));

            Assert.Equal(new[] { "Example.dll", "Helper.dll", "Other.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task DisablesSharedFileWithLastExtension()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", "1"));
            await InstallOther(("Other.dll", ""), ("Helper.dll", "1"));

            _installer.SetEnabled(Find("Example"), false);
            Assert.Equal(new[] { "Helper.dll", "Other.dll" }, InstalledFiles());
            Assert.Equal(new[] { "Example.dll" }, DisabledFiles());
            Assert.False(Find("Example").IsEnabled);
            Assert.True(Find("Other").IsEnabled);

            _installer.SetEnabled(Find("Other"), false);
            Assert.Empty(InstalledFiles());

            _installer.SetEnabled(Find("Example"), true);
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
            Assert.Equal(new[] { "Other.dll" }, DisabledFiles());
            Assert.False(Find("Other").IsEnabled);
        }

        [Fact]
        public async Task SharedFileDoesNotShowWhetherExtensionIsLoaded()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", "1"));
            await InstallOther(("Other.dll", ""), ("Helper.dll", "1"));
            _installer.SetEnabled(Find("Example"), false);
            _loadedFiles.Add(Path.Combine(_paths.ExtensionsFolder, "Helper.dll"));

            Assert.Equal(ExtensionState.Disabled, Find("Example").State);

            _installer.Remove(Find("Example"));
            Assert.DoesNotContain(_installer.GetExtensions(), e => e.Name == "Example");
        }

        [Fact]
        public async Task EnablesSharedFileOfDisabledExtensionWhenInstalling()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", "1"));
            _installer.SetEnabled(Find("Example"), false);

            await InstallOther(("Other.dll", ""), ("Helper.dll", "1"));

            Assert.Equal(new[] { "Helper.dll", "Other.dll" }, InstalledFiles());
            Assert.Equal(new[] { "Example.dll" }, DisabledFiles());

            _installer.Remove(Find("Other"));
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, DisabledFiles());
        }

        [Fact]
        public async Task RestoresFilesWhenInstallFails()
        {
            await Install("v1", ("Example.dll", "1"), ("Old.dll", "1"));
            _source.AddRelease("owner/repo", "v2", ("Example-net6.0-windows.zip", Zip(("Example.dll", "2"), ("New.dll", "2"))));
            ExtensionPackage update = Assert.Single(await _installer.FindUpdatesAsync());

            // Prevent the manifest from being written
            Directory.CreateDirectory(_paths.ManifestFile + ".tmp");
            await Assert.ThrowsAnyAsync<Exception>(() => InstallPackage(update));

            Assert.Equal(new[] { "Example.dll", "Old.dll" }, InstalledFiles());
            Assert.Equal("1", Read("Example.dll"));
            Assert.Equal("v1", Assert.Single(_installer.GetExtensions()).Version);
        }

        [Fact]
        public async Task KeepsZipEntriesInsideExtensionsFolder()
        {
            await Install("v1", ("../../Example.dll", ""), (@"..\..\Helper.dll", ""), ("folder/..", ""));

            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Theory]
        [InlineData("Example-net10.0-windows.zip", ExtensionError.NoCompatibleBuild)]
        [InlineData("Example.exe", ExtensionError.NoExtensionInPackage)]
        [InlineData("Example_1.0_windows_amd64.zip", ExtensionError.NoExtensionInPackage)]
        public async Task ExplainsUnsuitableRelease(string asset, ExtensionError expected)
        {
            _source.AddRelease("owner/repo", "v1", (asset, new byte[0]));

            await AssertError(expected, () => _installer.FindPackagesAsync("owner/repo"));
        }

        [Fact]
        public async Task ExplainsInvalidSource()
        {
            await AssertError(ExtensionError.InvalidSource, () => _installer.FindPackagesAsync("nonsense"));
        }

        [Fact]
        public async Task ExplainsDamagedOrEmptyArchive()
        {
            _source.AddRelease("owner/repo", "v1", ("Damaged-net6.0-windows.zip", new byte[] { 1, 2, 3 }), ("Empty-net6.0-windows.zip", Zip(("README.md", ""))));
            IReadOnlyList<ExtensionPackage> packages = await _installer.FindPackagesAsync("owner/repo");

            await AssertError(ExtensionError.CorruptDownload, () => InstallPackage(packages[0]));
            await AssertError(ExtensionError.NoExtensionInPackage, () => InstallPackage(packages[1]));
            Assert.False(_installer.IsRestartPending);
        }

        [Fact]
        public async Task RejectsFileThatIsNotAnAssembly()
        {
            string path = Path.Combine(_root, "Example.dll");
            File.WriteAllText(path, "not an assembly");

            await AssertError(ExtensionError.NoExtensionInPackage, async () => await InstallPackage(Assert.Single(await _installer.FindPackagesAsync(path))));
            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public void IdentifiesCopyOfExtensionIncludedWithCairo()
        {
            File.WriteAllText(Path.Combine(_paths.ApplicationFolder, "Example.dll"), "");
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Example.dll"), "");

            Assert.Equal(ExtensionState.Superseded, Assert.Single(_installer.GetExtensions()).State);
        }

        [Fact]
        public async Task DamagedManifestDoesNotHideExtensions()
        {
            await Install("v1", ("Example.dll", ""));
            File.WriteAllText(_paths.ManifestFile, "{");

            Assert.Equal(ExtensionOrigin.Manual, Assert.Single(CreateInstaller().GetExtensions()).Origin);
        }

        [Fact]
        public async Task DisablesAndEnablesLoadedExtension()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", ""));
            _loadedFiles.Add(Path.Combine(_paths.ExtensionsFolder, "Example.dll"));
            ExtensionInstaller installer = CreateInstaller();

            installer.SetEnabled(Assert.Single(installer.GetExtensions()), false);

            Assert.Empty(InstalledFiles());
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, DisabledFiles());
            ExtensionInfo disabled = Assert.Single(installer.GetExtensions());
            Assert.Equal(ExtensionState.PendingDisable, disabled.State);
            Assert.False(disabled.IsEnabled);
            Assert.True(installer.IsRestartPending);

            installer.SetEnabled(disabled, true);

            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
            Assert.Equal(ExtensionState.Loaded, Assert.Single(installer.GetExtensions()).State);
            Assert.False(installer.IsRestartPending);
        }

        [Fact]
        public void EnablesManuallyAddedExtensionAfterRestart()
        {
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Manual.dll"), "");
            _installer.SetEnabled(Assert.Single(_installer.GetExtensions()), false);

            ExtensionInstaller installer = CreateInstaller();
            ExtensionInfo disabled = Assert.Single(installer.GetExtensions());
            Assert.Equal(ExtensionState.Disabled, disabled.State);
            Assert.Equal(ExtensionOrigin.Manual, disabled.Origin);
            Assert.False(installer.IsRestartPending);

            installer.SetEnabled(disabled, true);
            Assert.Equal(ExtensionState.PendingEnable, Assert.Single(installer.GetExtensions()).State);
            Assert.True(installer.IsRestartPending);
        }

        [Fact]
        public async Task UpdatedExtensionStaysDisabled()
        {
            await Install("v1", ("Example.dll", "1"), ("Old.dll", ""));
            _installer.SetEnabled(Assert.Single(_installer.GetExtensions()), false);
            await Install("v2", ("Example.dll", "2"));

            Assert.Empty(InstalledFiles());
            Assert.Equal(new[] { "Example.dll" }, DisabledFiles());
            ExtensionInfo extension = Assert.Single(_installer.GetExtensions());
            Assert.Equal("v2", extension.Version);
            Assert.Equal(ExtensionState.Disabled, extension.State);
        }

        [Fact]
        public async Task RemovesDisabledExtensionWithoutRestart()
        {
            await Install("v1", ("Example.dll", ""));
            _installer.SetEnabled(Assert.Single(_installer.GetExtensions()), false);
            ExtensionInstaller installer = CreateInstaller();

            installer.Remove(Assert.Single(installer.GetExtensions()));

            Assert.Empty(DisabledFiles());
            Assert.Empty(installer.GetExtensions());
            Assert.False(installer.IsRestartPending);
        }

        [Fact]
        public async Task KeepsExtensionTogetherWhenDisablingFails()
        {
            await Install("v1", ("Example.dll", ""), ("Helper.dll", ""));
            Directory.CreateDirectory(Path.Combine(_paths.DisabledExtensionsFolder, "Helper.dll"));

            Assert.ThrowsAny<Exception>(() => _installer.SetEnabled(Assert.Single(_installer.GetExtensions()), false));

            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
        }

        [Fact]
        public void DeletesReplacedFilesOnStart()
        {
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Example.dll.replaced-1"), "");

            CreateInstaller();

            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public async Task DoesNotReplaceManuallyAddedFileWhenInstalling()
        {
            string manual = Path.Combine(_paths.ExtensionsFolder, "Helper.dll");
            File.WriteAllText(manual, "manual");

            await AssertError(ExtensionError.AddedManually, () => Install("v1", ("Example.dll", ""), ("Helper.dll", "")));

            Assert.Equal(new[] { "Helper.dll" }, InstalledFiles());
            Assert.Equal("manual", File.ReadAllText(manual));
        }

        [Fact]
        public async Task DoesNotReplaceManuallyAddedFileWhenUpdating()
        {
            string manual = Path.Combine(_paths.ExtensionsFolder, "Helper.dll");
            await Install("v1", ("Example.dll", "1"));
            File.WriteAllText(manual, "manual");

            await AssertError(ExtensionError.AddedManually, () => Install("v2", ("Example.dll", "2"), ("Helper.dll", "")));

            Assert.Equal("1", Read("Example.dll"));
            Assert.Equal("manual", File.ReadAllText(manual));
        }

        [Fact]
        public async Task KeepsManuallyAddedFileThatDisabledExtensionAlsoHas()
        {
            string manual = Path.Combine(_paths.ExtensionsFolder, "Helper.dll");
            await Install("v1", ("Example.dll", ""), ("Helper.dll", ""));
            _installer.SetEnabled(Find("Example"), false);
            File.WriteAllText(manual, "manual");

            Assert.False(Find("Example").IsEnabled);
            Assert.Equal(ExtensionOrigin.Manual, Find("Helper").Origin);
            await AssertError(ExtensionError.AddedManually, () => Task.Run(() => _installer.SetEnabled(Find("Example"), true)));
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, DisabledFiles());

            _installer.Remove(Find("Example"));
            Assert.Empty(DisabledFiles());
            Assert.Equal("manual", File.ReadAllText(manual));
        }

        [Fact]
        public async Task SkipsTranslations()
        {
            await Install("v1", ("Example.dll", ""), ("de/Example.resources.dll", ""), ("fr/Example.resources.dll", ""));

            Assert.Equal(new[] { "Example.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task RejectsExtensionWithMissingAssembly()
        {
            await AssertError(ExtensionError.MissingFile, () => InstallAssemblies("Example", TestAssembly.Create("Example", "Helper")));
            Assert.Empty(InstalledFiles());

            await InstallAssemblies("Example", TestAssembly.Create("Example", "Helper"), TestAssembly.Create("Helper"));
            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task CanUseAssemblyIncludedWithCairo()
        {
            File.WriteAllText(Path.Combine(_paths.ApplicationFolder, "CairoDesktop.Common.dll"), "");

            await InstallAssemblies("Example", TestAssembly.Create("Example", "CairoDesktop.Common"));

            Assert.Equal(new[] { "Example.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task IgnoresMissingReferencesOfLibraries()
        {
            await InstallAssemblies("Example", TestAssembly.Create("Example", "Helper"), TestAssembly.Create("Helper", "Optional"));

            Assert.Equal(new[] { "Example.dll", "Helper.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task DoesNotEnableExtensionWithMissingAssembly()
        {
            await InstallAssemblies("Example", TestAssembly.Create("Example"), TestAssembly.Create("Helper"));
            await InstallAssemblies("Other", TestAssembly.Create("Other", "Helper"));
            _installer.SetEnabled(Find("Other"), false);
            _installer.Remove(Find("Example"));

            await AssertError(ExtensionError.MissingFile, () => Task.Run(() => _installer.SetEnabled(Find("Other"), true)));

            Assert.Equal(new[] { "Other.dll" }, DisabledFiles());
        }

        [Fact]
        public async Task KeepsAssemblyThatAnotherExtensionUses()
        {
            await InstallAssemblies("Example", TestAssembly.Create("Example"), TestAssembly.Create("Helper", "Nested"), TestAssembly.Create("Nested"), TestAssembly.Create("Unused"));
            await InstallAssemblies("Other", TestAssembly.Create("Other", "Helper"));

            _installer.SetEnabled(Find("Example"), false);
            Assert.Equal(new[] { "Example.dll", "Unused.dll" }, DisabledFiles());
            Assert.Equal(new[] { "Helper.dll", "Nested.dll", "Other.dll" }, InstalledFiles());
            Assert.False(Find("Example").IsEnabled);

            _installer.SetEnabled(Find("Example"), true);
            Assert.Equal(new[] { "Example.dll", "Helper.dll", "Nested.dll", "Other.dll", "Unused.dll" }, InstalledFiles());

            _installer.Remove(Find("Example"));
            Assert.Equal(new[] { "Helper.dll", "Nested.dll", "Other.dll" }, InstalledFiles());
            Assert.Equal(new[] { "Other" }, _installer.GetExtensions().Where(e => e.State != ExtensionState.PendingRemoval).Select(e => e.Name));

            _installer.Remove(Find("Other"));
            Assert.Empty(InstalledFiles());
        }

        [Fact]
        public async Task KeepsAssemblyThatAnotherExtensionUsesWhenUpdating()
        {
            await InstallAssemblies("Example", TestAssembly.Create("Example"), TestAssembly.Create("Helper"), TestAssembly.Create("Unused"));
            await InstallAssemblies("Other", TestAssembly.Create("Other", "Helper"));

            await InstallAssemblies("Example", TestAssembly.Create("Example"));

            Assert.Equal(new[] { "Example.dll", "Helper.dll", "Other.dll" }, InstalledFiles());
        }

        [Fact]
        public async Task KeepsAssemblyThatManuallyAddedExtensionUses()
        {
            await InstallAssemblies("Example", TestAssembly.Create("Example"), TestAssembly.Create("Helper"));
            File.WriteAllBytes(Path.Combine(_paths.ExtensionsFolder, "Manual.dll"), TestAssembly.Create("Manual", "Helper"));

            ExtensionException e = Assert.Throws<ExtensionException>(() => _installer.SetEnabled(Find("Example"), false));
            Assert.Equal((ExtensionError.InUse, "Helper.dll", "Manual"), (e.Error, e.Subject, e.Extension));
            Assert.Equal(new[] { "Example.dll", "Helper.dll", "Manual.dll" }, InstalledFiles());

            _installer.Remove(Find("Example"));
            Assert.Equal(new[] { "Helper.dll", "Manual.dll" }, InstalledFiles());
        }

        [Fact]
        public void KeepsManuallyAddedLibraryThatIsUsed()
        {
            File.WriteAllBytes(Path.Combine(_paths.ExtensionsFolder, "Manual.dll"), TestAssembly.Create("Manual", "Helper"));
            File.WriteAllBytes(Path.Combine(_paths.ExtensionsFolder, "Helper.dll"), TestAssembly.Create("Helper"));

            foreach (Action action in new Action[] { () => _installer.Remove(Find("Helper")), () => _installer.SetEnabled(Find("Helper"), false) })
            {
                ExtensionException e = Assert.Throws<ExtensionException>(action);
                Assert.Equal((ExtensionError.InUse, "Helper.dll", "Manual"), (e.Error, e.Subject, e.Extension));
                Assert.Equal(new[] { "Helper.dll", "Manual.dll" }, InstalledFiles());
            }

            _installer.Remove(Find("Manual"));
            _installer.Remove(Find("Helper"));
            Assert.Empty(InstalledFiles());
        }

        private ExtensionInstaller CreateInstaller() => new ExtensionInstaller(_paths, _source, new RuntimeTarget(false, 6), () => _loadedFiles);

        private async Task InstallPackage(ExtensionPackage package)
        {
            string path = package.FilePath;

            if (path == null)
            {
                PartialDownload download = _installer.CreateDownload(package);
                await _installer.DownloadAsync(package, download, null, default);
                path = download.FilePath;
            }

            await _installer.InstallAsync(package, path);
        }

        private async Task InstallOther(params (string, string)[] files)
        {
            _source.AddRelease("owner/other", "v1", ("Other-net6.0-windows.zip", Zip(files)));
            await InstallPackage(Assert.Single(await _installer.FindPackagesAsync("owner/other")));
        }

        /// <param name="assemblies">Created by <see cref="TestAssembly"/></param>
        private async Task InstallAssemblies(string name, params byte[][] assemblies)
        {
            string path = Path.Combine(_root, name + ".zip");
            File.Delete(path);

            using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (byte[] assembly in assemblies)
                {
                    using (Stream entry = archive.CreateEntry(System.Reflection.Assembly.Load(assembly).GetName().Name + ".dll").Open())
                    {
                        entry.Write(assembly);
                    }
                }
            }

            await InstallPackage(Assert.Single(await _installer.FindPackagesAsync(path)));
        }

        private ExtensionInfo Find(string name) => _installer.GetExtensions().Single(e => e.Name == name);

        private string[] DisabledFiles() => Directory.GetFiles(_paths.DisabledExtensionsFolder).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        private async Task Install(string version, params (string, string)[] files)
        {
            _source.AddRelease("owner/repo", version, ("Example-net6.0-windows.zip", Zip(files)));
            await InstallPackage(Assert.Single(await _installer.FindPackagesAsync("owner/repo")));
        }

        private string[] InstalledFiles() => Directory.GetFiles(_paths.ExtensionsFolder).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        private string Read(string file)
        {
            byte[] content = File.ReadAllBytes(Path.Combine(_paths.ExtensionsFolder, file));
            return Encoding.UTF8.GetString(content, AssemblyTemplate.Length, content.Length - AssemblyTemplate.Length);
        }

        /// <summary>
        /// Creates a valid assembly that can be told apart from others by the text at the end
        /// </summary>
        private static byte[] Assembly(string content) => AssemblyTemplate.Concat(Encoding.UTF8.GetBytes(content)).ToArray();

        private static async Task AssertError(ExtensionError expected, Func<Task> action)
        {
            Assert.Equal(expected, (await Assert.ThrowsAsync<ExtensionException>(action)).Error);
        }

        private static byte[] Zip(params (string name, string content)[] files)
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (var (name, content) in files)
                    {
                        using (Stream entry = archive.CreateEntry(name).Open())
                        {
                            entry.Write(Assembly(content));
                        }
                    }
                }

                return stream.ToArray();
            }
        }

        private class FakeReleaseSource : IReleaseSource
        {
            private readonly Dictionary<string, Release> _releases = new Dictionary<string, Release>();
            private readonly Dictionary<ReleaseAsset, byte[]> _content = new Dictionary<ReleaseAsset, byte[]>();

            public ExtensionException Error { get; set; }

            public void AddRelease(string repository, string tag, params (string name, byte[] content)[] assets)
            {
                var release = new Release { Tag = tag };

                foreach (var (name, content) in assets)
                {
                    var asset = new ReleaseAsset { Name = name };
                    release.Assets.Add(asset);
                    _content[asset] = content;
                }

                _releases[repository] = release;
            }

            public Task<Release> GetLatestReleaseAsync(RepositoryReference repository, CancellationToken cancellationToken)
            {
                return Error != null ? Task.FromException<Release>(Error) : Task.FromResult(_releases[repository.ToString()]);
            }

            public Task DownloadAsync(ReleaseAsset asset, PartialDownload download, IProgress<long> progress, CancellationToken cancellationToken)
            {
                File.WriteAllBytes(download.FilePath, _content[asset]);
                return Task.CompletedTask;
            }
        }
    }
}
