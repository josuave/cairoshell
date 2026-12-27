using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;

namespace CairoDesktop.Extensions.Hosting
{
    public static class ExtensionHostingServiceCollectionExtensions
    {
        /// <summary>Configuration section holding extension settings.</summary>
        public const string SectionName = "Extensions";

        /// <summary>Key (under <see cref="SectionName"/>) for the list of folders to scan, in priority order.</summary>
        public const string PathsKey = "Paths";

        /// <summary>Key (under <see cref="SectionName"/>) for an optional file search pattern.</summary>
        public const string SearchPatternKey = "SearchPattern";

        /// <summary>
        /// Loads extensions from the folders listed in <c>Extensions:Paths</c>.
        /// </summary>
        public static ExtensionLoadResult AddCairoExtensions(this IServiceCollection services, IConfiguration configuration, ILogger logger = null)
        {
            if (configuration == null)
            {
                throw new ArgumentNullException(nameof(configuration));
            }

            IConfigurationSection section = configuration.GetSection(SectionName);
            string[] paths = section.GetSection(PathsKey)
                .GetChildren()
                .Select(child => child.Value)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray();

            return services.LoadExtensions(paths, section[SearchPatternKey], logger);
        }
    }
}
