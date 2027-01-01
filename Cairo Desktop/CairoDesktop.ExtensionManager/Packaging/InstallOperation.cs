using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    public enum InstallState
    {
        /// <summary>
        /// Other downloads have to finish first
        /// </summary>
        Waiting,
        Downloading,
        Paused,
        Installing,
        Installed,
        Failed,
        Canceled
    }

    /// <summary>
    /// Downloads and installs one extension. The download can be paused, and continues from where it stopped after a failure.
    /// Not thread-safe: use from the UI thread, where all changes are raised too.
    /// </summary>
    public class InstallOperation : INotifyPropertyChanged
    {
        private readonly PartialDownload _download;
        private readonly SemaphoreSlim _downloadSlots;
        private readonly ExtensionInstaller _installer;

        private CancellationTokenSource _interruption;
        private bool _isPausing;

        public event PropertyChangedEventHandler PropertyChanged;

        public ExtensionPackage Package { get; }

        public InstallState State { get; private set; }

        /// <summary>
        /// Why the operation failed, or null if it didn't
        /// </summary>
        public Exception Error { get; private set; }

        public long BytesReceived { get; private set; }

        /// <summary>
        /// Average speed since the download was started or resumed, or null if it is not known yet
        /// </summary>
        public double? BytesPerSecond { get; private set; }

        public bool CanPause => State == InstallState.Waiting || State == InstallState.Downloading;

        /// <summary>
        /// Whether the operation is paused or failed, and can continue
        /// </summary>
        public bool CanResume => State == InstallState.Paused || State == InstallState.Failed;

        public bool CanCancel => CanPause || CanResume;

        public bool IsFinished => State == InstallState.Installed || State == InstallState.Canceled;

        /// <param name="downloadSlots">Limits how many operations download at the same time</param>
        internal InstallOperation(ExtensionInstaller installer, ExtensionPackage package, SemaphoreSlim downloadSlots)
        {
            _installer = installer;
            _downloadSlots = downloadSlots;
            Package = package;

            if (package.FilePath == null)
            {
                _download = installer.CreateDownload(package);
            }
        }

        public void Pause()
        {
            if (CanPause)
            {
                _isPausing = true;
                _interruption.Cancel();
            }
        }

        public void Cancel()
        {
            if (CanPause)
            {
                _isPausing = false;
                _interruption.Cancel();
            }
            else if (CanResume)
            {
                Finish(InstallState.Canceled);
            }
        }

        /// <summary>
        /// Starts or resumes the operation. The task completes when it finishes, fails, or is paused, and never throws.
        /// </summary>
        internal async Task RunAsync()
        {
            using (_interruption = new CancellationTokenSource())
            {
                CancellationToken token = _interruption.Token;
                _isPausing = false;
                Error = null;

                try
                {
                    if (_download != null)
                    {
                        await DownloadAsync(token);
                    }

                    SetState(InstallState.Installing);
                    await _installer.InstallAsync(Package, _download?.FilePath ?? Package.FilePath, token);
                    Finish(InstallState.Installed);
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    // Interrupting a download can cause various exceptions on .NET Framework
                    if (_isPausing)
                    {
                        SetState(InstallState.Paused);
                    }
                    else
                    {
                        Finish(InstallState.Canceled);
                    }
                }
                catch (Exception e)
                {
                    Error = e;
                    SetState(InstallState.Failed);
                }
            }
        }

        private async Task DownloadAsync(CancellationToken token)
        {
            SetState(InstallState.Waiting);
            await _downloadSlots.WaitAsync(token);

            try
            {
                SetState(InstallState.Downloading);

                Stopwatch elapsed = null;
                long initialBytes = 0;

                var progress = new Progress<long>(bytes =>
                {
                    if (elapsed == null)
                    {
                        elapsed = Stopwatch.StartNew();
                        initialBytes = bytes;
                    }
                    else if (elapsed.Elapsed.TotalSeconds >= 0.5)
                    {
                        BytesPerSecond = (bytes - initialBytes) / elapsed.Elapsed.TotalSeconds;
                    }

                    BytesReceived = bytes;
                    OnPropertyChanged(nameof(BytesReceived));
                });

                await _installer.DownloadAsync(Package, _download, progress, token);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                BytesPerSecond = null;
                _downloadSlots.Release();
            }
        }

        private void Finish(InstallState state)
        {
            _download?.Reset();
            SetState(state);
        }

        private void SetState(InstallState state)
        {
            State = state;
            OnPropertyChanged(nameof(State));
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
