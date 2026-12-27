using ManagedShell.Common.Logging;
using Microsoft.Extensions.Logging;
using System;

namespace CairoDesktop.Infrastructure.DependencyInjection
{
    /// <summary>
    /// Minimal <see cref="ILogger"/> over <see cref="ShellLogger"/> for use before the host's logging is built.
    /// </summary>
    internal sealed class ShellLoggerAdapter : ILogger
    {
        private readonly string _prefix;

        public ShellLoggerAdapter(string category)
        {
            _prefix = string.IsNullOrWhiteSpace(category) ? string.Empty : category + ": ";
        }

        public IDisposable BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            string message = _prefix + formatter(state, exception);

            switch (logLevel)
            {
                case LogLevel.Trace:
                case LogLevel.Debug:
                    ShellLogger.Debug(message);
                    break;
                case LogLevel.Information:
                    ShellLogger.Info(message);
                    break;
                case LogLevel.Warning:
                    ShellLogger.Warning(message);
                    break;
                case LogLevel.Error:
                case LogLevel.Critical:
                    ShellLogger.Error(message);
                    break;
            }
        }
    }
}
