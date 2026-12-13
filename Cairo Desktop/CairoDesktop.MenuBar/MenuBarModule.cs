using CairoDesktop.Application.Interfaces;
using CairoDesktop.Infrastructure.ObjectModel;
using CairoDesktop.MenuBar.Commands;
using CairoDesktop.MenuBar.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CairoDesktop.MenuBar
{
    /// <summary>Menu bar module: everything the host needs to wire this feature.</summary>
    public static class MenuBarModule
    {
        public static IServiceCollection AddMenuBarModule(this IServiceCollection services)
        {
            services.AddHostedService<MenuBarHotKeyService>();
            services.AddSingleton<IWindowService, MenuBarWindowService>();
            services.AddSingleton<ICairoCommand, ToggleCairoMenuCommand>();
            services.AddSingleton<ICairoCommand, ToggleProgramsMenuCommand>();
            return services;
        }
    }
}
