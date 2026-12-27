using CairoDesktop.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition.Hosting;
using System.ComponentModel.Composition.Primitives;
using System.IO;
using System.Linq;
using System.Reflection;

namespace CairoDesktop.Extensions.Hosting
{
    /// <summary>
    /// Discovers MEF-exported <see cref="IDependencyRegistrant"/> implementations in extension
    /// folders and lets them register services. A failure in one assembly or registrant does not
    /// prevent the others from loading.
    /// </summary>
    public static class ExtensionLoader
    {
        public const string DefaultSearchPattern = "*.dll";

        public static ExtensionLoadResult LoadExtensions(this IServiceCollection services, IEnumerable<string> paths, string searchPattern = null, ILogger logger = null)
        {
            if (services == null)
            {
                throw new ArgumentNullException(nameof(services));
            }

            logger = logger ?? NullLogger.Instance;
            var result = new ExtensionLoadResult();
            var seenAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var aggregateCatalog = new AggregateCatalog())
            {
                foreach (string file in EnumerateCandidateFiles(paths, searchPattern, logger))
                {
                    var catalog = TryCreateCatalog(file, seenAssemblies, result, logger);
                    if (catalog != null)
                    {
                        aggregateCatalog.Catalogs.Add(catalog);
                    }
                }

                if (aggregateCatalog.Catalogs.Count == 0)
                {
                    return result;
                }

                using (var container = new CompositionContainer(aggregateCatalog))
                {
                    IEnumerable<Export> exports;
                    try
                    {
                        exports = container.GetExports(BuildImportDefinition()).ToList();
                    }
                    catch (Exception ex)
                    {
                        Fail(result, logger, ex, "Unable to query extension exports: {0}", ex.Message);
                        return result;
                    }

                    foreach (Export export in exports)
                    {
                        RegisterExport(services, export, result, logger);
                    }
                }
            }

            return result;
        }

        private static IEnumerable<string> EnumerateCandidateFiles(IEnumerable<string> paths, string searchPattern, ILogger logger)
        {
            if (paths == null)
            {
                yield break;
            }

            string pattern = string.IsNullOrWhiteSpace(searchPattern) ? DefaultSearchPattern : searchPattern;

            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    continue;
                }

                string[] files;
                try
                {
                    files = Directory.GetFiles(path, pattern, SearchOption.TopDirectoryOnly);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unable to enumerate extension folder {0}: {1}", path, ex.Message);
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    yield return file;
                }
            }
        }

        private static AssemblyCatalog TryCreateCatalog(string file, HashSet<string> seenAssemblies, ExtensionLoadResult result, ILogger logger)
        {
            AssemblyName assemblyName;
            try
            {
                assemblyName = AssemblyName.GetAssemblyName(file);
            }
            catch (BadImageFormatException)
            {
                // Native or non-.NET dependency shipped alongside an extension; not an error.
                logger.LogDebug("Skipping non-managed file {0}", file);
                return null;
            }
            catch (Exception ex)
            {
                Fail(result, logger, ex, "Unable to read extension assembly {0}: {1}", file, ex.Message);
                return null;
            }

            if (!seenAssemblies.Add(assemblyName.FullName))
            {
                logger.LogDebug("Skipping duplicate extension assembly {0} at {1}", assemblyName.FullName, file);
                return null;
            }

            try
            {
                var catalog = new AssemblyCatalog(file);
                // Force type enumeration now so type load failures are attributed to this file.
                _ = catalog.Parts.ToList();
                return catalog;
            }
            catch (ReflectionTypeLoadException ex)
            {
                string details = string.Join("; ", ex.LoaderExceptions.Where(e => e != null).Select(e => e.Message).Distinct());
                Fail(result, logger, ex, "Unable to load extension assembly {0}: {1}", file, details);
            }
            catch (Exception ex)
            {
                Fail(result, logger, ex, "Unable to load extension assembly {0}: {1}", file, ex.Message);
            }

            return null;
        }

        private static void RegisterExport(IServiceCollection services, Export export, ExtensionLoadResult result, ILogger logger)
        {
            IDependencyRegistrant registrant;
            try
            {
                registrant = export.Value as IDependencyRegistrant;
            }
            catch (Exception ex)
            {
                Fail(result, logger, ex, "Unable to create extension registrant: {0}", ex.Message);
                return;
            }

            if (registrant == null)
            {
                return;
            }

            string name = registrant.GetType().FullName;

            // Register into a scratch collection so a registrant that throws midway leaves nothing behind.
            var pending = new ServiceCollection();
            try
            {
                registrant.Register(new DependencyRegistrar(pending));
            }
            catch (Exception ex)
            {
                Fail(result, logger, ex, "Extension registrant {0} failed: {1}", name, ex.Message);
                return;
            }

            foreach (ServiceDescriptor descriptor in pending)
            {
                services.Add(descriptor);
            }

            result.LoadedRegistrants.Add(name);
            logger.LogInformation("Loaded extension registrant {0} from {1}", name, registrant.GetType().Assembly.Location);
        }

        private static void Fail(ExtensionLoadResult result, ILogger logger, Exception ex, string format, params object[] args)
        {
            string message = string.Format(format, args);
            result.Errors.Add(message);
            logger.LogError(ex, "{Message}", message);
        }

        private static ImportDefinition BuildImportDefinition()
        {
            return new ImportDefinition(
                exportDefinition => true, typeof(IDependencyRegistrant).FullName, ImportCardinality.ZeroOrMore, isRecomposable: false, isPrerequisite: false);
        }
    }
}
