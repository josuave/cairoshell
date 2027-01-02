using CairoDesktop.ExtensionManager.Packaging;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CairoDesktop.ExtensionManager.Tests
{
    /// <summary>
    /// Installs extensions that are NuGet packages, and what they need
    /// </summary>
    public sealed class RequirementsTests : IDisposable
    {
        private static readonly byte[] Assembly = File.ReadAllBytes(typeof(RequirementsTests).Assembly.Location);

        private readonly string _root = Path.Combine(Path.GetTempPath(), "CairoTests-" + Guid.NewGuid().ToString("N"));
        private readonly ExtensionPaths _paths;
        private readonly FakeReleases _releases = new FakeReleases();
        private readonly FakeNuGet _nuGet = new FakeNuGet();
        private readonly ExtensionInstaller _installer;

        public RequirementsTests()
        {
            _paths = new ExtensionPaths(Path.Combine(_root, "Cairo"), Path.Combine(_root, "Data"));
            Directory.CreateDirectory(_paths.SharedExtensionsFolder);
            Directory.CreateDirectory(_paths.ExtensionsFolder);
            _installer = new ExtensionInstaller(_paths, _releases, _nuGet, new RuntimeTarget(false, 6), () => new string[0]);
        }

        public void Dispose() => Directory.Delete(_root, true);

        [Fact]
        public async Task InstallsLibraryAndWhatItNeeds()
        {
            _nuGet.Add("Lib", "1.0.0", ("Inner", "2.0.0"));
            _nuGet.Add("Inner", "2.0.0");

            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));

            Assert.Equal(new[] { "A.dll", "Inner.dll", "Lib.dll" }, Files());
            ExtensionInfo extension = Assert.Single(_installer.GetExtensions());
            Assert.Equal(new[] { "Lib 1.0.0" }, extension.Requirements);
        }

        [Fact]
        public async Task ChoosesLowestVersionThatSuitsEverything()
        {
            foreach (string version in new[] { "1.0.0", "1.1.0-beta", "1.1.0", "1.2.0", "2.0.0" })
            {
                _nuGet.Add("Lib", version);
            }

            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));
            Assert.Equal("1.0.0", LibraryVersion("Lib"));

            await Install("B", "1.0.0", NuGet("Lib", "[1.0.1, 2.0.0)"));
            Assert.Equal("1.1.0", LibraryVersion("Lib"));

            // The version that is already installed is suitable
            await Install("C", "1.0.0", NuGet("Lib", "1.0.0"));
            Assert.Equal("1.1.0", LibraryVersion("Lib"));
            Assert.Equal(2, _nuGet.Downloads);
        }

        [Fact]
        public async Task ReportsConflictWithoutChangingAnything()
        {
            _nuGet.Add("Lib", "1.0.0");
            _nuGet.Add("Lib", "2.0.0");
            await Install("A", "1.0.0", NuGet("Lib", "[1.0.0]"));

            ExtensionException e = await AssertError(ExtensionError.LibraryConflict, () => Install("B", "1.0.0", NuGet("Lib", "2.0.0")));

            Assert.Equal("Lib", e.Subject);
            Assert.Contains("A ", e.Extension);
            Assert.Contains("B ", e.Extension);
            Assert.Equal(new[] { "A.dll", "Lib.dll" }, Files());
            Assert.Equal("1.0.0", LibraryVersion("Lib"));
        }

        [Fact]
        public async Task RemovesLibraryWithLastExtensionThatNeedsIt()
        {
            _nuGet.Add("Lib", "1.0.0", ("Inner", "1.0.0"));
            _nuGet.Add("Inner", "1.0.0");
            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));
            await Install("B", "1.0.0", NuGet("Inner", "1.0.0"));

            _installer.Remove(Find("A"));
            Assert.Equal(new[] { "B.dll", "Inner.dll" }, Files());

            _installer.Remove(Find("B"));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task RemovesLibraryThatUpdateNoLongerNeeds()
        {
            _nuGet.Add("Lib", "1.0.0");
            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));

            // It can also be included in the extension instead
            await Install("A", "2.0.0", Nothing, "Lib.dll");
            Assert.Equal(new[] { "A.dll", "Lib.dll" }, Files());
            Assert.Empty(Manifest().Libraries);

            await Install("A", "3.0.0", Nothing);
            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task UsesLibraryIncludedWithCairo()
        {
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "Lib.dll"), Assembly);
            _nuGet.Add("Lib", "1.0.0");

            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));

            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task SkipsPackageForIncludedLibraryWithoutSuitableFiles()
        {
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "System.Old.dll"), Assembly);
            _nuGet.AddFiles("System.Old", "1.0.0", "lib/net46/System.Old.dll", "runtimes/win/lib/net46/System.Old.dll");

            await Install("A", "1.0.0", NuGet("System.Old", "1.0.0"));

            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task ReportsLibraryNewerThanCairos()
        {
            _nuGet.Add("Lib", "1.0.0");
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "Lib.dll"), Assembly);
            // Any assembly with a higher version
            _nuGet.Content = File.ReadAllBytes(typeof(NuGetVersion).Assembly.Location);

            await AssertError(ExtensionError.LibraryOlderInCairo, () => Install("A", "1.0.0", NuGet("Lib", "1.0.0")));
        }

        [Fact]
        public async Task ReportsUnsuitableLibraries()
        {
            _nuGet.AddFiles("Old", "1.0.0", "lib/net48/Old.dll");
            _nuGet.AddFiles("Native", "1.0.0", "lib/net6.0/Native.dll", "runtimes/win-x64/native/sqlite.dll");

            await AssertError(ExtensionError.LibraryNotSupported, () => Install("A", "1.0.0", NuGet("Old", "1.0.0")));
            await AssertError(ExtensionError.LibraryNotSupported, () => Install("A", "1.0.0", NuGet("Native", "1.0.0")));
            await AssertError(ExtensionError.LibraryNotFound, () => Install("A", "1.0.0", NuGet("Missing", "1.0.0")));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task DoesNotShareFilesBetweenLibrariesAndExtensions()
        {
            _nuGet.Add("Lib", "1.0.0");
            await Install("A", "1.0.0", Nothing, "Lib.dll");

            await AssertError(ExtensionError.IncludedWithExtension, () => Install("B", "1.0.0", NuGet("Lib", "1.0.0")));

            _installer.Remove(Find("A"));
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Lib.dll"), "manual");
            await AssertError(ExtensionError.AddedManually, () => Install("B", "1.0.0", NuGet("Lib", "1.0.0")));
            Assert.Equal(new[] { "Lib.dll" }, Files());
        }

        [Theory]
        [InlineData("B@owner")]
        [InlineData("B@owner/B/C")]
        [InlineData("@owner/B")]
        [InlineData("B@owner/B B@other/B")]
        public async Task ReportsInvalidTag(string tags)
        {
            await AssertError(ExtensionError.InvalidRequirements, () => Install("A", "1.0.0", new Spec(tags)));
        }

        [Theory]
        [InlineData("1.0.0", "1.2.0", true)]
        [InlineData("1.3.0", "1.2.0", false)]
        [InlineData("[1.0.0, 2.0.0)", "2.0.0", false)]
        [InlineData(null, "0.1.0", true)]
        public async Task ChecksForOtherExtension(string range, string installedVersion, bool isSuitable)
        {
            await Install("B", installedVersion, Nothing);
            Task Act() => Install("A", "1.0.0", range == null ? new Spec("extras B@owner/B") : Extension("B", range));

            if (isSuitable)
            {
                await Act();
                Assert.Equal(new[] { "A.dll", "B.dll" }, Files());
            }
            else
            {
                Assert.NotNull((await AssertError(ExtensionError.MissingExtension, Act)).Dependency);
                Assert.Equal(new[] { "B.dll" }, Files());
            }

            Assert.Equal(0, _nuGet.Downloads);
        }

        [Fact]
        public async Task ChoosesBuildFromPackage()
        {
            byte[] package = Package("A", "1.0.0", Nothing, ("lib/net48/Framework.dll", Assembly), ("lib/net6.0-windows10.0.19041/A.dll", Assembly),
                ("lib/net6.0-windows10.0.19041/A.xml", Assembly), ("lib/net6.0-windows10.0.19041/de/A.resources.dll", Assembly), ("lib/net10.0-windows7.0/Newer.dll", Assembly));

            await Install("A", "1.0.0", package);
            Assert.Equal(new[] { "A.dll" }, Files());

            await AssertError(ExtensionError.NoCompatibleBuild, () => Install("B", "1.0.0", Package("B", "1.0.0", Nothing, ("lib/net10.0-windows7.0/B.dll", Assembly))));
        }

        [Fact]
        public async Task ReportsPackageThatIsNotWhatItsNameSays()
        {
            await AssertError(ExtensionError.CorruptDownload, () => Install("A", "1.0.0", Package("B", "1.0.0", Nothing)));
            await AssertError(ExtensionError.CorruptDownload, () => Install("A", "1.0.0", Package("A", "2.0.0", Nothing)));
            await AssertError(ExtensionError.CorruptDownload, () => Install("A", "1.0.0", new byte[] { 1, 2, 3 }));
        }

        [Fact]
        public async Task PrefersNuGetPackageInRelease()
        {
            Release("A", "1.2.0-beta.1", Nothing);
            _releases.AddAsset("owner/A", "A-net6.0-windows.zip");
            _releases.AddAsset("owner/A", "Library.1.0.0.nupkg");

            ExtensionPackage package = Assert.Single(await _installer.FindPackagesAsync("owner/A"));

            Assert.Equal("A", package.Name);
            Assert.Equal("1.2.0-beta.1", package.PackageVersion);
        }

        [Fact]
        public async Task IgnoresReferencesToCairo()
        {
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "CairoDesktop.Common.dll"), Assembly);

            await Install("A", "1.0.0", NuGet("CairoDesktop.Common", "0.4.1"));

            Assert.Empty(Assert.Single(_installer.GetExtensions()).Requirements);
        }

        [Fact]
        public async Task KeepsExtensionThatAnotherNeeds()
        {
            await Install("B", "1.0.0", Nothing);
            await Install("A", "1.0.0", Extension("B", "1.0.0"));

            Assert.Equal("A", Assert.Throws<ExtensionException>(() => _installer.Remove(Find("B"))).Extension);
            Assert.Throws<ExtensionException>(() => _installer.SetEnabled(Find("B"), false));
            await AssertError(ExtensionError.NeededByExtension, () => Install("B", "0.9.0", Nothing));

            _installer.SetEnabled(Find("A"), false);
            _installer.SetEnabled(Find("B"), false);
            Assert.Equal(ExtensionError.MissingExtension, Assert.Throws<ExtensionException>(() => _installer.SetEnabled(Find("A"), true)).Error);

            _installer.SetEnabled(Find("B"), true);
            _installer.SetEnabled(Find("A"), true);
            _installer.Remove(Find("A"));
            _installer.Remove(Find("B"));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task ContinuesOnceNeededExtensionIsInstalled()
        {
            var queue = new InstallQueue(_installer);
            await queue.InstallAsync(Release("A", "1.0.0", Extension("B", "1.0.0")));

            InstallOperation waiting = Assert.Single(queue.Operations);
            ExtensionDependency dependency = Assert.IsType<ExtensionException>(waiting.Error).Dependency;
            Release("B", "1.0.0", Nothing);
            var installed = new TaskCompletionSource();
            waiting.PropertyChanged += (sender, e) =>
            {
                if (waiting.State == InstallState.Installed)
                {
                    installed.TrySetResult();
                }
            };

            await queue.InstallAsync(Assert.Single(await _installer.FindPackagesAsync(dependency, "A")));
            await installed.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(new[] { "A.dll", "B.dll" }, Files());
        }

        [Fact]
        public async Task PreparesAgainIfLibraryIsRemovedMeanwhile()
        {
            _nuGet.Add("Lib", "1.0.0");
            _nuGet.Add("Other", "1.0.0");
            await Install("A", "1.0.0", NuGet("Lib", "1.0.0"));
            _nuGet.Downloading = id =>
            {
                _nuGet.Downloading = null;
                _installer.Remove(Find("A"));
            };

            await Install("B", "1.0.0", new Spec(null, ("Lib", "1.0.0"), ("Other", "1.0.0")));

            Assert.Equal(new[] { "B.dll", "Lib.dll", "Other.dll" }, Files());
        }

        private static readonly Spec Nothing = new Spec(null);

        private static Spec NuGet(string id, string range) => new Spec(null, (id, range));

        private static Spec Extension(string name, string range) => new Spec($"{name}@owner/{name}", (name, range));

        private ExtensionPackage Release(string name, string version, Spec spec, params string[] files)
        {
            return Release(name, version, Package(name, version, spec, files.Append(name + ".dll").Select(f => ("lib/net6.0-windows7.0/" + f, Assembly)).ToArray()));
        }

        private ExtensionPackage Release(string name, string version, byte[] content)
        {
            var asset = new ReleaseAsset { Name = $"{name}.{version}{ExtensionPackage.NuGetFileType}" };
            _releases.Add($"owner/{name}", "v" + version, asset, content);
            return ExtensionPackage.FromAsset(asset, "v" + version, new RepositoryReference("owner", name));
        }

        private Task Install(string name, string version, Spec spec, params string[] files) => Install(Release(name, version, spec, files));

        private Task Install(string name, string version, byte[] content) => Install(Release(name, version, content));

        private async Task Install(ExtensionPackage package)
        {
            PartialDownload download = _installer.CreateDownload(package);
            await _installer.DownloadAsync(package, download, null, default);
            await _installer.InstallAsync(package, download.FilePath);
        }

        private ExtensionInfo Find(string name) => _installer.GetExtensions().Single(e => e.Name == name);

        private ExtensionManifest Manifest() => ExtensionManifest.Load(_paths.ManifestFile);

        private string LibraryVersion(string id) => Manifest().Libraries.Single(l => l.Id == id).Version;

        private string[] Files() => Directory.GetFiles(_paths.ExtensionsFolder).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        private static async Task<ExtensionException> AssertError(ExtensionError expected, Func<Task> action)
        {
            ExtensionException e = await Assert.ThrowsAsync<ExtensionException>(action);
            Assert.Equal(expected, e.Error);
            return e;
        }

        /// <param name="dependencies">IDs and version ranges</param>
        private record Spec(string Tags, params (string Id, string Range)[] Dependencies);

        private static byte[] Package(string id, string version, Spec spec, params (string path, byte[] content)[] files)
        {
            var builder = new PackageBuilder { Id = id, Version = NuGetVersion.Parse(version), Description = id, Authors = { "owner" } };
            builder.Tags.UnionWith((spec.Tags ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
            builder.DependencyGroups.Add(new PackageDependencyGroup(NuGetFramework.Parse("netstandard2.0"),
                spec.Dependencies.Select(d => new PackageDependency(d.Id, VersionRange.Parse(d.Range)))));

            foreach (var (path, content) in files.DefaultIfEmpty(("readme.txt", new byte[0])))
            {
                builder.Files.Add(new PhysicalPackageFile(new MemoryStream(content)) { TargetPath = path.Replace('/', Path.DirectorySeparatorChar) });
            }

            using (var stream = new MemoryStream())
            {
                builder.Save(stream);
                return stream.ToArray();
            }
        }

        private class FakeReleases : IReleaseSource
        {
            private readonly Dictionary<string, Release> _releases = new Dictionary<string, Release>();
            private readonly Dictionary<ReleaseAsset, byte[]> _content = new Dictionary<ReleaseAsset, byte[]>();

            public void Add(string repository, string tag, ReleaseAsset asset, byte[] content)
            {
                _releases[repository] = new Release { Tag = tag, Assets = { asset } };
                _content[asset] = content;
            }

            public void AddAsset(string repository, string name) => _releases[repository].Assets.Add(new ReleaseAsset { Name = name });

            public Task<Release> GetLatestReleaseAsync(RepositoryReference repository, CancellationToken cancellationToken)
            {
                return Task.FromResult(_releases[repository.ToString()]);
            }

            public Task DownloadAsync(ReleaseAsset asset, PartialDownload download, IProgress<long> progress, CancellationToken cancellationToken)
            {
                File.WriteAllBytes(download.FilePath, _content[asset]);
                return Task.CompletedTask;
            }
        }

        private class FakeNuGet : INuGetSource
        {
            private readonly Dictionary<(string, string), (string[] files, (string, string)[] dependencies)> _packages = new();

            public byte[] Content { get; set; } = Assembly;

            public int Downloads { get; private set; }

            public Action<string> Downloading { get; set; }

            public void Add(string id, string version, params (string, string)[] dependencies)
            {
                _packages[(id, version)] = (new[] { $"lib/netstandard2.0/{id}.dll", $"lib/netstandard2.0/de/{id}.resources.dll" }, dependencies);
            }

            public void AddFiles(string id, string version, params string[] files)
            {
                _packages[(id, version)] = (files, new (string, string)[0]);
            }

            public Task<IReadOnlyList<NuGetVersion>> GetVersionsAsync(string id, CancellationToken cancellationToken)
            {
                return Task.FromResult<IReadOnlyList<NuGetVersion>>(_packages.Keys.Where(k => k.Item1 == id).Select(k => NuGetVersion.Parse(k.Item2)).ToList());
            }

            public Task DownloadAsync(string id, NuGetVersion version, string path, CancellationToken cancellationToken)
            {
                Downloads++;
                Downloading?.Invoke(id);
                var (files, dependencies) = _packages[(id, version.ToNormalizedString())];
                File.WriteAllBytes(path, Package(id, version.ToString(), new Spec(null, dependencies), files.Select(f => (f, Content)).ToArray()));
                return Task.CompletedTask;
            }
        }
    }
}
