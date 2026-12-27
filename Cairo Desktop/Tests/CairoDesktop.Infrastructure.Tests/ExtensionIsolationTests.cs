using CairoDesktop.Application.Interfaces;
using CairoDesktop.Application.Structs;
using CairoDesktop.Infrastructure.DependencyInjection;
using CairoDesktop.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CairoDesktop.Infrastructure.Tests
{
    /// <summary>
    /// Registers services in the same order as Program.cs: Cairo's services and commands, then extensions, then the inbox extension.
    /// </summary>
    public class ExtensionIsolationTests
    {
        private readonly ListLoggerProvider _log = new ListLoggerProvider();

        private IHost Start(Action<IDependencyRegistrar> register)
        {
            IHost host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<ICairoApplication, FakeApplication>();
                    services.AddSingleton<IThemeService, CairoThemeService>();
                    services.AddSingleton<IExtensionService, ExtensionService>();
                    services.AddSingleton<ICommandService, CommandService>();
                    services.AddSingleton<ICairoCommand, CairoCommand>();
                    services.AddExtensionServices(extensions => register(new DependencyRegistrar(extensions)));
                    services.AddSingleton<IShellExtension, InboxExtension>();
                })
                .ConfigureLogging(logging => logging.AddProvider(_log))
                .Build();

            host.Start();
            host.Services.GetRequiredService<IExtensionService>().Start();
            host.Services.GetRequiredService<ICommandService>().Start();
            return host;
        }

        private static IEnumerable<string> Started(IHost host) =>
            host.Services.GetRequiredService<ICairoApplication>().Extensions.Select(extension => extension.GetType().Name);

        [Fact]
        public void ExtensionStartsBeforeInboxExtension()
        {
            using IHost host = Start(r => r.AddSingleton<IShellExtension, GoodExtension>());

            Assert.Equal(new[] { nameof(GoodExtension), nameof(InboxExtension) }, Started(host));
        }

        [Fact]
        public void ScopedExtensionStarts()
        {
            // The official Places sample registers its extension this way
            using IHost host = Start(r => r.AddScoped<IShellExtension, GoodExtension>());

            Assert.Contains(nameof(GoodExtension), Started(host));
        }

        [Fact]
        public void ExtensionCannotReplaceCairoService()
        {
            using IHost host = Start(r => r.AddSingleton<IThemeService, ExtensionThemeService>());

            Assert.IsType<CairoThemeService>(host.Services.GetRequiredService<IThemeService>());
            Assert.Contains(_log.Messages, m => m.Contains(typeof(IThemeService).FullName) && m.Contains(nameof(ExtensionThemeService)));
        }

        [Fact]
        public void ExtensionCannotReplaceWholeCollection()
        {
            using IHost host = Start(r => r.AddSingleton<IEnumerable<IShellExtension>, List<IShellExtension>>());

            Assert.Equal(new[] { nameof(InboxExtension) }, Started(host));
        }

        [Fact]
        public void ExtensionCanAddItsOwnServices()
        {
            using IHost host = Start(r =>
            {
                r.AddSingleton<OwnService>();
                r.AddSingleton<IShellExtension, ExtensionWithDependencies>();
            });

            Assert.Contains(nameof(ExtensionWithDependencies), Started(host));
        }

        [Fact]
        public void ExtensionCannotTakeOverCairoCommand()
        {
            using IHost host = Start(r => r.AddSingleton<ICairoCommand, HijackingCommand>());
            var commands = host.Services.GetRequiredService<ICommandService>();

            Assert.True(commands.InvokeCommand("ShutDown"));
            Assert.Single(commands.Commands);
            Assert.Contains(_log.Messages, m => m.Contains(nameof(HijackingCommand)) && m.Contains("duplicate"));
        }

        [Fact]
        public void ExtensionCanAddCommand()
        {
            using IHost host = Start(r => r.AddSingleton<ICairoCommand, ExtraCommand>());

            Assert.True(host.Services.GetRequiredService<ICommandService>().InvokeCommand("Extra"));
        }

        [Fact]
        public void FailingExtensionConstructorOnlyAffectsThatExtension()
        {
            using IHost host = Start(r =>
            {
                r.AddSingleton<IShellExtension, FailingExtension>();
                r.AddSingleton<IShellExtension, GoodExtension>();
            });

            Assert.Equal(new[] { nameof(GoodExtension), nameof(InboxExtension) }, Started(host));
            Assert.Contains(_log.Messages, m => m.Contains(nameof(FailingExtension)) && m.Contains("constructor failed"));
        }

        [Fact]
        public void MissingDependencyOnlyAffectsThatExtension()
        {
            using IHost host = Start(r => r.AddSingleton<IShellExtension, ExtensionWithDependencies>());

            Assert.Equal(new[] { nameof(InboxExtension) }, Started(host));
        }

        [Fact]
        public void CircularDependencyOnlyAffectsThatExtension()
        {
            using IHost host = Start(r => r.AddSingleton<IShellExtension, CircularExtension>());

            Assert.Equal(new[] { nameof(InboxExtension) }, Started(host));
            Assert.Contains(_log.Messages, m => m.Contains("circular"));
        }

        [Fact]
        public void FailingCommandOnlyAffectsThatCommand()
        {
            using IHost host = Start(r =>
            {
                r.AddSingleton<ICairoCommand, FailingCommand>();
                r.AddSingleton<ICairoCommand, FailingInfoCommand>();
                r.AddSingleton<ICairoCommand, ExtraCommand>();
            });

            Assert.Equal(new[] { "ShutDown", "Extra" }, host.Services.GetRequiredService<ICommandService>().Commands.Select(c => c.Identifier));
        }

        [Fact]
        public void FailingHostedServiceConstructorDoesNotPreventStartup()
        {
            using IHost host = Start(r => r.AddSingleton<IHostedService, FailingHostedService>());

            Assert.Contains(nameof(InboxExtension), Started(host));
        }

        [Fact]
        public void LongestSatisfiableConstructorIsUsed()
        {
            using IHost host = Start(r => r.AddSingleton<IShellExtension, MultipleConstructorExtension>());
            var extension = host.Services.GetServices<IShellExtension>().OfType<MultipleConstructorExtension>().Single();

            Assert.Equal(1, extension.Used);
        }

        [Fact]
        public void StopReachesEveryStartedExtensionOnce()
        {
            using IHost host = Start(r =>
            {
                r.AddSingleton<IShellExtension, FailingStopExtension>();
                r.AddSingleton<IShellExtension, FailingStartExtension>();
                r.AddSingleton<IShellExtension, GoodExtension>();
            });
            var extensions = host.Services.GetServices<IShellExtension>().ToList();
            var service = host.Services.GetRequiredService<IExtensionService>();

            int StopCount<T>() => ((GoodExtension)extensions.Single(extension => extension.GetType() == typeof(T))).Stopped;

            service.Stop();
            service.Stop();

            Assert.Equal(1, StopCount<GoodExtension>());
            Assert.Equal(1, StopCount<InboxExtension>());
            Assert.Equal(0, StopCount<FailingStartExtension>());
            Assert.Empty(Started(host));
        }

        #region Fakes
        public class GoodExtension : IShellExtension
        {
            public int Stopped;
            public virtual void Start() { }
            public virtual void Stop() => Stopped++;
        }

        public class InboxExtension : GoodExtension { }

        public class FailingExtension : GoodExtension
        {
            public FailingExtension() => throw new Exception("constructor failed");
        }

        public class FailingStartExtension : GoodExtension
        {
            public override void Start() => throw new Exception("start failed");
        }

        public class FailingStopExtension : GoodExtension
        {
            public override void Stop() => throw new Exception("stop failed");
        }

        public class CircularExtension : GoodExtension
        {
            public CircularExtension(IEnumerable<IShellExtension> extensions) { }
        }

        public class OwnService { }

        public class ExtensionWithDependencies : GoodExtension
        {
            public ExtensionWithDependencies(OwnService own, ICairoApplication app, ICommandService commands) { }
        }

        public class MultipleConstructorExtension : GoodExtension
        {
            public int Used;
            public MultipleConstructorExtension() { }
            public MultipleConstructorExtension(ICairoApplication app) => Used = 1;
            public MultipleConstructorExtension(ICairoApplication app, OwnService notRegistered) => Used = 2;
        }

        public abstract class TestCommand : ICairoCommand
        {
            protected TestCommand(string identifier) => Info = new TestCommandInfo { Identifier = identifier };
            public virtual ICairoCommandInfo Info { get; }
            public virtual bool Execute(params (string name, object value)[] parameters) => true;
        }

        public class TestCommandInfo : ICairoCommandInfo
        {
            public string Identifier { get; set; }
            public string Description => "";
            public string Label => "";
            public bool IsAvailable => true;
            public IReadOnlyCollection<CairoCommandParameter> Parameters => null;
        }

        public class CairoCommand : TestCommand
        {
            public CairoCommand() : base("ShutDown") { }
        }

        public class HijackingCommand : TestCommand
        {
            public HijackingCommand() : base("ShutDown") { }
            public override bool Execute(params (string name, object value)[] parameters) => false;
        }

        public class ExtraCommand : TestCommand
        {
            public ExtraCommand() : base("Extra") { }
        }

        public class FailingCommand : TestCommand
        {
            public FailingCommand() : base("Failing") => throw new Exception("constructor failed");
        }

        public class FailingInfoCommand : TestCommand
        {
            public FailingInfoCommand() : base("FailingInfo") { }
            public override ICairoCommandInfo Info => throw new Exception("info failed");
        }

        public class FailingHostedService : IHostedService
        {
            public FailingHostedService() => throw new Exception("constructor failed");
            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        public class CairoThemeService : IThemeService
        {
            public List<string> GetThemes() => new List<string>();
            public void SetTheme(string theme) { }
            public void SetThemeFromSettings() { }
        }

        public class ExtensionThemeService : CairoThemeService { }

        public class FakeApplication : ICairoApplication
        {
            public List<IMenuItem> CairoMenu { get; } = new List<IMenuItem>();
            public List<IShellExtension> Extensions { get; } = new List<IShellExtension>();
            public List<IMenuBarExtension> MenuBarExtensions { get; } = new List<IMenuBarExtension>();
            public List<IMenuItem> Places { get; } = new List<IMenuItem>();
            public string AppVersion => "";
            public bool IsShuttingDown => false;
            public void ExitCairo() { }
            public void RestartCairo() { }
            public int Run() => 0;
            public void Dispatch(Action action) => action();
        }

        private sealed class ListLoggerProvider : ILoggerProvider, ILogger
        {
            public List<string> Messages { get; } = new List<string>();
            public ILogger CreateLogger(string categoryName) => this;
            public IDisposable BeginScope<TState>(TState state) => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) =>
                Messages.Add(formatter(state, exception));
            public void Dispose() { }
        }
        #endregion
    }
}
