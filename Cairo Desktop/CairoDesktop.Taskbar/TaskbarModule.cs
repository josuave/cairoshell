using CairoDesktop.Infrastructure.ObjectModel;
using CairoDesktop.Taskbar.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CairoDesktop.Taskbar
{
    /// <summary>Taskbar module: everything the host needs to wire this feature.</summary>
    public static class TaskbarModule
    {
        public static IServiceCollection AddTaskbarModule(this IServiceCollection services)
        {
            services.AddSingleton<IWindowService, TaskbarWindowService>();
            return services;
        }
    }
}
