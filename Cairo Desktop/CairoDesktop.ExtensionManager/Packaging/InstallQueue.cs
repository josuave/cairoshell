using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// The extensions that are being installed. Continues when the window that started them is closed. Only use from the UI thread.
    /// </summary>
    public class InstallQueue
    {
        private const int MaxDownloads = 3;

        private readonly SemaphoreSlim _downloadSlots = new SemaphoreSlim(MaxDownloads);
        private readonly ExtensionInstaller _installer;
        private readonly ObservableCollection<InstallOperation> _operations = new ObservableCollection<InstallOperation>();

        /// <summary>
        /// Operations that are in progress, or whose result has not been dismissed
        /// </summary>
        public ReadOnlyObservableCollection<InstallOperation> Operations { get; }

        /// <summary>
        /// Raised when an operation changes to another state
        /// </summary>
        public event EventHandler<InstallOperation> StateChanged;

        public InstallQueue(ExtensionInstaller installer)
        {
            _installer = installer;
            Operations = new ReadOnlyObservableCollection<InstallOperation>(_operations);
        }

        /// <summary>
        /// Starts installing an extension, instead of any other version of it that is still being installed
        /// </summary>
        public Task InstallAsync(ExtensionPackage package)
        {
            foreach (InstallOperation existing in _operations.Where(o => IsFor(o, package.Name)).ToList())
            {
                existing.Cancel();
                _operations.Remove(existing);
            }

            var operation = new InstallOperation(_installer, package, _downloadSlots);
            operation.PropertyChanged += (sender, e) =>
            {
                if (e.PropertyName != nameof(InstallOperation.State))
                {
                    return;
                }

                if (operation.State == InstallState.Canceled)
                {
                    _operations.Remove(operation);
                }

                StateChanged?.Invoke(this, operation);

                if (operation.State == InstallState.Installed)
                {
                    ResumeDependents(package);
                }
            };
            _operations.Add(operation);

            return operation.RunAsync();
        }

        /// <summary>
        /// Continues an operation that is paused or failed
        /// </summary>
        public Task ResumeAsync(InstallOperation operation)
        {
            return operation.CanResume ? operation.RunAsync() : Task.CompletedTask;
        }

        /// <summary>
        /// Continues operations that failed because they need an extension that is now installed
        /// </summary>
        private void ResumeDependents(ExtensionPackage installed)
        {
            foreach (InstallOperation operation in _operations.Where(o => o.State == InstallState.Failed &&
                o.Error is ExtensionException e && e.Dependency?.IsSatisfiedBy(installed) == true).ToList())
            {
                _ = ResumeAsync(operation);
            }
        }

        public void Dismiss(InstallOperation operation)
        {
            operation.Cancel();

            if (operation.IsFinished)
            {
                _operations.Remove(operation);
            }
        }

        public void DismissInstalled()
        {
            foreach (InstallOperation operation in _operations.Where(o => o.State == InstallState.Installed).ToList())
            {
                _operations.Remove(operation);
            }
        }

        /// <summary>
        /// Dismisses the result of installing an extension, because it was changed since
        /// </summary>
        public void DismissFinished(string extensionName)
        {
            foreach (InstallOperation operation in _operations.Where(o => IsFor(o, extensionName) && o.IsFinished).ToList())
            {
                _operations.Remove(operation);
            }
        }

        /// <summary>
        /// Whether an extension is about to change, so it shouldn't be changed in another way
        /// </summary>
        public bool IsInstalling(string extensionName)
        {
            return _operations.Any(o => IsFor(o, extensionName) && !o.IsFinished && o.State != InstallState.Failed);
        }

        private static bool IsFor(InstallOperation operation, string extensionName)
        {
            return string.Equals(operation.Package.Name, extensionName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
