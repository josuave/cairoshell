using System;
using System.IO;
using System.Threading.Tasks;
using Cairo.Core.RecycleBin;
using ManagedShell.Common.Logging;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Enums;
using Microsoft.VisualBasic.FileIO;

namespace CairoDesktop.Common.Helpers
{
    /// <summary>
    /// Imperative shell for Recycle Bin drops (#974): reads $I files, runs file operations.
    /// All decisions live in <see cref="RecycleBinMetadata"/> (Cairo.Core).
    /// </summary>
    public static class RecycleBinHelper
    {
        /// <summary>
        /// Drop-in replacement for FileOperationWorker.PerformOperation that keeps
        /// original names for Recycle Bin items. Other paths go to the worker unchanged.
        /// </summary>
        public static void PerformOperation(FileOperationWorker worker, FileOperation operation, string[] files, string targetDirectory)
        {
            DropPlan plan = RecycleBinMetadata.PlanDrop(files, targetDirectory, ReadMetadata);

            if (plan.Passthrough.Count > 0)
            {
                string[] others = new string[plan.Passthrough.Count];
                for (int i = 0; i < others.Length; i++) others[i] = plan.Passthrough[i];
                worker.PerformOperation(operation, others, targetDirectory);
            }

            if (plan.Restores.Count > 0)
            {
                Task.Run(() =>
                {
                    foreach (RestoreStep step in plan.Restores)
                    {
                        RestoreItem(operation, step);
                    }
                });
            }
        }

        private static byte[] ReadMetadata(string metadataPath)
        {
            try
            {
                return File.Exists(metadataPath) ? File.ReadAllBytes(metadataPath) : null;
            }
            catch (Exception e)
            {
                ShellLogger.Warning($"RecycleBinHelper: Unable to read metadata {metadataPath}: {e.Message}");
                return null;
            }
        }

        private static void RestoreItem(FileOperation operation, RestoreStep step)
        {
            try
            {
                bool isDirectory = Directory.Exists(step.Source);
                bool isMove = operation == FileOperation.Move;

                if (isDirectory)
                {
                    if (isMove) FileSystem.MoveDirectory(step.Source, step.Destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                    else FileSystem.CopyDirectory(step.Source, step.Destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                }
                else
                {
                    if (isMove) FileSystem.MoveFile(step.Source, step.Destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                    else FileSystem.CopyFile(step.Source, step.Destination, UIOption.AllDialogs, UICancelOption.DoNothing);
                }

                // Item fully left the bin: remove its now-orphaned $I entry so the bin stays consistent.
                if (isMove && !File.Exists(step.Source) && !Directory.Exists(step.Source) && File.Exists(step.MetadataPath))
                {
                    File.Delete(step.MetadataPath);
                }
            }
            catch (Exception e)
            {
                ShellLogger.Error($"RecycleBinHelper: Unable to {operation} {step.Source} to {step.Destination}: {e.Message}");
            }
        }
    }
}
