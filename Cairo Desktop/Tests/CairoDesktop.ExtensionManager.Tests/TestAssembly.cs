using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;

namespace CairoDesktop.ExtensionManager.Tests
{
    /// <summary>
    /// Creates assemblies that reference others
    /// </summary>
    internal static class TestAssembly
    {
        /// <param name="references">Names of the assemblies to reference</param>
        public static byte[] Create(string name, params string[] references)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            TypeBuilder type = assembly.DefineDynamicModule(name).DefineType(name + "Type", TypeAttributes.Public);
            ILGenerator il = type.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static).GetILGenerator();

            foreach (string reference in references)
            {
                // Load it so that it can be referred to
                Assembly loaded = new AssemblyLoadContext(null).LoadFromStream(new MemoryStream(Create(reference)));
                il.Emit(OpCodes.Call, loaded.GetTypes().Single().GetMethod("Run"));
            }

            il.Emit(OpCodes.Ret);
            type.CreateType();

            using (var stream = new MemoryStream())
            {
                assembly.Save(stream);
                return stream.ToArray();
            }
        }
    }
}
