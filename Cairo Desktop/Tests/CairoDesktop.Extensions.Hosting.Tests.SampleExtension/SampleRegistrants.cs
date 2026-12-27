using CairoDesktop.Application.Interfaces;
using System;
using System.ComponentModel.Composition;

namespace CairoDesktop.Extensions.Hosting.Tests.SampleExtension
{
    [Export(typeof(IDependencyRegistrant))]
    public sealed class SampleRegistrant : IDependencyRegistrant
    {
        public void Register(IDependencyRegistrar registrar)
        {
            registrar.AddSingleton<IShellExtension, SampleShellExtension>();
        }
    }

    [Export(typeof(IDependencyRegistrant))]
    public sealed class ThrowingRegistrant : IDependencyRegistrant
    {
        public void Register(IDependencyRegistrar registrar)
        {
            registrar.AddSingleton<IShellExtension, OrphanShellExtension>();
            throw new InvalidOperationException("Registrant failure for tests");
        }
    }

    public sealed class SampleShellExtension : IShellExtension
    {
        public void Start() { }

        public void Stop() { }
    }

    public sealed class OrphanShellExtension : IShellExtension
    {
        public void Start() { }

        public void Stop() { }
    }
}
