using CairoDesktop.Application.Interfaces;
using CairoDesktop.DynamicDesktop.Commands;
using CairoDesktop.DynamicDesktop.Services;
using CairoDesktop.Infrastructure.ObjectModel;
using Microsoft.Extensions.DependencyInjection;

namespace CairoDesktop.DynamicDesktop
{
    /// <summary>Desktop module: everything the host needs to wire this feature.</summary>
    public static class DynamicDesktopModule
    {
        public static IServiceCollection AddDynamicDesktopModule(this IServiceCollection services)
        {
            services.AddSingleton<IDesktopManager, DesktopManager>();
            services.AddSingleton<ICairoCommand, ToggleDesktopOverlayCommand>();
            return services;
        }
    }
}
