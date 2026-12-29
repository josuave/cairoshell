using CairoDesktop.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition.Hosting;
using System.ComponentModel.Composition.Primitives;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ManagedShell.Common.Logging;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    public static class DependencyLoader
    {
        // Extensions that the user turned off
        private const string DisabledFolderName = "Disabled";

        /// <summary>
        /// Loads extensions from the top of a folder, and from each of its subfolders. A subfolder holds one extension
        /// with the libraries it needs, so it can't conflict with other extensions or prevent them from loading.
        /// </summary>
        public static IServiceCollection LoadDependencies(this IServiceCollection serviceCollection, string path, string pattern = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return serviceCollection;
            }

            if (!Directory.Exists(path))
            {
                return serviceCollection;
            }

            var directoryCatalog = string.IsNullOrWhiteSpace(pattern)
                ? new DirectoryCatalog(path)
                : new DirectoryCatalog(path, pattern);

            serviceCollection.LoadCatalog(directoryCatalog, path);

            foreach (string folder in Directory.GetDirectories(path))
            {
                if (string.Equals(Path.GetFileName(folder), DisabledFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    serviceCollection.LoadCatalog(CreateFolderCatalog(folder), folder);
                }
                catch (Exception ex)
                {
                    ShellLogger.Error($"DependencyLoader: Error loading {folder}: {ex.Message}");
                }
            }

            return serviceCollection;
        }

        private static ComposablePartCatalog CreateFolderCatalog(string folder)
        {
#if NETFRAMEWORK
            return new DirectoryCatalog(folder);
#else
            return new AggregateCatalog(ExtensionLoadContext.LoadFolder(folder).Select(assembly => new AssemblyCatalog(assembly)));
#endif
        }

        private static void LoadCatalog(this IServiceCollection serviceCollection, ComposablePartCatalog catalog, string path)
        {
            var importDefinition = BuildImportDefinition();
            try
            {
                using (var aggregateCatalog = new AggregateCatalog())
                {
                    aggregateCatalog.Catalogs.Add(catalog);
                    using (var compositionContainer = new CompositionContainer(aggregateCatalog))
                    {
                        IEnumerable<Export> exports = compositionContainer.GetExports(importDefinition);
                        IEnumerable<IDependencyRegistrant> modules = exports.Select(export => export.Value as IDependencyRegistrant).Where(m => m != null);
                        var registerComponent = new DependencyRegistrar(serviceCollection);
                        foreach (IDependencyRegistrant module in modules)
                        {
                            module.Register(registerComponent);
                        }
                    }
                }
            }
            catch (ReflectionTypeLoadException typeLoadException)
            {
                var builder = new StringBuilder();
                foreach (Exception loaderException in typeLoadException.LoaderExceptions)
                {
                    builder.AppendFormat("{0}\n", loaderException.Message);
                }

                ShellLogger.Error($"DependencyLoader: Error registering module from {path}: {builder}");
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"DependencyLoader: Error registering module from {path}: {ex.Message}");
            }
        }

        private static ImportDefinition BuildImportDefinition()
        {
            return new ImportDefinition(
                exportDefinition => true, typeof(IDependencyRegistrant).FullName, ImportCardinality.ZeroOrMore, isRecomposable: false, isPrerequisite: false);
        }
    }
}