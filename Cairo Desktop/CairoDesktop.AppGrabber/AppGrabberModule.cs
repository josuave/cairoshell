using CairoDesktop.AppGrabber.Commands;
using CairoDesktop.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace CairoDesktop.AppGrabber
{
    /// <summary>App Grabber module: everything the host needs to wire this feature.</summary>
    public static class AppGrabberModule
    {
        public static IServiceCollection AddAppGrabberModule(this IServiceCollection services)
        {
            services.AddSingleton<IAppGrabber, AppGrabberService>();
            services.AddSingleton<ICairoCommand, OpenAppGrabberCommand>();
            services.AddSingleton<ICairoCommand, AddToProgramsCommand>();
            services.AddSingleton<ICairoCommand, AddToQuickLaunchCommand>();
            return services;
        }
    }
}
