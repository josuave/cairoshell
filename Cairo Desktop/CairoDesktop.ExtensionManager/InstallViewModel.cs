using CairoDesktop.Common.Localization;
using CairoDesktop.ExtensionManager.Packaging;
using System;
using System.ComponentModel;

namespace CairoDesktop.ExtensionManager
{
    /// <summary>
    /// A row for an extension that is being installed
    /// </summary>
    public class InstallViewModel : INotifyPropertyChanged
    {
        private static readonly string[] SizeUnits = { "B", "KB", "MB", "GB" };

        public event PropertyChangedEventHandler PropertyChanged;

        public InstallOperation Operation { get; }

        public string Title => Operation.Package.Version == null ? Operation.Package.Name : $"{Operation.Package.Name} \u00b7 {Operation.Package.Version}";

        public bool HasProgress => Operation.State != InstallState.Installed && Operation.State != InstallState.Failed;

        public bool IsIndeterminate => Operation.State == InstallState.Installing || (Operation.State == InstallState.Downloading && !(Operation.Package.Asset?.Size > 0));

        public double Percentage => Operation.Package.Asset?.Size > 0 ? 100.0 * Operation.BytesReceived / Operation.Package.Asset.Size.Value : 0;

        public bool CanPause => Operation.CanPause;

        public bool CanResume => Operation.CanResume;

        public bool CanDismiss => Operation.CanCancel || Operation.IsFinished;

        public string ResumeLabel => Operation.State == InstallState.Failed ? DisplayString.sExtensionManager_Retry : DisplayString.sExtensionManager_Resume;

        public string DismissLabel => HasProgress ? DisplayString.sInterface_Cancel : DisplayString.sInterface_Dismiss;

        public string PauseAccessibleName => $"{DisplayString.sExtensionManager_Pause}: {Operation.Package.Name}";

        public string ResumeAccessibleName => $"{ResumeLabel}: {Operation.Package.Name}";

        public string DismissAccessibleName => $"{DismissLabel}: {Operation.Package.Name}";

        public string Status
        {
            get
            {
                switch (Operation.State)
                {
                    case InstallState.Waiting:
                        return DisplayString.sExtensionManager_Waiting;
                    case InstallState.Downloading:
                        return Operation.BytesPerSecond is double speed
                            ? $"{GetProgress()} \u00b7 {string.Format(DisplayString.sExtensionManager_Speed, FormatSize(speed))}"
                            : GetProgress();
                    case InstallState.Paused:
                        return Operation.BytesReceived > 0
                            ? $"{DisplayString.sExtensionManager_Paused} \u00b7 {GetProgress()}"
                            : DisplayString.sExtensionManager_Paused;
                    case InstallState.Installing:
                        return DisplayString.sExtensionManager_Installing;
                    case InstallState.Installed:
                        return DisplayString.sExtensionManager_Installed;
                    case InstallState.Failed:
                        return ErrorMessage.Get(Operation.Error);
                    default:
                        return null;
                }
            }
        }

        public InstallViewModel(InstallOperation operation)
        {
            Operation = operation;

            // All properties depend on the operation
            operation.PropertyChanged += (sender, e) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        private string GetProgress()
        {
            string received = FormatSize(Operation.BytesReceived);
            return Operation.Package.Asset?.Size is long size ? string.Format(DisplayString.sExtensionManager_Progress, received, FormatSize(size)) : received;
        }

        internal static string FormatSize(double bytes)
        {
            int unit = 0;

            while (bytes >= 1024 && unit < SizeUnits.Length - 1)
            {
                bytes /= 1024;
                unit++;
            }

            return $"{bytes.ToString(unit > 1 ? "N1" : "N0")} {SizeUnits[unit]}";
        }

        // Used by accessibility tools to identify the row
        public override string ToString() => Title;
    }
}
