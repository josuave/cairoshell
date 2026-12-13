using CairoDesktop.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using System;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    [Obsolete("Use CairoDesktop.Extensions.Hosting.ExtensionLoader.LoadExtensions.")]
    public static class DependencyLoader
    {
        public static IServiceCollection LoadDependencies(this IServiceCollection serviceCollection, string path, string pattern = null)
        {
            serviceCollection.LoadExtensions(new[] { path }, pattern, new ShellLoggerAdapter(nameof(ExtensionLoader)));
            return serviceCollection;
        }
    }
}
