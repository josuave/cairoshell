using CairoDesktop.Infrastructure.DependencyInjection;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Xunit;

namespace CairoDesktop.ExtensionManager.Tests
{
    public sealed class ExtensionLoadContextTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CairoTests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (UnauthorizedAccessException) { } // Loaded assemblies can't be deleted on Windows
        }

        [Fact]
        public void EachExtensionUsesItsOwnVersionOfLibrary()
        {
            string first = CreateExtension("First", 1);
            string second = CreateExtension("Second", 2);
            string third = CreateExtension("Third", 1);

            Assert.Equal(1, Run(first));
            Assert.Equal(2, Run(second));
            Assert.Equal(1, Run(third));
        }

        [Fact]
        public void SharesAssembliesProvidedByCairo()
        {
            string folder = CreateExtension("Extension", 1);
            string provided = typeof(ExtensionLoadContext).Assembly.Location;
            File.Copy(provided, Path.Combine(folder, Path.GetFileName(provided)));

            Assembly[] assemblies = ExtensionLoadContext.LoadFolder(folder).ToArray();

            Assert.Equal(new[] { "Extension", "Library" }, assemblies.Select(a => a.GetName().Name).OrderBy(n => n));
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(assemblies[0]);
            Assert.Same(typeof(ExtensionLoadContext).Assembly, context.LoadFromAssemblyName(typeof(ExtensionLoadContext).Assembly.GetName()));
        }

        [Fact]
        public void IgnoresNativeLibraries()
        {
            string folder = CreateExtension("Extension", 1);
            File.WriteAllText(Path.Combine(folder, "native.dll"), "not an assembly");

            Assert.Equal(1, Run(folder));
        }

        private static object Run(string folder)
        {
            Assembly extension = ExtensionLoadContext.LoadFolder(folder).Single(a => a.GetName().Name == Path.GetFileName(folder));
            return extension.GetType("Extension").GetMethod("Run").Invoke(null, null);
        }

        /// <summary>
        /// Creates an extension that returns the version of the library in its folder
        /// </summary>
        private string CreateExtension(string name, int libraryVersion)
        {
            string folder = Path.Combine(_root, name);
            string library = Path.Combine(folder, "Library.dll");
            Directory.CreateDirectory(folder);

            Save(new AssemblyName("Library") { Version = new Version(libraryVersion, 0, 0, 0) }, "Library", "GetVersion", library,
                il => il.Emit(OpCodes.Ldc_I4, libraryVersion));

            // Load a copy so that the extension can refer to it
            MethodInfo getVersion = new AssemblyLoadContext(null).LoadFromStream(new MemoryStream(File.ReadAllBytes(library))).GetType("Library").GetMethod("GetVersion");
            Save(new AssemblyName(name), "Extension", "Run", Path.Combine(folder, name + ".dll"), il => il.Emit(OpCodes.Call, getVersion));

            return folder;
        }

        private static void Save(AssemblyName name, string typeName, string methodName, string path, Action<ILGenerator> emitValue)
        {
            var assembly = new PersistedAssemblyBuilder(name, typeof(object).Assembly);
            TypeBuilder type = assembly.DefineDynamicModule(name.Name).DefineType(typeName, TypeAttributes.Public | TypeAttributes.Class);
            ILGenerator il = type.DefineMethod(methodName, MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes).GetILGenerator();
            emitValue(il);
            il.Emit(OpCodes.Ret);
            type.CreateType();
            assembly.Save(path);
        }
    }
}
