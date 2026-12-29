using CairoDesktop.Application.Interfaces;
using CairoDesktop.Application.Structs;
using CairoDesktop.Common;
using CairoDesktop.Common.Localization;
using CairoDesktop.ExtensionManager.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace CairoDesktop.ExtensionManager.Commands
{
    public class OpenExtensionManagerCommand : ICairoCommand, IDisposable
    {
        public ICairoCommandInfo Info => _info;

        private readonly Settings _settings;
        private readonly ISettingsUIService _settingsUIService;
        private readonly ExtensionUpdateService _updateService;
        private readonly OpenExtensionManagerCommandInfo _info = new OpenExtensionManagerCommandInfo();

        public OpenExtensionManagerCommand(ISettingsUIService settingsUIService, ExtensionUpdateService updateService, Settings settings)
        {
            _settings = settings;
            _settingsUIService = settingsUIService;
            _updateService = updateService;

            _settings.PropertyChanged += Settings_PropertyChanged;
            _updateService.UpdatesChanged += UpdateService_UpdatesChanged;

            UpdateAvailability();
        }

        public bool Execute(params (string name, object value)[] parameters)
        {
            _settingsUIService.Show("extensions");
            return true;
        }

        private void UpdateService_UpdatesChanged(object sender, EventArgs e)
        {
            _info.HasUpdates = _updateService.Updates.Count > 0;
            UpdateAvailability();
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Settings.ExtensionsMenuItemVisibility))
            {
                UpdateAvailability();
            }
        }

        private void UpdateAvailability()
        {
            switch (_settings.ExtensionsMenuItemVisibility)
            {
                case 1:
                    _info.IsAvailable = _info.HasUpdates;
                    break;
                case 2:
                    _info.IsAvailable = false;
                    break;
                default:
                    _info.IsAvailable = true;
                    break;
            }
        }

        public void Dispose()
        {
            _settings.PropertyChanged -= Settings_PropertyChanged;
            _updateService.UpdatesChanged -= UpdateService_UpdatesChanged;
        }
    }

    public class OpenExtensionManagerCommandInfo : ICairoCommandInfo, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Identifier => "OpenExtensionManager";

        public string Description => "Opens the Extensions tab of the Cairo settings window.";

        public string Label => HasUpdates ? DisplayString.sExtensionManager_UpdatesAvailable : DisplayString.sExtensionManager;

        private bool _isAvailable = true;
        public bool IsAvailable
        {
            get => _isAvailable;
            internal set
            {
                if (_isAvailable != value)
                {
                    _isAvailable = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
                }
            }
        }

        public IReadOnlyCollection<CairoCommandParameter> Parameters => null;

        private bool _hasUpdates;
        internal bool HasUpdates
        {
            get => _hasUpdates;
            set
            {
                if (_hasUpdates != value)
                {
                    _hasUpdates = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
                }
            }
        }
    }
}
