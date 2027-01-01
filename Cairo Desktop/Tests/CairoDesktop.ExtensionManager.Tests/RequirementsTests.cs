using CairoDesktop.ExtensionManager.Packaging;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CairoDesktop.ExtensionManager.Tests
{
    /// <summary>
    /// Installs extensions that need NuGet packages and other extensions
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

            await Install("A", "v1", NuGet("Lib", "1.0.0"));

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

            await Install("A", "v1", NuGet("Lib", "1.0.0"));
            Assert.Equal("1.0.0", LibraryVersion("Lib"));

            await Install("B", "v1", NuGet("Lib", "[1.0.1, 2.0.0)"));
            Assert.Equal("1.1.0", LibraryVersion("Lib"));

            // The version that is already installed is suitable
            await Install("C", "v1", NuGet("Lib", "1.0.0"));
            Assert.Equal("1.1.0", LibraryVersion("Lib"));
            Assert.Equal(2, _nuGet.Downloads);
        }

        [Fact]
        public async Task ReportsConflictWithoutChangingAnything()
        {
            _nuGet.Add("Lib", "1.0.0");
            _nuGet.Add("Lib", "2.0.0");
            await Install("A", "v1", NuGet("Lib", "[1.0.0]"));

            ExtensionException e = await AssertError(ExtensionError.LibraryConflict, () => Install("B", "v1", NuGet("Lib", "2.0.0")));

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
            await Install("A", "v1", NuGet("Lib", "1.0.0"));
            await Install("B", "v1", NuGet("Inner", "1.0.0"));

            _installer.Remove(Find("A"));
            Assert.Equal(new[] { "B.dll", "Inner.dll" }, Files());

            _installer.Remove(Find("B"));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task RemovesLibraryThatUpdateNoLongerNeeds()
        {
            _nuGet.Add("Lib", "1.0.0");
            await Install("A", "v1", NuGet("Lib", "1.0.0"));

            // It can also be included in the extension instead
            await Install("A", "v2", "{}", "Lib.dll");
            Assert.Equal(new[] { "A.dll", "Lib.dll" }, Files());
            Assert.Empty(Manifest().Libraries);

            await Install("A", "v3", "{}");
            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task UsesLibraryIncludedWithCairo()
        {
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "Lib.dll"), Assembly);
            _nuGet.Add("Lib", "1.0.0");

            await Install("A", "v1", NuGet("Lib", "1.0.0"));

            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task SkipsPackageForIncludedLibraryWithoutSuitableFiles()
        {
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "System.Old.dll"), Assembly);
            _nuGet.AddFiles("System.Old", "1.0.0", "lib/net46/System.Old.dll", "runtimes/win/lib/net46/System.Old.dll");

            await Install("A", "v1", NuGet("System.Old", "1.0.0"));

            Assert.Equal(new[] { "A.dll" }, Files());
        }

        [Fact]
        public async Task ReportsLibraryNewerThanCairos()
        {
            _nuGet.Add("Lib", "1.0.0");
            File.WriteAllBytes(Path.Combine(_paths.ApplicationFolder, "Lib.dll"), Assembly);
            // Any assembly with a higher version
            _nuGet.Content = File.ReadAllBytes(typeof(NuGetVersion).Assembly.Location);

            await AssertError(ExtensionError.LibraryOlderInCairo, () => Install("A", "v1", NuGet("Lib", "1.0.0")));
        }

        [Fact]
        public async Task ReportsUnsuitableLibraries()
        {
            _nuGet.AddFiles("Old", "1.0.0", "lib/net48/Old.dll");
            _nuGet.AddFiles("Native", "1.0.0", "lib/net6.0/Native.dll", "runtimes/win-x64/native/sqlite.dll");

            await AssertError(ExtensionError.LibraryNotSupported, () => Install("A", "v1", NuGet("Old", "1.0.0")));
            await AssertError(ExtensionError.LibraryNotSupported, () => Install("A", "v1", NuGet("Native", "1.0.0")));
            await AssertError(ExtensionError.LibraryNotFound, () => Install("A", "v1", NuGet("Missing", "1.0.0")));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task DoesNotShareFilesBetweenLibrariesAndExtensions()
        {
            _nuGet.Add("Lib", "1.0.0");
            await Install("A", "v1", "{}", "Lib.dll");

            await AssertError(ExtensionError.IncludedWithExtension, () => Install("B", "v1", NuGet("Lib", "1.0.0")));

            _installer.Remove(Find("A"));
            File.WriteAllText(Path.Combine(_paths.ExtensionsFolder, "Lib.dll"), "manual");
            await AssertError(ExtensionError.AddedManually, () => Install("B", "v1", NuGet("Lib", "1.0.0")));
            Assert.Equal(new[] { "Lib.dll" }, Files());
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("null")]
        [InlineData("{ \"nuget\": null }")]
        [InlineData("{ \"nuget\": { \"../Lib\": \"1.0.0\" } }")]
        [InlineData("{ \"nuget\": { \"Lib\": \"1.*\" } }")]
        [InlineData("{ \"extensions\": { \"owner\": \"*\" } }")]
        [InlineData("{ \"extensions\": { \"owner/repo\": \"1.*\" } }")]
        [InlineData("{ \"extensions\": { \"owner/repo\": null } }")]
        public async Task ReportsInvalidRequirements(string json)
        {
            await AssertError(ExtensionError.InvalidRequirements, () => Install("A", "v1", json));
        }

        [Theory]
        [InlineData("owner/B", "1.0.0", "v1.2", true)]
        [InlineData("owner/b/b", "1.2.0", "1.2.0", true)]
        [InlineData("owner/B", "1.3.0", "v1.2", false)]
        [InlineData("owner/B/Other", "*", "v1.2", false)]
        [InlineData("owner/B", "1.0.0", "latest", false)]
        [InlineData("owner/B", "*", "latest", true)]
        public async Task ChecksForOtherExtension(string source, string range, string installedTag, bool isSuitable)
        {
            await Install("B", installedTag, "{}");
            Task Act() => Install("A", "v1", Extension(source, range));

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
        }

        [Fact]
        public async Task KeepsExtensionThatAnotherNeeds()
        {
            await Install("B", "v1.0", "{}");
            await Install("A", "v1", Extension("owner/B", "1.0.0"));

            Assert.Equal("A", Assert.Throws<ExtensionException>(() => _installer.Remove(Find("B"))).Extension);
            Assert.Throws<ExtensionException>(() => _installer.SetEnabled(Find("B"), false));
            await AssertError(ExtensionError.NeededByExtension, () => Install("B", "v0.9", "{}"));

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
            await queue.InstallAsync(Release("A", "v1", Extension("owner/B", "1.0.0")));

            InstallOperation waiting = Assert.Single(queue.Operations);
            ExtensionDependency dependency = Assert.IsType<ExtensionException>(waiting.Error).Dependency;
            Release("B", "v1.0", "{}");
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
            await Install("A", "v1", NuGet("Lib", "1.0.0"));
            _nuGet.Downloading = id =>
            {
                _nuGet.Downloading = null;
                _installer.Remove(Find("A"));
            };

            await Install("B", "v1", "{ \"nuget\": { \"Lib\": \"1.0.0\", \"Other\": \"1.0.0\" } }");

            Assert.Equal(new[] { "B.dll", "Lib.dll", "Other.dll" }, Files());
        }

        private static string NuGet(string id, string range) => $"{{ \"nuget\": {{ \"{id}\": \"{range}\" }} }}";

        private static string Extension(string source, string range) => $"{{ \"extensions\": {{ \"{source}\": \"{range}\" }} }}";

        private ExtensionPackage Release(string name, string tag, string requirements, params string[] files)
        {
            var entries = files.Append(name + ".dll").Select(f => (f, Assembly)).Append((ExtensionRequirements.FileName, System.Text.Encoding.UTF8.GetBytes(requirements)));
            var asset = new ReleaseAsset { Name = $"{name}-net6.0-windows.zip" };
            _releases.Add($"owner/{name}", tag, asset, Zip(entries));
            return ExtensionPackage.FromAsset(asset, tag, new RepositoryReference("owner", name));
        }

        private async Task Install(string name, string tag, string requirements, params string[] files)
        {
            ExtensionPackage package = Release(name, tag, requirements, files);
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

        private static byte[] Zip(IEnumerable<(string name, byte[] content)> files)
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (var (name, content) in files)
                    {
                        using (Stream entry = archive.CreateEntry(name).Open())
                        {
                            entry.Write(content);
                        }
                    }
                }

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
                string nuspec = "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><dependencies><group targetFramework=\".NETStandard2.0\">" +
                    string.Concat(dependencies.Select(d => $"<dependency id=\"{d.Item1}\" version=\"{d.Item2}\" />")) + "</group></dependencies></metadata></package>";
                File.WriteAllBytes(path, Zip(files.Select(f => (f, Content)).Append((id + ".nuspec", System.Text.Encoding.UTF8.GetBytes(nuspec)))));
                return Task.CompletedTask;
            }
        }
    }
}
