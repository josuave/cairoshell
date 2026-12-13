using System;
using System.Collections.Generic;
using System.Text;

namespace Cairo.Core.RecycleBin
{
    /// <summary>
    /// Pure rules for Recycle Bin items. Recycled items are stored as $R&lt;id&gt;.ext; the original
    /// path lives in the matching $I&lt;id&gt;.ext metadata file in the same folder. (#974)
    /// Paths are Windows paths and are handled as strings so this runs (and is tested) on any OS.
    /// </summary>
    public static class RecycleBinMetadata
    {
        private const string RecycleBinSegment = @"\$RECYCLE.BIN\";
        private static readonly char[] InvalidNameChars = "\"<>|:*?\\/\0".ToCharArray();

        public static bool IsRecycledItem(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf(RecycleBinSegment, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            string name = GetFileName(path);
            return name.Length > 2 && name.StartsWith("$R", StringComparison.OrdinalIgnoreCase);
        }

        public static string GetMetadataPath(string physicalPath)
        {
            string trimmed = physicalPath.TrimEnd('\\');
            int slash = trimmed.LastIndexOf('\\');
            return trimmed.Substring(0, slash + 1) + "$I" + trimmed.Substring(slash + 3);
        }

        /// <summary>
        /// Reads the original full path from a $I metadata file's bytes.
        /// v1 (Vista-8.1): fixed 260-char UTF-16 path at offset 24.
        /// v2 (Win10+): Int32 char count (incl. null) at 24, UTF-16 path at 28.
        /// </summary>
        public static string ParseMetadata(byte[] data)
        {
            if (data == null || data.Length < 28)
            {
                return null;
            }

            long version = BitConverter.ToInt64(data, 0);
            int offset;
            int byteCount;

            if (version == 2)
            {
                offset = 28;
                byteCount = BitConverter.ToInt32(data, 24) * 2;
            }
            else if (version == 1)
            {
                offset = 24;
                byteCount = 520;
            }
            else
            {
                return null;
            }

            if (byteCount <= 0 || offset + byteCount > data.Length)
            {
                byteCount = data.Length - offset;
            }

            string path = Encoding.Unicode.GetString(data, offset, byteCount & ~1);
            int nul = path.IndexOf('\0');
            if (nul >= 0)
            {
                path = path.Substring(0, nul);
            }

            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        /// <summary>Original file name from $I bytes, or null if missing or unsafe.</summary>
        public static string GetOriginalName(byte[] metadata)
        {
            string originalPath = ParseMetadata(metadata);
            if (originalPath == null)
            {
                return null;
            }

            string name = GetFileName(originalPath);
            return string.IsNullOrEmpty(name) || name.IndexOfAny(InvalidNameChars) >= 0 ? null : name;
        }

        /// <summary>
        /// Decides what to do with each dropped path. Recycled items with readable metadata are
        /// restored under their original name; everything else goes to the normal file operation.
        /// </summary>
        /// <param name="readMetadata">Returns $I bytes for a metadata path, or null. Supplied by the shell.</param>
        public static DropPlan PlanDrop(IEnumerable<string> files, string targetDirectory, Func<string, byte[]> readMetadata)
        {
            var restores = new List<RestoreStep>();
            var passthrough = new List<string>();

            foreach (string file in files)
            {
                string name = IsRecycledItem(file) ? GetOriginalName(readMetadata(GetMetadataPath(file))) : null;
                if (name == null)
                {
                    passthrough.Add(file);
                }
                else
                {
                    restores.Add(new RestoreStep(file, targetDirectory.TrimEnd('\\') + "\\" + name, GetMetadataPath(file)));
                }
            }

            return new DropPlan(restores, passthrough);
        }

        private static string GetFileName(string path)
        {
            string trimmed = path.TrimEnd('\\');
            return trimmed.Substring(trimmed.LastIndexOf('\\') + 1);
        }
    }

    public sealed class RestoreStep
    {
        public RestoreStep(string source, string destination, string metadataPath)
        {
            Source = source;
            Destination = destination;
            MetadataPath = metadataPath;
        }

        public string Source { get; }
        public string Destination { get; }

        /// <summary>The $I file to delete once a move has fully left the bin.</summary>
        public string MetadataPath { get; }
    }

    public sealed class DropPlan
    {
        public DropPlan(IReadOnlyList<RestoreStep> restores, IReadOnlyList<string> passthrough)
        {
            Restores = restores;
            Passthrough = passthrough;
        }

        public IReadOnlyList<RestoreStep> Restores { get; }
        public IReadOnlyList<string> Passthrough { get; }
    }
}
