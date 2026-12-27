using CairoDesktop.Application.Interfaces;
using CairoDesktop.Infrastructure.ObjectModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    /// <summary>
    /// Adds the services registered by extensions to Cairo's own, so that extensions can add to Cairo but not replace parts of it,
    /// and so that an extension which fails to construct doesn't take the others down with it.
    /// </summary>
    internal static class ExtensionServiceRegistration
    {
        // Services that Cairo consumes as a collection. Extensions may add to these; anything else Cairo registers is reserved.
        private static readonly HashSet<Type> AdditiveServices = new HashSet<Type>
        {
            typeof(IShellExtension),
            typeof(ICairoCommand),
            typeof(IWindowService),
            typeof(IHostedService),
            typeof(ILoggerProvider)
        };

        [ThreadStatic]
        private static HashSet<ServiceDescriptor> _creating;

        internal static void Merge(IServiceCollection services, IServiceCollection extensionServices)
        {
            var reserved = new HashSet<Type>(services.Select(descriptor => descriptor.ServiceType).Where(type => !AdditiveServices.Contains(type)));
            var blocked = new List<string>();

            foreach (var descriptor in extensionServices)
            {
                if (IsReserved(descriptor.ServiceType, reserved))
                {
                    blocked.Add($"Ignored {descriptor.ServiceType.FullName} registered by an extension ({GetImplementationName(descriptor)}): extensions can't replace Cairo's own services.");
                    continue;
                }

                services.Add(Isolate(descriptor));
            }

            if (blocked.Count > 0)
            {
                // The log isn't available until the host has been built
                services.AddSingleton<IHostedService>(provider => new BlockedServiceReporter(provider.GetRequiredService<ILogger<BlockedServiceReporter>>(), blocked));
            }
        }

        private static bool IsReserved(Type serviceType, HashSet<Type> reserved)
        {
            if (reserved.Contains(serviceType))
            {
                return true;
            }

            if (!serviceType.IsGenericType)
            {
                return false;
            }

            // Registering IEnumerable<T> itself would replace the whole collection
            if (serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                Type itemType = serviceType.GetGenericArguments()[0];
                return AdditiveServices.Contains(itemType) || reserved.Contains(itemType);
            }

            // e.g. ILogger<Foo>, when Cairo has registered ILogger<>
            return reserved.Contains(serviceType.GetGenericTypeDefinition());
        }

        private static ServiceDescriptor Isolate(ServiceDescriptor descriptor)
        {
            if (descriptor.IsKeyedService || descriptor.ImplementationType == null)
            {
                return descriptor;
            }

            Type serviceType = descriptor.ServiceType;
            if (serviceType != typeof(IShellExtension) && serviceType != typeof(ICairoCommand) &&
                serviceType != typeof(IWindowService) && serviceType != typeof(IHostedService))
            {
                return descriptor;
            }

            return ServiceDescriptor.Describe(serviceType, provider => Create(provider, descriptor), descriptor.Lifetime);
        }

        /// <summary>
        /// Returns null if the service could not be created, except for hosted services since the .NET host doesn't allow null.
        /// </summary>
        private static object Create(IServiceProvider provider, ServiceDescriptor descriptor)
        {
            var creating = _creating ?? (_creating = new HashSet<ServiceDescriptor>());

            // The container can't see dependencies through a factory, so detect cycles here rather than overflow the stack
            if (!creating.Add(descriptor))
            {
                throw new InvalidOperationException($"A circular dependency was detected for {GetImplementationName(descriptor)}.");
            }

            try
            {
                return ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType);
            }
            catch (Exception ex)
            {
                provider.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(ExtensionServiceRegistration).FullName)
                    .LogError(ex, $"Unable to create {descriptor.ServiceType.Name} {GetImplementationName(descriptor)}: {ex.Message}");

                return descriptor.ServiceType == typeof(IHostedService) ? new EmptyHostedService() : null;
            }
            finally
            {
                creating.Remove(descriptor);
            }
        }

        private static string GetImplementationName(ServiceDescriptor descriptor)
        {
            Type type = descriptor.IsKeyedService ? descriptor.KeyedImplementationType : descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType();
            return type?.AssemblyQualifiedName ?? "unknown type";
        }

        private sealed class EmptyHostedService : IHostedService
        {
            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private sealed class BlockedServiceReporter : IHostedService
        {
            private readonly ILogger _logger;
            private readonly List<string> _messages;

            public BlockedServiceReporter(ILogger logger, List<string> messages)
            {
                _logger = logger;
                _messages = messages;
            }

            public Task StartAsync(CancellationToken cancellationToken)
            {
                foreach (string message in _messages)
                {
                    _logger.LogWarning(message);
                }

                return Task.CompletedTask;
            }

            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }
}
