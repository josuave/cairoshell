using CairoDesktop.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace CairoDesktop.Extensions.Hosting.Tests
{
    public sealed class ExtensionLoaderTests : IDisposable
    {
        private const string SampleAssemblyFile = "CairoDesktop.Extensions.Hosting.Tests.SampleExtension.dll";
        private const string SampleNamespace = "CairoDesktop.Extensions.Hosting.Tests.SampleExtension.";

        private static readonly string SampleAssemblyPath =
            Path.Combine(AppContext.BaseDirectory, "SampleExtension", SampleAssemblyFile);

        private readonly string _root = Path.Combine(Path.GetTempPath(), "CairoExtTests_" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* assemblies may stay locked on Windows */ }
        }

        [Fact]
        public void SampleExtensionFixture_IsBuilt()
        {
            Assert.True(File.Exists(SampleAssemblyPath), $"Missing fixture at {SampleAssemblyPath}");
        }

        [Fact]
        public void LoadsExportedRegistrant()
        {
            var services = new ServiceCollection();

            var result = services.LoadExtensions(new[] { FolderWithSample("a") });

            Assert.Contains(SampleNamespace + "SampleRegistrant", result.LoadedRegistrants);
            Assert.Contains(ShellExtensionTypeNames(services), n => n == SampleNamespace + "SampleShellExtension");
        }

        [Fact]
        public void ThrowingRegistrant_IsIsolated_AndLeavesNoPartialRegistrations()
        {
            var services = new ServiceCollection();

            var result = services.LoadExtensions(new[] { FolderWithSample("a") });

            Assert.DoesNotContain(SampleNamespace + "ThrowingRegistrant", result.LoadedRegistrants);
            Assert.Contains(result.Errors, e => e.Contains("ThrowingRegistrant"));
            Assert.DoesNotContain(ShellExtensionTypeNames(services), n => n == SampleNamespace + "OrphanShellExtension");
        }

        [Fact]
        public void BadAssembly_DoesNotBlockOtherExtensions()
        {
            string folder = FolderWithSample("a");
            // Sorts before the sample, so it is processed first.
            File.WriteAllBytes(Path.Combine(folder, "0_corrupt.dll"), new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02 });
            File.WriteAllText(Path.Combine(folder, "1_notes.dll"), "not an assembly");

            var services = new ServiceCollection();
            var result = services.LoadExtensions(new[] { folder });

            Assert.Contains(SampleNamespace + "SampleRegistrant", result.LoadedRegistrants);
        }

        [Fact]
        public void SameAssemblyInTwoFolders_LoadsOnce()
        {
            var services = new ServiceCollection();

            var result = services.LoadExtensions(new[] { FolderWithSample("a"), FolderWithSample("b") });

            Assert.Single(result.LoadedRegistrants, n => n == SampleNamespace + "SampleRegistrant");
            Assert.Single(ShellExtensionTypeNames(services), n => n == SampleNamespace + "SampleShellExtension");
        }

        [Fact]
        public void MissingOrEmptyPaths_AreNoOps()
        {
            var services = new ServiceCollection();

            var result = services.LoadExtensions(new[] { null, "", Path.Combine(_root, "does-not-exist") });

            Assert.Empty(result.LoadedRegistrants);
            Assert.Empty(result.Errors);
            Assert.Empty(services);
        }

        [Fact]
        public void SearchPattern_FiltersFiles()
        {
            var services = new ServiceCollection();

            var result = services.LoadExtensions(new[] { FolderWithSample("a") }, "NoMatch*.dll");

            Assert.Empty(result.LoadedRegistrants);
        }

        [Fact]
        public void AddCairoExtensions_ReadsPathsFromConfiguration()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["Extensions:Paths:0"] = Path.Combine(_root, "does-not-exist"),
                    ["Extensions:Paths:1"] = FolderWithSample("a"),
                })
                .Build();
            var services = new ServiceCollection();

            var result = services.AddCairoExtensions(configuration);

            Assert.Contains(SampleNamespace + "SampleRegistrant", result.LoadedRegistrants);
        }

        [Fact]
        public void AddCairoExtensions_WithoutSection_IsNoOp()
        {
            var configuration = new ConfigurationBuilder().Build();
            var services = new ServiceCollection();

            var result = services.AddCairoExtensions(configuration);

            Assert.Empty(result.LoadedRegistrants);
            Assert.Empty(services);
        }

        private string FolderWithSample(string name)
        {
            string folder = Path.Combine(_root, name);
            Directory.CreateDirectory(folder);
            File.Copy(SampleAssemblyPath, Path.Combine(folder, SampleAssemblyFile), overwrite: true);
            return folder;
        }

        private static IEnumerable<string> ShellExtensionTypeNames(IServiceCollection services)
        {
            return services
                .Where(d => d.ServiceType == typeof(IShellExtension))
                .Select(d => d.ImplementationType?.FullName);
        }
    }
}
