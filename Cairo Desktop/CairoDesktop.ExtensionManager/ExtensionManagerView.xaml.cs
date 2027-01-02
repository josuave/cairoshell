using CairoDesktop.Application.Interfaces;
using CairoDesktop.Common;
using CairoDesktop.Common.Localization;
using CairoDesktop.ExtensionManager.Packaging;
using CairoDesktop.ExtensionManager.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CairoDesktop.ExtensionManager
{
    /// <summary>
    /// The Extensions tab of the settings window
    /// </summary>
    public partial class ExtensionManagerView : UserControl
    {
        private static readonly DependencyPropertyKey IsIdlePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsIdle), typeof(bool), typeof(ExtensionManagerView), new PropertyMetadata(true));

        public static readonly DependencyProperty IsIdleProperty = IsIdlePropertyKey.DependencyProperty;

        private readonly ICommandService _commandService;
        private readonly ObservableCollection<ExtensionViewModel> _extensions = new ObservableCollection<ExtensionViewModel>();
        private readonly ExtensionInstaller _installer;
        private readonly InstallQueue _installQueue;
        private readonly ILogger<ExtensionManagerView> _logger;
        private readonly ObservableCollection<InstallViewModel> _operations = new ObservableCollection<InstallViewModel>();
        private readonly ExtensionUpdateService _updateService;

        private IInputElement _focusedElement;
        private Window _window;

        /// <summary>
        /// Raised after a change, with whether Cairo needs to be restarted for it to take effect
        /// </summary>
        public event EventHandler<bool> RestartPendingChanged;

        /// <summary>
        /// False while searching or asking for confirmation. Installing continues in the background instead.
        /// </summary>
        public bool IsIdle
        {
            get => (bool)GetValue(IsIdleProperty);
            private set
            {
                // Disabling the focused button clears its focus, so restore it once the button is enabled again
                if (!value && _focusedElement == null && IsKeyboardFocusWithin)
                {
                    _focusedElement = Keyboard.FocusedElement;
                }

                SetValue(IsIdlePropertyKey, value);
                RestoreFocus();
            }
        }

        public ExtensionManagerView(ICommandService commandService, ExtensionInstaller installer, InstallQueue installQueue,
            ExtensionUpdateService updateService, ILogger<ExtensionManagerView> logger, Settings settings)
        {
            _commandService = commandService;
            _installer = installer;
            _installQueue = installQueue;
            _logger = logger;
            _updateService = updateService;

            InitializeComponent();

            CheckAutomaticallyCheckBox.DataContext = settings;
            MenuItemComboBox.DataContext = settings;
            ExtensionList.ItemsSource = _extensions;
            OperationList.ItemsSource = _operations;
        }

        #region Actions
        private async Task FindAndInstall(string source)
        {
            IReadOnlyList<ExtensionPackage> packages = null;

            await Run(DisplayString.sExtensionManager_StatusSearching, async () =>
            {
                packages = await _installer.FindPackagesAsync(source);
                StatusText.Text = "";
            });

            // The window may have been closed while searching
            if (packages != null && _window.IsVisible)
            {
                ConfirmInstall(packages);
            }
        }

        /// <summary>
        /// Offers to install an extension that another one needs. It may be from someone else, so the user has to agree to it separately.
        /// </summary>
        private async Task FindAndInstallDependency(ExtensionDependency dependency, string neededBy)
        {
            IReadOnlyList<ExtensionPackage> packages = null;

            await Run(DisplayString.sExtensionManager_StatusSearching, async () =>
            {
                packages = await _installer.FindPackagesAsync(dependency, neededBy);
                StatusText.Text = "";
            });

            if (packages != null && _window.IsVisible)
            {
                ConfirmInstall(packages, neededBy);
            }
        }

        private void ConfirmInstall(IReadOnlyList<ExtensionPackage> packages, string neededBy = null)
        {
            string message = string.Format(DisplayString.sExtensionManager_InstallWarning, packages[0].Repository?.ToString() ?? packages[0].FilePath);

            if (neededBy != null)
            {
                message = string.Format(DisplayString.sExtensionManager_InstallNeededBy, neededBy) + "\n\n" + message;
            }

            if (packages.Count == 1)
            {
                if (packages[0].Asset?.Size is long size)
                {
                    message += "\n" + string.Format(DisplayString.sExtensionManager_InstallSize, InstallViewModel.FormatSize(size));
                }

                TrackDialog(CairoMessage.ShowOkCancel(message,
                    string.Format(DisplayString.sExtensionManager_InstallTitle, packages[0].Name),
                    CairoMessageImage.Warning, DisplayString.sExtensionManager_Install, null,
                    result =>
                    {
                        if (result == true)
                        {
                            Install(packages);
                        }
                    }));
                return;
            }

            var picker = new ExtensionPicker(packages);
            CairoMessage.ShowControl(message,
                DisplayString.sExtensionManager_InstallMultipleTitle,
                CairoMessageImage.Warning, picker, DisplayString.sExtensionManager_Install, null,
                result =>
                {
                    if (result != true)
                    {
                        return;
                    }

                    if (picker.SelectedPackages.Count == 0)
                    {
                        StatusText.Text = DisplayString.sExtensionManager_StatusNoneSelected;
                        return;
                    }

                    Install(picker.SelectedPackages);
                });
            TrackDialog(Window.GetWindow(picker));
        }

        /// <summary>
        /// Makes a dialog belong to this window, and prevents other changes until it closes
        /// </summary>
        private void TrackDialog(Window dialog)
        {
            IsIdle = false;
            dialog.Owner = _window;
            dialog.Closed += (sender, e) => IsIdle = true;
        }

        private void Install(IEnumerable<ExtensionPackage> packages)
        {
            StatusText.Text = "";
            SourceInput.Clear();
            ListScrollViewer.ScrollToTop();

            foreach (ExtensionPackage package in packages)
            {
                // Progress and errors are shown in the list
                _ = _installQueue.InstallAsync(package);
            }
        }

        private void SetEnabled(ExtensionInfo extension, bool isEnabled)
        {
            Try(() => _installer.SetEnabled(extension, isEnabled));
        }

        private void ConfirmRemove(ExtensionInfo extension)
        {
            TrackDialog(CairoMessage.ShowOkCancel(DisplayString.sExtensionManager_RemoveMessage,
                string.Format(DisplayString.sExtensionManager_RemoveTitle, extension.Name),
                CairoMessageImage.Information, DisplayString.sExtensionManager_Remove, null,
                result =>
                {
                    if (result == true)
                    {
                        Try(() =>
                        {
                            _installer.Remove(extension);
                            _installQueue.DismissFinished(extension.Name);
                            _updateService.ClearUpdate(extension.Name);
                            RefreshOperations();
                            StatusText.Text = string.Format(DisplayString.sExtensionManager_StatusRemoved, extension.Name);
                        });
                    }
                }));
        }

        /// <summary>
        /// Runs an operation, preventing other changes until it finishes, and displays any error
        /// </summary>
        private async Task Run(string status, Func<Task> operation)
        {
            if (!IsIdle)
            {
                return;
            }

            IsIdle = false;
            StatusText.Text = status;

            try
            {
                await operation();
            }
            catch (Exception e)
            {
                ShowError(e);
            }
            finally
            {
                IsIdle = true;
            }
        }

        /// <summary>
        /// Changes an extension, and displays any error
        /// </summary>
        private void Try(Action change)
        {
            StatusText.Text = "";

            try
            {
                change();
            }
            catch (Exception e)
            {
                ShowError(e);
            }

            RefreshExtensions();
        }

        private void ShowError(Exception exception)
        {
            if (exception is ExtensionException)
            {
                _logger.LogInformation($"Extension Manager: {exception.Message}");
            }
            else
            {
                _logger.LogError($"Extension Manager: {exception}");
            }

            StatusText.Text = ErrorMessage.Get(exception);
        }
        #endregion

        #region Display
        private void RefreshExtensions()
        {
            try
            {
                IReadOnlyList<ExtensionInfo> extensions = _installer.GetExtensions();

                // Keep the rows if possible, so that focus isn't lost
                if (!extensions.Select(e => (e.Name, e.Origin)).SequenceEqual(_extensions.Select(e => (e.Info.Name, e.Info.Origin))))
                {
                    _extensions.Clear();

                    foreach (ExtensionInfo extension in extensions)
                    {
                        _extensions.Add(new ExtensionViewModel(extension, SetEnabled));
                    }
                }

                for (int i = 0; i < extensions.Count; i++)
                {
                    string name = extensions[i].Name;

                    _extensions[i].Refresh(extensions[i],
                        _updateService.Updates.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)),
                        !_installQueue.IsInstalling(name));
                }

                RestartPendingChanged?.Invoke(this, _installer.IsRestartPending);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                ShowError(e);
            }

            UpdateEmptyText();
        }

        private void RefreshOperations()
        {
            foreach (InstallViewModel removed in _operations.Where(o => !_installQueue.Operations.Contains(o.Operation)).ToList())
            {
                _operations.Remove(removed);
            }

            foreach (InstallOperation added in _installQueue.Operations.Where(o => _operations.All(vm => vm.Operation != o)).ToList())
            {
                _operations.Add(new InstallViewModel(added));
            }

            UpdateEmptyText();
        }

        private void UpdateEmptyText()
        {
            NoExtensionsText.Visibility = _extensions.Count > 0 || _operations.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RestoreFocus()
        {
            // Taking focus from another of Cairo's windows would close its open menus, so wait until this one is activated
            if (IsIdle && _window?.IsActive == true && IsVisible)
            {
                _focusedElement?.Focus();
                _focusedElement = null;
            }
        }
        #endregion

        #region Event handlers
        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            // This is also raised each time the tab is selected
            StopListening();
            _window = Window.GetWindow(this);
            _window.Activated += Window_Activated;
            _installQueue.StateChanged += InstallQueue_StateChanged;
            _updateService.UpdatesChanged += UpdateService_UpdatesChanged;

            RefreshOperations();
            RefreshExtensions();
        }

        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            StopListening();
            _installQueue.DismissInstalled();
        }

        private void StopListening()
        {
            if (_window != null)
            {
                _window.Activated -= Window_Activated;
            }

            _installQueue.StateChanged -= InstallQueue_StateChanged;
            _updateService.UpdatesChanged -= UpdateService_UpdatesChanged;
        }

        private void Window_Activated(object sender, EventArgs e)
        {
            RestoreFocus();
        }

        private async void InstallQueue_StateChanged(object sender, InstallOperation operation)
        {
            if (operation.State == InstallState.Failed)
            {
                _logger.LogWarning($"Extension Manager: Unable to install {operation.Package.Name}: {operation.Error}");
            }

            RefreshOperations();
            RefreshExtensions();

            // It continues by itself once the other extension is installed
            if (operation.State == InstallState.Failed && operation.Error is ExtensionException e && e.Dependency != null &&
                !_installQueue.Operations.Any(o => o.CanPause && e.Dependency.IsSatisfiedBy(o.Package)))
            {
                await FindAndInstallDependency(e.Dependency, operation.Package.Name);
            }
        }

        private void UpdateService_UpdatesChanged(object sender, EventArgs e)
        {
            RefreshExtensions();
        }

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            await InstallFromInput();
        }

        private async void SourceInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await InstallFromInput();
            }
        }

        private async Task InstallFromInput()
        {
            if (!string.IsNullOrWhiteSpace(SourceInput.Text))
            {
                await FindAndInstall(SourceInput.Text);
            }
        }

        private async void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = string.Format("{0} ({1})|{1}", DisplayString.sExtensionManager_FileType, $"*{ExtensionPackage.NuGetFileType};*.zip;*.dll")
            };

            if (dialog.ShowDialog(_window) == true)
            {
                await FindAndInstall(dialog.FileName);
            }
        }

        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            GetOperation(sender).Pause();
        }

        private async void ResumeButton_Click(object sender, RoutedEventArgs e)
        {
            await _installQueue.ResumeAsync(GetOperation(sender));
        }

        private void DismissButton_Click(object sender, RoutedEventArgs e)
        {
            _installQueue.Dismiss(GetOperation(sender));
            RefreshOperations();
        }

        private void UpdateButton_Click(object sender, RoutedEventArgs e)
        {
            // The user already chose to trust this repository when installing from it
            Install(new[] { GetExtension(sender).Update });
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            ConfirmRemove(GetExtension(sender).Info);
        }

        private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            await Run(DisplayString.sExtensionManager_StatusChecking, async () =>
            {
                await _updateService.CheckForUpdatesAsync();

                StatusText.Text = _updateService.Updates.Count > 0
                    ? DisplayString.sExtensionManager_StatusUpdatesFound
                    : DisplayString.sExtensionManager_StatusUpToDate;
            });
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            Try(() =>
            {
                Directory.CreateDirectory(_installer.ExtensionsFolder);
                _commandService.InvokeCommand("OpenLocationInWindow", ("Path", _installer.ExtensionsFolder));
            });
        }

        private static ExtensionViewModel GetExtension(object sender)
        {
            return (ExtensionViewModel)((FrameworkElement)sender).DataContext;
        }

        private static InstallOperation GetOperation(object sender)
        {
            return ((InstallViewModel)((FrameworkElement)sender).DataContext).Operation;
        }
        #endregion
    }
}
