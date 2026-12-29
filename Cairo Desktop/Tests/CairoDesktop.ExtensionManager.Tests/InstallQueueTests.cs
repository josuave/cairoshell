using CairoDesktop.ExtensionManager.Packaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CairoDesktop.ExtensionManager.Tests
{
    /// <summary>
    /// Installs from a fake server through the real download code
    /// </summary>
    public sealed class InstallQueueTests : IDisposable
    {
        private static readonly byte[] Content = File.ReadAllBytes(typeof(InstallQueueTests).Assembly.Location);

        private readonly string _root = Path.Combine(Path.GetTempPath(), "CairoTests-" + Guid.NewGuid().ToString("N"));
        private readonly ExtensionPaths _paths;
        private readonly FakeServer _server = new FakeServer();
        private readonly ExtensionInstaller _installer;
        private readonly InstallQueue _queue;

        public InstallQueueTests()
        {
            _paths = new ExtensionPaths(Path.Combine(_root, "Cairo"), Path.Combine(_root, "Data"));
            Directory.CreateDirectory(_paths.ExtensionsFolder);
            _installer = new ExtensionInstaller(_paths, new GitHubReleaseSource(_server), new RuntimeTarget(false, 6), () => new string[0]);
            _queue = new InstallQueue(_installer);
        }

        public void Dispose() => Directory.Delete(_root, true);

        [Fact]
        public async Task ReportsEachState()
        {
            var states = new List<InstallState>();
            _queue.StateChanged += (sender, o) => states.Add(o.State);

            await _queue.InstallAsync(Package("Example"));

            Assert.Equal(new[] { InstallState.Waiting, InstallState.Downloading, InstallState.Installing, InstallState.Installed }, states);
            Assert.True(File.Exists(Path.Combine(_paths.ExtensionsFolder, "Example", "Example.dll")));
            Assert.Empty(Directory.GetFiles(_paths.DownloadsFolder));

            _queue.DismissInstalled();
            Assert.Empty(_queue.Operations);
        }

        [Fact]
        public async Task ContinuesAfterPausing()
        {
            _server.StopAt = 1000;
            Task task = _queue.InstallAsync(Package("Example"));
            InstallOperation operation = _queue.Operations[0];
            await _server.Stopped.Task;

            Assert.True(_queue.IsInstalling("example"));
            operation.Pause();
            await task;
            Assert.Equal(InstallState.Paused, operation.State);

            _server.StopAt = null;
            await _queue.ResumeAsync(operation);

            Assert.Equal(InstallState.Installed, operation.State);
            Assert.Equal(new long?[] { null, 1000 }, _server.Offsets);
        }

        [Fact]
        public async Task ContinuesAfterLosingConnection()
        {
            _server.FailAt = 1000;
            await _queue.InstallAsync(Package("Example"));
            InstallOperation operation = _queue.Operations[0];
            Assert.Equal(InstallState.Failed, operation.State);
            Assert.Equal(ExtensionError.NetworkFailure, Assert.IsType<ExtensionException>(operation.Error).Error);

            _server.FailAt = null;
            await _queue.ResumeAsync(operation);

            Assert.Equal(InstallState.Installed, operation.State);
            Assert.Null(operation.Error);
            Assert.Equal(new long?[] { null, 1000 }, _server.Offsets);
        }

        [Theory]
        [InlineData(true, false, 3)] // The file was replaced, so its beginning is requested again
        [InlineData(false, true, 2)] // The server sends the whole file instead of the rest
        public async Task StartsAgainWhenUnableToContinue(bool isReplaced, bool ignoresRange, int requests)
        {
            _server.FailAt = 1000;
            await _queue.InstallAsync(Package("Example"));

            _server.FailAt = null;
            _server.ETag = isReplaced ? "\"2\"" : _server.ETag;
            _server.IgnoresRange = ignoresRange;
            await _queue.ResumeAsync(_queue.Operations[0]);

            Assert.Equal(InstallState.Installed, _queue.Operations[0].State);
            Assert.Equal(requests, _server.Offsets.Count);
        }

        [Fact]
        public async Task CancelDeletesDownload()
        {
            _server.StopAt = 1000;
            Task task = _queue.InstallAsync(Package("Example"));
            await _server.Stopped.Task;

            _queue.Dismiss(_queue.Operations[0]);
            await task;

            Assert.Empty(_queue.Operations);
            Assert.Empty(Directory.GetFiles(_paths.DownloadsFolder));
            Assert.Empty(Directory.GetFiles(_paths.ExtensionsFolder, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task CancelWhilePaused()
        {
            _server.StopAt = 1000;
            Task task = _queue.InstallAsync(Package("Example"));
            await _server.Stopped.Task;
            _queue.Operations[0].Pause();
            await task;

            _queue.Dismiss(_queue.Operations[0]);

            Assert.Empty(_queue.Operations);
            Assert.Empty(Directory.GetFiles(_paths.DownloadsFolder));
        }

        [Fact]
        public async Task PausingLetsWaitingDownloadStart()
        {
            _server.StopAt = 1000;
            List<Task> tasks = new[] { "A", "B", "C", "D" }.Select(n => _queue.InstallAsync(Package(n))).ToList();
            await _server.Stopped.Task;
            InstallOperation waiting = _queue.Operations[3];
            Assert.Equal(InstallState.Waiting, waiting.State);

            _server.StopAt = null;
            _queue.Operations[0].Pause();
            await tasks[0];
            await tasks[3];

            Assert.Equal(InstallState.Installed, waiting.State);
            _queue.Operations[1].Cancel();
            _queue.Operations.First(o => o.Package.Name == "C").Cancel();
            await Task.WhenAll(tasks);
        }

        [Fact]
        public async Task RejectsFileLargerThanExpected()
        {
            await _queue.InstallAsync(Package("Example", Content.Length - 1));

            Assert.Equal(ExtensionError.CorruptDownload, Assert.IsType<ExtensionException>(_queue.Operations[0].Error).Error);
            Assert.Empty(Directory.GetFiles(_paths.DownloadsFolder));
        }

        [Fact]
        public async Task InstallsLocalFile()
        {
            string path = Path.Combine(_root, "Example.dll");
            File.WriteAllBytes(path, Content);

            await _queue.InstallAsync(ExtensionPackage.FromFile(path));

            Assert.Equal(InstallState.Installed, _queue.Operations[0].State);
            Assert.True(File.Exists(path));
        }

        [Fact]
        public async Task DismissesResultOfRemovedExtension()
        {
            await _queue.InstallAsync(Package("A"));
            await _queue.InstallAsync(Package("B"));

            _queue.DismissFinished("a");

            Assert.Equal("B", Assert.Single(_queue.Operations).Package.Name);
        }

        private static ExtensionPackage Package(string name, long? size = null)
        {
            var asset = new ReleaseAsset
            {
                Name = name + ".dll",
                DownloadUrl = "https://github.com/" + name,
                Size = size ?? Content.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(Content))
            };
            return ExtensionPackage.FromAsset(asset, "v1", new RepositoryReference("owner", "repo"));
        }

        private class FakeServer : HttpMessageHandler
        {
            public string ETag { get; set; } = "\"1\"";

            public bool IgnoresRange { get; set; }

            /// <summary>
            /// Position to stop sending at, without closing the connection
            /// </summary>
            public int? StopAt { get; set; }

            /// <summary>
            /// Position to close the connection at
            /// </summary>
            public int? FailAt { get; set; }

            public TaskCompletionSource Stopped { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            public List<long?> Offsets { get; } = new List<long?>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                long? offset = request.Headers.Range?.Ranges.Single().From;
                bool isPartial = offset != null && !IgnoresRange;

                lock (Offsets)
                {
                    Offsets.Add(offset);
                }

                var response = new HttpResponseMessage(isPartial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                {
                    Content = new StreamContent(new FakeStream(this, isPartial ? (int)offset : 0, StopAt, FailAt))
                };
                response.Headers.ETag = new EntityTagHeaderValue(ETag);

                if (isPartial)
                {
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset.Value, Content.Length - 1, Content.Length);
                }

                return Task.FromResult(response);
            }
        }

        private class FakeStream : MemoryStream
        {
            private readonly FakeServer _server;
            private readonly int? _stopAt;
            private readonly int? _failAt;

            public FakeStream(FakeServer server, int offset, int? stopAt, int? failAt) : base(Content, false)
            {
                _server = server;
                _stopAt = stopAt;
                _failAt = failAt;
                Position = offset;
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (Position == _failAt)
                {
                    throw new IOException("Connection lost");
                }

                if (Position == _stopAt)
                {
                    _server.Stopped.TrySetResult();
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return Read(buffer, offset, (int)Math.Min(count, (_stopAt ?? _failAt ?? Length) - Position));
            }
        }
    }
}
