using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ManagedShell.Common.Logging;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Enums;
using Microsoft.VisualBasic.FileIO;

namespace CairoDesktop.Common.Helpers
{
    /// <summary>
    /// Restores original names for items dragged out of the Recycle Bin.
    /// Recycled items are stored as $R&lt;id&gt;.ext; the original path lives in the
    /// matching $I&lt;id&gt;.ext metadata file in the same folder. (#974)
    /// </summary>
    public static class RecycleBinHelper
    {
        private const string RecycleBinSegment = @"\$RECYCLE.BIN\";

        public static bool IsRecycledItem(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf(RecycleBinSegment, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            return name.Length > 2 && name.StartsWith("$R", StringComparison.OrdinalIgnoreCase);
        }

        public static string GetMetadataPath(string physicalPath)
        {
            string trimmed = physicalPath.TrimEnd(Path.DirectorySeparatorChar);
            return Path.Combine(Path.GetDirectoryName(trimmed), "$I" + Path.GetFileName(trimmed).Substring(2));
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
                int chars = BitConverter.ToInt32(data, 24);
                offset = 28;
                byteCount = chars * 2;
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

        public static bool TryGetOriginalName(string physicalPath, out string originalName)
        {
            originalName = null;
            if (!IsRecycledItem(physicalPath))
            {
                return false;
            }

            try
            {
                string metadataPath = GetMetadataPath(physicalPath);
                if (!File.Exists(metadataPath))
                {
                    return false;
                }

                string originalPath = ParseMetadata(File.ReadAllBytes(metadataPath));
                if (originalPath == null)
                {
                    return false;
                }

                string name = Path.GetFileName(originalPath.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    return false;
                }

                originalName = name;
                return true;
            }
            catch (Exception e)
            {
                ShellLogger.Warning($"RecycleBinHelper: Unable to read metadata for {physicalPath}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Drop-in replacement for FileOperationWorker.PerformOperation that keeps
        /// original names for Recycle Bin items. Other paths go to the worker unchanged.
        /// </summary>
        public static void PerformOperation(FileOperationWorker worker, FileOperation operation, string[] files, string targetDirectory)
        {
            var recycled = new List<KeyValuePair<string, string>>();
            var others = new List<string>();

            foreach (string file in files)
            {
                if (TryGetOriginalName(file, out string name))
                {
                    recycled.Add(new KeyValuePair<string, string>(file, name));
                }
                else
                {
                    others.Add(file);
                }
            }

            if (others.Count > 0)
            {
                worker.PerformOperation(operation, others.ToArray(), targetDirectory);
            }

            if (recycled.Count > 0)
            {
                Task.Run(() =>
                {
                    foreach (var item in recycled)
                    {
                        RestoreItem(operation, item.Key, Path.Combine(targetDirectory, item.Value));
                    }
                });
            }
        }

        private static void RestoreItem(FileOperation operation, string source, string destination)
        {
            try
            {
                bool isDirectory = Directory.Exists(source);
                bool isMove = operation == FileOperation.Move;

                if (isDirectory)
                {
                    if (isMove) FileSystem.MoveDirectory(source, destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                    else FileSystem.CopyDirectory(source, destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                }
                else
                {
                    if (isMove) FileSystem.MoveFile(source, destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                    else FileSystem.CopyFile(source, destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                }

                // Item fully left the bin: remove its now-orphaned $I entry so the bin stays consistent.
                if (isMove && !File.Exists(source) && !Directory.Exists(source))
                {
                    string metadataPath = GetMetadataPath(source);
                    if (File.Exists(metadataPath))
                    {
                        File.Delete(metadataPath);
                    }
                }
            }
            catch (Exception e)
            {
                ShellLogger.Error($"RecycleBinHelper: Unable to {operation} {source} to {destination}: {e.Message}");
            }
        }
    }
}
