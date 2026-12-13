using System.Linq;
using Cairo.Core.RecycleBin;
using Xunit;

namespace Cairo.Core.Tests
{
    /// <summary>Keeps the functional core pure: no UI, shell, or interop dependencies.</summary>
    public class ArchitectureTests
    {
        private static readonly string[] Forbidden =
        {
            "ManagedShell", "PresentationCore", "PresentationFramework", "WindowsBase",
            "System.Windows.Forms", "CairoDesktop", "Microsoft.Win32",
        };

        [Fact]
        public void Core_references_no_ui_shell_or_cairo_assemblies()
        {
            var refs = typeof(RecycleBinMetadata).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
            var bad = refs.Where(r => Forbidden.Any(f => r.StartsWith(f))).ToList();
            Assert.Empty(bad);
        }

        [Fact]
        public void Core_has_no_pinvoke()
        {
            var pinvokes = typeof(RecycleBinMetadata).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                .Where(m => m.Attributes.HasFlag(System.Reflection.MethodAttributes.PinvokeImpl))
                .Select(m => m.DeclaringType + "." + m.Name)
                .ToList();
            Assert.Empty(pinvokes);
        }
    }
}
