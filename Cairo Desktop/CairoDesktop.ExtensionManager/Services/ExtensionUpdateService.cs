using CairoDesktop.Application.Interfaces;
using CairoDesktop.Common;
using CairoDesktop.ExtensionManager.Packaging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Services
{
    /// <summary>
    /// Periodically checks whether installed extensions have updates. Updates are only installed when the user asks.
    /// </summary>
    public class ExtensionUpdateService : IHostedService
    {
        private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan Interval = TimeSpan.FromHours(12);

        private readonly ICairoApplication _cairoApplication;
        private readonly ExtensionInstaller _installer;
        private readonly ILogger<ExtensionUpdateService> _logger;
        private readonly Settings _settings;
        private readonly CancellationTokenSource _stopping = new CancellationTokenSource();

        private Timer _timer;

        /// <summary>
        /// Updates found by the last check that have not been installed. Only access from the UI thread.
        /// </summary>
        public IReadOnlyList<ExtensionPackage> Updates { get; private set; } = new List<ExtensionPackage>();

        /// <summary>
        /// Raised on the UI thread when <see cref="Updates"/> changes
        /// </summary>
        public event EventHandler UpdatesChanged;

        public ExtensionUpdateService(ICairoApplication cairoApplication, ExtensionInstaller installer, InstallQueue installQueue,
            ILogger<ExtensionUpdateService> logger, Settings settings)
        {
            _cairoApplication = cairoApplication;
            _installer = installer;
            _logger = logger;
            _settings = settings;

            installQueue.StateChanged += (sender, operation) =>
            {
                if (operation.State == InstallState.Installed)
                {
                    ClearUpdate(operation.Package.Name);
                }
            };
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _timer = new Timer(async state => await CheckInBackground(), null, InitialDelay, Interval);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Must complete synchronously. Cairo stops the host while its dispatcher is shutting down, so if this had to be awaited,
        /// the rest of Cairo's services would never be disposed. This is why BackgroundService isn't used.
        /// </summary>
        public Task StopAsync(CancellationToken cancellationToken)
        {
            _timer?.Dispose();
            _stopping.Cancel();
            return Task.CompletedTask;
        }

        private async Task CheckInBackground()
        {
            if (!_settings.CheckForExtensionUpdates)
            {
                return;
            }

            try
            {
                IReadOnlyList<ExtensionPackage> updates = await _installer.FindUpdatesAsync(_stopping.Token).ConfigureAwait(false);
                _cairoApplication.Dispatch(() => SetUpdates(updates));
            }
            catch (Exception e)
            {
                if (!_stopping.IsCancellationRequested)
                {
                    // Most likely offline, so try again next time
                    _logger.LogWarning($"Unable to check for extension updates: {e.Message}");
                }
            }
        }

        /// <summary>
        /// Checks for updates immediately. Must be called from the UI thread.
        /// </summary>
        public async Task CheckForUpdatesAsync()
        {
            SetUpdates(await _installer.FindUpdatesAsync());
        }

        /// <summary>
        /// Forgets about an update because the extension was changed. Must be called from the UI thread.
        /// </summary>
        public void ClearUpdate(string extensionName)
        {
            SetUpdates(Updates.Where(u => !string.Equals(u.Name, extensionName, StringComparison.OrdinalIgnoreCase)).ToList());
        }

        private void SetUpdates(IReadOnlyList<ExtensionPackage> updates)
        {
            Updates = updates;
            UpdatesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
