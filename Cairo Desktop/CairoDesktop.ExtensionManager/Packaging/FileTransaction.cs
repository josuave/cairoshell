using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// Replaces, moves, and removes files, undoing everything unless <see cref="Commit"/> is called.
    /// Assemblies that are loaded can't be overwritten or deleted, but can be renamed. Files are therefore renamed out
    /// of the way, and any that are still in use after committing are left for <see cref="DeleteRetiredFiles"/>.
    /// </summary>
    internal sealed class FileTransaction : IDisposable
    {
        // Extensions are only loaded from files ending in .dll
        private const string RetiredSuffix = ".replaced-";

        private readonly Stack<Action> _undo = new Stack<Action>();
        private readonly List<string> _retired = new List<string>();
        private bool _committed;

        public void Replace(string source, string destination)
        {
            Remove(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            _undo.Push(() => TryDelete(destination));
            File.Copy(source, destination);
        }

        public void Move(string source, string destination)
        {
            Remove(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            File.Move(source, destination);
            _undo.Push(() => File.Move(destination, source));
        }

        public void Remove(string path)
        {
            if (!File.Exists(path))
            {
                return;
            }

            string retired = path + RetiredSuffix + Guid.NewGuid().ToString("N");
            File.Move(path, retired);
            _undo.Push(() => File.Move(retired, path));
            _retired.Add(retired);
        }

        public void Commit()
        {
            _committed = true;

            foreach (string retired in _retired)
            {
                TryDelete(retired);
            }
        }

        public void Dispose()
        {
            if (_committed)
            {
                return;
            }

            while (_undo.Count > 0)
            {
                _undo.Pop()();
            }
        }

        public static bool IsRetired(string path) => Path.GetFileName(path).Contains(RetiredSuffix);

        /// <summary>
        /// Deletes files that were still in use when they were replaced or removed, and subfolders that are now empty
        /// </summary>
        public static void DeleteRetiredFiles(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (string path in Directory.GetFiles(folder, "*" + RetiredSuffix + "*", SearchOption.AllDirectories))
            {
                TryDelete(path);
            }

            DeleteEmptyFolders(folder);
        }

        public static void DeleteEmptyFolders(string parent)
        {
            if (!Directory.Exists(parent))
            {
                return;
            }

            foreach (string folder in Directory.GetDirectories(parent))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(folder).Any())
                    {
                        Directory.Delete(folder);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }
}
