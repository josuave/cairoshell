using System.Collections.Generic;

namespace CairoDesktop.Extensions.Hosting
{
    /// <summary>
    /// Outcome of an extension load pass.
    /// </summary>
    public sealed class ExtensionLoadResult
    {
        /// <summary>Full type names of registrants that registered successfully, in load order.</summary>
        public IList<string> LoadedRegistrants { get; } = new List<string>();

        /// <summary>Files that were skipped or failed, with the reason.</summary>
        public IList<string> Errors { get; } = new List<string>();
    }
}
