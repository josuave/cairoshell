using System;
using System.IO;

namespace CairoDesktop.ExtensionManager.Packaging
{
    /// <summary>
    /// A file that is being downloaded. What was received is kept if the download is interrupted, so that it can be resumed.
    /// </summary>
    public class PartialDownload
    {
        public string FilePath { get; }

        /// <summary>
        /// Identifies the content on the server, or null if it can't be identified. Resuming is only possible if it is the same.
        /// </summary>
        public string ETag { get; set; }

        public bool IsComplete { get; set; }

        public long BytesReceived
        {
            get
            {
                var file = new FileInfo(FilePath);
                return file.Exists ? file.Length : 0;
            }
        }

        public PartialDownload(string filePath)
        {
            FilePath = filePath;
        }

        /// <summary>
        /// Discards everything that was received
        /// </summary>
        public void Reset()
        {
            ETag = null;
            IsComplete = false;

            try
            {
                File.Delete(FilePath);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }
}
