using CairoDesktop.Application.Interfaces;
using CairoDesktop.MenuBarExtensions.Commands;
using CairoDesktop.MenuBarExtensions.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CairoDesktop.MenuBarExtensions
{
    /// <summary>Inbox menu extras (clock, tray, search, volume...): everything the host needs to wire them.</summary>
    public static class MenuBarExtensionsModule
    {
        public static IServiceCollection AddMenuBarExtensionsModule(this IServiceCollection services)
        {
            services.AddHostedService<MenuExtraHotKeyService>();
            services.AddSingleton<IShellExtension, MenuBarExtensionsShellExtension>();
            services.AddSingleton<ICairoCommand, ToggleCalendarCommand>();
            services.AddSingleton<ICairoCommand, ToggleSearchCommand>();
            return services;
        }
    }
}
