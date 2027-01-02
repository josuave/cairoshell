using CairoDesktop.Common.Localization;
using CairoDesktop.ExtensionManager.Packaging;
using System;
using System.ComponentModel;

namespace CairoDesktop.ExtensionManager
{
    /// <summary>
    /// A row in the list of extensions
    /// </summary>
    public class ExtensionViewModel : INotifyPropertyChanged
    {
        private readonly Action<ExtensionInfo, bool> _setEnabled;

        public event PropertyChangedEventHandler PropertyChanged;

        public ExtensionInfo Info { get; private set; }

        /// <summary>
        /// The available update, or null if there isn't one
        /// </summary>
        public ExtensionPackage Update { get; private set; }

        public string Name => Info.Name;

        public bool HasUpdate => Update != null;

        public bool CanRemove => Info.CanRemove;

        public bool IsEnabled
        {
            get => Info.IsEnabled;
            // If this fails, the value stays the same and the check box is reset
            set => _setEnabled(Info, value);
        }

        public bool CanSetEnabled => Info.CanSetEnabled && CanChange;

        /// <summary>
        /// False while another version of the extension is being installed
        /// </summary>
        public bool CanChange { get; private set; }

        public string UpdateLabel => string.Format(DisplayString.sExtensionManager_Update, Update?.Version);

        public string UpdateAccessibleName => $"{UpdateLabel}: {Name}";

        public string RemoveAccessibleName => $"{DisplayString.sExtensionManager_Remove}: {Name}";

        public string EnabledAccessibleName => string.Format(DisplayString.sExtensionManager_Enabled, Name);

        /// <param name="setEnabled">Turns the extension on or off, and then refreshes this row</param>
        public ExtensionViewModel(ExtensionInfo info, Action<ExtensionInfo, bool> setEnabled)
        {
            Info = info;
            _setEnabled = setEnabled;
        }

        public void Refresh(ExtensionInfo info, ExtensionPackage update, bool canChange)
        {
            Info = info;
            Update = update;
            CanChange = canChange;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        public string Source
        {
            get
            {
                switch (Info.Origin)
                {
                    case ExtensionOrigin.GitHub:
                        return $"{Info.Repository} \u00b7 {Info.Version}";
                    case ExtensionOrigin.File:
                        return DisplayString.sExtensionManager_SourceFile;
                    case ExtensionOrigin.Shared:
                        return DisplayString.sExtensionManager_SourceShared;
                    default:
                        return DisplayString.sExtensionManager_SourceManual;
                }
            }
        }

        public bool HasRequirements => Info.Requirements.Count > 0;

        public string Requirements => string.Format(DisplayString.sExtensionManager_Requires, string.Join(", ", Info.Requirements));

        public string Status
        {
            get
            {
                switch (Info.State)
                {
                    case ExtensionState.NotLoaded:
                        return DisplayString.sExtensionManager_NotLoaded;
                    case ExtensionState.Superseded:
                        return DisplayString.sExtensionManager_Superseded;
                    case ExtensionState.PendingInstall:
                        return DisplayString.sExtensionManager_PendingInstall;
                    case ExtensionState.PendingRemoval:
                        return DisplayString.sExtensionManager_PendingRemoval;
                    case ExtensionState.Disabled:
                        return DisplayString.sExtensionManager_Disabled;
                    case ExtensionState.PendingEnable:
                        return DisplayString.sExtensionManager_PendingEnable;
                    case ExtensionState.PendingDisable:
                        return DisplayString.sExtensionManager_PendingDisable;
                    default:
                        return null;
                }
            }
        }

        public string StatusTooltip
        {
            get
            {
                switch (Info.State)
                {
                    case ExtensionState.NotLoaded:
                        return DisplayString.sExtensionManager_NotLoadedTooltip;
                    case ExtensionState.Superseded:
                        return DisplayString.sExtensionManager_SupersededTooltip;
                    default:
                        return null;
                }
            }
        }

        // Used by accessibility tools to identify the row
        public override string ToString() => Name;
    }
}
