using CairoDesktop.AppGrabber;
using CairoDesktop.Application.Interfaces;
using CairoDesktop.Common;
using CairoDesktop.ExtensionManager;
using CairoDesktop.Infrastructure.Services;
using System;

namespace CairoDesktop.Services
{
    public class SettingsUIService : ISettingsUIService
    {
        private readonly IAppGrabber _appGrabber;
        private readonly ICairoApplication _cairoApplication;
        private readonly ICommandService _commandService;
        private readonly Func<ExtensionManagerView> _createExtensionManagerView;
        private readonly ShellManagerService _shellManager;
        private readonly IThemeService _themeService;
        private readonly IApplicationUpdateService _updateService;
        private readonly Settings _settings;

        internal SettingsUI SettingsUi;
        
        public SettingsUIService(ICairoApplication cairoApplication, IAppGrabber appGrabber, IApplicationUpdateService updateService,
            ShellManagerService shellManager, IThemeService themeService, ICommandService commandService,
            Func<ExtensionManagerView> createExtensionManagerView, Settings settings)
        {
            _appGrabber = appGrabber;
            _cairoApplication = cairoApplication;
            _commandService = commandService;
            _createExtensionManagerView = createExtensionManagerView;
            _shellManager = shellManager;
            _themeService = themeService;
            _updateService = updateService;
            _settings = settings;
        }
        
        public void Show()
        {
            if (SettingsUi == null)
            {
                SettingsUi = new SettingsUI(_cairoApplication, this, _shellManager, _updateService, _appGrabber, _themeService, _commandService, _createExtensionManagerView(), _settings);
            }
            
            SettingsUi.Show();
            SettingsUi.Activate();
        }

        public void Show(string tabIdentifier)
        {
            // Eventually extensions should be able to add their own tab to the settings window. To show their tab, they pass their extension GUID here.

            Show();
            
            switch (tabIdentifier)
            {
                case "desktop":
                    SettingsUi.TabDesktop.IsSelected = true;
                    break;
                case "extensions":
                    SettingsUi.TabExtensions.IsSelected = true;
                    break;
            }
        }
    }
}